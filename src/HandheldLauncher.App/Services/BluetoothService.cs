#if WINDOWS
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using HandheldLauncher.App.Diagnostics;
using HandheldLauncher.App.Platform;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Enumeration;
using Windows.Foundation;

namespace HandheldLauncher.Services;

public class BtDevice
{
    public string Name { get; set; } = "";
    public bool IsConnected { get; set; }
    public bool IsPaired { get; set; }
    public bool IsLowEnergy { get; set; }
    public ulong Address { get; set; }

    public DeviceInformation? Info { get; set; }
    public BluetoothDevice? Device { get; set; }
    public BluetoothLEDevice? LeDevice { get; set; }

    /// <summary>Rótulo do botão de ação (A).</summary>
    public string ActionText => IsConnected ? "Desconectar" : IsPaired ? "Conectar" : "Emparelhar";

    /// <summary>Estado mostrado na linha da lista.</summary>
    public string StatusText => IsConnected ? "Ligado" : IsPaired ? "Pareado" : "Novo";
}

/// <summary>
/// Lista e opera dispositivos Bluetooth. Cobre **BT clássico e BLE**: um mouse
/// novo (como o R1mouse2) é LE e não aparecia na enumeração clássica — era o
/// "o Windows detecta mas o launcher não mostra".
/// </summary>
public class BluetoothService
{
    // Propriedade do AEP que diz se está pareado. `info.Pairing.IsPaired` vinha
    // false para aparelhos já conhecidos (HAVIT, Xbox) — a lista mostrava todos
    // como "Novo" e o A tentava emparelhar de novo em vez de conectar.
    private static readonly string[] AepProperties = { "System.Devices.Aep.IsPaired" };

    // 0.32 (17/12): a varredura de aparelhos NOVOS usava GetDeviceSelectorFromPairingState(false) com um
    // watcher de "AssociationEndpoint": esse seletor é de interface de dispositivo (só lista o que o Windows já
    // conhece), então fone/caixa de Bluetooth clássico nunca visto não aparecia (só BLE, via anúncios). A
    // descoberta de verdade usa o seletor de AEP por protocolo (o mesmo da tela de "Adicionar dispositivo").
    private const string ClassicAepSelector = "(System.Devices.Aep.ProtocolId:=\"{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}\")";
    private const string LeAepSelector = "(System.Devices.Aep.ProtocolId:=\"{bb7bb05e-5972-42b5-94fc-76eaa7084d49}\")";
    private static readonly string[] DiscoveryProperties =
    {
        "System.Devices.Aep.IsPaired", "System.Devices.Aep.CanPair", "System.Devices.Aep.IsConnected",
        "System.Devices.Aep.DeviceAddress",
    };

    /// <summary>
    /// Conhecidos (pareados) + descobertos durante <paramref name="discovery"/>.
    /// TimeSpan.Zero = só os conhecidos (refresh periódico, sem varrer o rádio).
    /// </summary>
    public async Task<List<BtDevice>> GetDevicesAsync(TimeSpan? discovery = null)
    {
        if (!OperatingSystem.IsWindows()) return new List<BtDevice>();

        var classic = new Dictionary<string, DeviceInformation>(StringComparer.OrdinalIgnoreCase);
        var lowEnergy = new Dictionary<string, DeviceInformation>(StringComparer.OrdinalIgnoreCase);
        var advertised = new Dictionary<ulong, string>();

        // 1) O que o Windows já conhece — clássico e BLE.
        await FindAllAsync(BluetoothDevice.GetDeviceSelector(), classic);
        await FindAllAsync(BluetoothLEDevice.GetDeviceSelector(), lowEnergy);

        // 2) Descoberta ativa: o "scan". Três fontes em paralelo, cada uma com o
        //    seu try/catch — se uma falhar, as outras continuam.
        var window = discovery ?? TimeSpan.FromSeconds(8);
        if (window > TimeSpan.Zero)
        {
            await Task.WhenAll(
                WatchAsync(ClassicAepSelector, window, classic),
                WatchAsync(LeAepSelector, window, lowEnergy),
                WatchAdvertisementsAsync(window, advertised));
        }

        var result = new List<BtDevice>();

        // Sem nome não há o que mostrar (e abrir cada um custa segundos): só os nomeados, em paralelo.
        DeviceInformation[] classicNamed, lowEnergyNamed;
        lock (classic) classicNamed = classic.Values.Where(i => !string.IsNullOrWhiteSpace(i.Name)).ToArray();
        lock (lowEnergy) lowEnergyNamed = lowEnergy.Values.Where(i => !string.IsNullOrWhiteSpace(i.Name)).ToArray();

        var classicTasks = classicNamed.Select(i => ToDeviceAsync(i, lowEnergy: false)).ToArray();
        var lowEnergyTasks = lowEnergyNamed.Select(i => ToDeviceAsync(i, lowEnergy: true)).ToArray();
        await Task.WhenAll(classicTasks.Concat(lowEnergyTasks));
        result.AddRange(classicTasks.Select(t => t.Result));

        foreach (var device in lowEnergyTasks.Select(t => t.Result))
        {
            // O mesmo aparelho pode vir nas duas fontes: fica uma entrada só.
            if (!result.Any(d => d.Address != 0 && d.Address == device.Address))
                result.Add(device);
        }

        // 3) Anúncios BLE que ainda não estão na lista (aparelho nunca visto pelo
        //    Windows): resolvemos pelo endereço para poder emparelhar.
        foreach (var advert in advertised)
        {
            if (result.Any(d => d.Address == advert.Key)) continue;

            var device = await FromAdvertisementAsync(advert.Key, advert.Value);
            if (device is not null) result.Add(device);
        }

        // O mesmo aparelho chega por várias fontes (clássico, LE, anúncio) e a
        // entrada clássica às vezes vem sem endereço — daí fundir por endereço
        // OU por nome, senão o R1mouse2 aparecia duas vezes na lista.
        var merged = new List<BtDevice>();
        foreach (var device in result)
        {
            var existing = merged.FirstOrDefault(m =>
                (device.Address != 0 && m.Address == device.Address)
                || string.Equals(m.Name, device.Name, StringComparison.OrdinalIgnoreCase));

            if (existing is null)
            {
                merged.Add(device);
                continue;
            }

            existing.IsConnected |= device.IsConnected;
            existing.IsPaired |= device.IsPaired;
            existing.Device ??= device.Device;
            existing.LeDevice ??= device.LeDevice;
            existing.Info ??= device.Info;
            existing.IsLowEnergy |= device.IsLowEnergy;
            if (existing.Address == 0 && device.Address != 0) existing.Address = device.Address;
        }

        result = merged
            .Where(d => !string.IsNullOrWhiteSpace(d.Name))
            .OrderByDescending(d => d.IsConnected)
            .ThenByDescending(d => d.IsPaired)
            .ThenBy(d => d.Name)
            .ToList();

        DebugLog.Write($"[BT] {result.Count} dispositivo(s): " +
            string.Join(" | ", result.Select(d => $"{d.Name} ({d.StatusText}{(d.IsLowEnergy ? ",LE" : string.Empty)})")));

        return result;
    }

    // ---------------------------------------------------------------- descoberta

    private static async Task FindAllAsync(string selector, IDictionary<string, DeviceInformation> sink)
    {
        try
        {
            foreach (var info in await DeviceInformation.FindAllAsync(selector, AepProperties))
            {
                lock (sink) sink[info.Id] = info;
            }
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[BT] FindAll falhou: {ex.GetType().Name} hr=0x{ex.HResult:X8}");
        }
    }

    private static async Task WatchAsync(string selector, TimeSpan window, IDictionary<string, DeviceInformation> sink)
    {
        try
        {
            var watcher = DeviceInformation.CreateWatcher(selector, DiscoveryProperties, DeviceInformationKind.AssociationEndpoint);
            void OnAdded(DeviceWatcher _, DeviceInformation info)
            {
                lock (sink) sink[info.Id] = info;
            }

            // Nome e "pareado" de AEP costumam chegar depois, no Updated.
            void OnUpdated(DeviceWatcher _, DeviceInformationUpdate upd)
            {
                lock (sink) { if (sink.TryGetValue(upd.Id, out var known)) known.Update(upd); }
            }

            watcher.Added += OnAdded;
            watcher.Updated += OnUpdated;
            try
            {
                watcher.Start();
                await Task.Delay(window);
                if (watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)
                    watcher.Stop();
            }
            finally
            {
                watcher.Added -= OnAdded;
                watcher.Updated -= OnUpdated;
            }
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[BT] Watcher falhou: {ex.GetType().Name} hr=0x{ex.HResult:X8}");
        }
    }

    // Anúncios BLE: é o que mostra aparelho no ar que o Windows ainda não listou.
    private static async Task WatchAdvertisementsAsync(TimeSpan window, IDictionary<ulong, string> sink)
    {
        try
        {
            var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
            void OnReceived(BluetoothLEAdvertisementWatcher _, BluetoothLEAdvertisementReceivedEventArgs args)
            {
                var name = args.Advertisement.LocalName;
                if (string.IsNullOrWhiteSpace(name)) return;
                lock (sink) sink[args.BluetoothAddress] = name.Trim();
            }

            watcher.Received += OnReceived;
            watcher.Start();
            await Task.Delay(window);
            watcher.Stop();
            watcher.Received -= OnReceived;
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[BT] Anúncios BLE falharam: {ex.GetType().Name} hr=0x{ex.HResult:X8}");
        }
    }

    // ---------------------------------------------------------------- conversão

    /// <summary>Pareado? Confia no AEP primeiro; `Pairing.IsPaired` é o fallback.</summary>
    private static bool IsPaired(DeviceInformation info)
    {
        if (info.Properties.TryGetValue("System.Devices.Aep.IsPaired", out var value)
            && value is bool fromAep)
        {
            return fromAep;
        }

        return info.Pairing?.IsPaired == true;
    }

    // Abrir o aparelho pode demorar para quem está fora de alcance: no máximo 3 s por aparelho.
    private static async Task<T?> WithTimeout<T>(IAsyncOperation<T> op) where T : class
    {
        var task = op.AsTask();
        var done = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(3)));
        if (done != task) { try { op.Cancel(); } catch { } return null; }
        return await task;
    }

    private static async Task<BtDevice> ToDeviceAsync(DeviceInformation info, bool lowEnergy)
    {
        var device = new BtDevice
        {
            Name = info.Name ?? string.Empty,
            IsLowEnergy = lowEnergy,
            IsPaired = IsPaired(info),
            Info = info,
        };
        // Endereço do próprio AEP (vem na descoberta) — vale mesmo se abrir o aparelho falhar.
        if (info.Properties.TryGetValue("System.Devices.Aep.DeviceAddress", out var addrValue)
            && addrValue is string addrText
            && ulong.TryParse(addrText.Replace(":", "").Replace("-", ""), System.Globalization.NumberStyles.HexNumber, null, out var parsedAddr))
        {
            device.Address = parsedAddr;
        }

        try
        {
            if (lowEnergy)
            {
                var le = await WithTimeout(BluetoothLEDevice.FromIdAsync(info.Id));
                if (le is not null)
                {
                    device.LeDevice = le;
                    device.Address = le.BluetoothAddress;
                    device.IsConnected = le.ConnectionStatus == BluetoothConnectionStatus.Connected;
                }
            }
            else
            {
                var bt = await WithTimeout(BluetoothDevice.FromIdAsync(info.Id));
                if (bt is not null)
                {
                    device.Device = bt;
                    device.Address = bt.BluetoothAddress;
                    device.IsConnected = bt.ConnectionStatus == BluetoothConnectionStatus.Connected;
                }
            }
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[BT] Não consegui abrir '{device.Name}': {ex.GetType().Name}");
        }

        return device;
    }

    private static async Task<BtDevice?> FromAdvertisementAsync(ulong address, string name)
    {
        try
        {
            var le = await BluetoothLEDevice.FromBluetoothAddressAsync(address);
            if (le is null) return null;

            return new BtDevice
            {
                Name = name,
                Address = address,
                IsLowEnergy = true,
                LeDevice = le,
                IsPaired = IsPaired(le.DeviceInformation),
                IsConnected = le.ConnectionStatus == BluetoothConnectionStatus.Connected,
            };
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[BT] Anúncio '{name}' não resolvido: {ex.GetType().Name}");
            return null;
        }
    }

    // ---------------------------------------------------------------- ações

    /// <summary>Emparelha um dispositivo que ainda não é conhecido (clássico ou LE).</summary>
    public async Task<bool> PairAsync(BtDevice device)
    {
        if (!OperatingSystem.IsWindows()) return false;

        try
        {
            var pairing = device.LeDevice?.DeviceInformation.Pairing ?? device.Device?.DeviceInformation.Pairing ?? device.Info?.Pairing;
            if (pairing is null || !pairing.CanPair) return false;

            var result = await pairing.PairAsync();
            DebugLog.Write($"[BT] Emparelhar '{device.Name}': {result.Status}");
            return result.Status is DevicePairingResultStatus.Paired
                or DevicePairingResultStatus.AlreadyPaired;
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[BT] Erro ao emparelhar '{device.Name}': {ex.GetType().Name} hr=0x{ex.HResult:X8}");
            return false;
        }
    }

    public Task<bool> ConnectAsync(BtDevice device) => SetEnabledAsync(device, true);

    public Task<bool> DisconnectAsync(BtDevice device) => SetEnabledAsync(device, false);

    /// <summary>
    /// Liga/desliga o dispositivo. O WinRT só informa o estado — não expõe
    /// conectar/desconectar — então usamos o PnP do Windows (o launcher já corre
    /// como Administrador), que é o mesmo que "Conectar/Desconectar" do Windows.
    /// </summary>
    private static async Task<bool> SetEnabledAsync(BtDevice device, bool enabled) => await Task.Run(() =>
    {
        try
        {
            // PnP (ligar/desligar dispositivo) exige administrador. O launcher corre
            // em modo padrão, então a tarefa é delegada ao ElevationService — que
            // reabre o exe elevado e pede UAC uma vez por ação.
            var ok = ElevationService.RunElevated(
                enabled ? "pnp-enable" : "pnp-disable",
                "--name", device.Name);

            DebugLog.Write($"[BT] {(enabled ? "Conectar" : "Desconectar")} '{device.Name}': {(ok ? "ok" : "falhou (sem elevação?)")}");
            return ok;
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[BT] Erro ao alterar '{device.Name}': {ex.GetType().Name} hr=0x{ex.HResult:X8}");
            return false;
        }
    });
}
#endif
