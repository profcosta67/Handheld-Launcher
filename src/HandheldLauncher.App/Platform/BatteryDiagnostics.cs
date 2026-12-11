using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia.Threading;
using HandheldLauncher.App.Diagnostics;
using HandheldLauncher.Core.Services.Power;

#pragma warning disable CA1416 // só roda no Windows (Start confere)

namespace HandheldLauncher.App.Platform;

/// <summary>O que a tela principal informa ao coletor a cada amostra.</summary>
public readonly record struct LauncherActivityState(string State, string? Game, bool QuickSettingsOpen);

/// <summary>
/// v0.28: coletor do diagnóstico de bateria. Uma thread própria, de baixa prioridade, lê a
/// cada 30 s na bateria (2 min na tomada): consumo e carga da bateria, tempo restante do
/// Windows, quanto do processador o launcher e cada programa usaram, o que o launcher fazia,
/// brilho, Hz e TDP. Guarda em <see cref="PowerLogStore"/> e mantém a estimativa de tempo
/// restante própria (<see cref="CurrentRemaining"/>), usada pelo HUD no lugar da do Windows.
/// A cada 10 min na bateria escreve um resumo no log ([BATERIA]).
/// </summary>
public static class BatteryDiagnostics
{
    private static readonly TimeSpan BatteryInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan AcInterval = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan BrightnessEvery = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan FullCapacityEvery = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan LogSummaryEvery = TimeSpan.FromMinutes(10);
    private const int TopProcessCount = 8;

    private static Thread? _thread;
    private static volatile bool _stop;
    private static readonly AutoResetEvent _wake = new(false);
    private static readonly BatteryLifeEstimator _estimator = new();
    private static readonly object _estimateGate = new();
    private static TimeSpan? _currentRemaining;
    private static DateTime _currentRemainingAt;

    private static Func<LauncherActivityState>? _stateProvider;
    private static Dictionary<int, (string Name, TimeSpan Cpu, DateTime Start)> _lastProcs = new();
    private static TimeSpan _lastOwnCpu;
    private static DateTime _lastSampleUtc;
    private static int? _brightness;
    private static DateTime _brightnessAt = DateTime.MinValue;
    private static int? _fullMwh;
    private static DateTime _fullAt = DateTime.MinValue;
    private static DateTime _wmiRetryAt = DateTime.MinValue;
    private static int _wmiFailures;
    private static readonly List<PowerSample> _summary = new();
    private static DateTime _summaryStart = DateTime.MinValue;

    /// <summary>Tempo restante pela conta do launcher; null na tomada, sem dados ou desatualizado.</summary>
    public static TimeSpan? CurrentRemaining
    {
        get
        {
            lock (_estimateGate)
                return DateTime.UtcNow - _currentRemainingAt < TimeSpan.FromMinutes(2) ? _currentRemaining : null;
        }
    }

    private static volatile PowerSample? _lastSample;
    private static double? _currentWatts;

    /// <summary>Última amostra (para a tela "agora").</summary>
    public static PowerSample? LastSample => _lastSample;

    /// <summary>Consumo usado na conta do tempo restante (suavizado), em W.</summary>
    public static double? CurrentWatts { get { lock (_estimateGate) return _currentWatts; } }

    /// <summary>Liga o coletor. <paramref name="stateProvider"/> roda na thread da tela.</summary>
    public static void Start(Func<LauncherActivityState> stateProvider)
    {
        if (!OperatingSystem.IsWindows() || _thread is not null) return;
        _stateProvider = stateProvider;
        _thread = new Thread(Run) { IsBackground = true, Name = "BatteryDiagnostics", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    /// <summary>Para o coletor e grava o que estiver no buffer (ao fechar o launcher).</summary>
    public static void Stop()
    {
        _stop = true;
        _wake.Set();
        // deixa uma amostra em andamento terminar (sem travar: ela pode estar esperando a tela)
        try { _thread?.Join(500); } catch (Exception ex) { DebugLog.Swallowed(ex); }
        try { PowerLogStore.Shared.Flush(); } catch (Exception ex) { DebugLog.Swallowed(ex); }
    }

    /// <summary>Pede uma amostra agora (ao voltar da suspensão a estimativa recomeça).</summary>
    public static void SampleNow() => _wake.Set();

    private static void Run()
    {
        ThreadNames.RegisterCurrent("diagnóstico de bateria");
        // começa depois da abertura, que é o momento mais pesado do launcher
        if (_wake.WaitOne(TimeSpan.FromSeconds(20)) && _stop) return;
        Rebaseline(); // zera também o que a abertura acumulou

        var nextWait = BatteryInterval;
        while (!_stop)
        {
            _wake.WaitOne(nextWait);
            if (_stop) break;
            try
            {
                var state = ReadState();   // fora da medição: é espera pela tela, não trabalho
                using var _ = ActivityMeter.Measure("diagnóstico de bateria");
                nextWait = Sample(state) ? BatteryInterval : AcInterval;
            }
            catch (Exception ex)
            {
                DebugLog.Write($"[BATERIA] Falha na amostra: {ex.Message}");
                nextWait = AcInterval;
            }
        }
    }

    /// <summary>Lê, guarda e atualiza a estimativa. true = está na bateria.</summary>
    private static bool Sample(LauncherActivityState state)
    {
        var now = DateTime.UtcNow;
        var seconds = (now - _lastSampleUtc).TotalSeconds;
        _lastSampleUtc = now;
        if (seconds <= 0) return true;
        // Suspensão (ou o launcher travado) no meio: o intervalo não foi "na bateria fazendo algo"
        // — contaria horas com a leitura de um instante. Recomeça as bases e não grava esta.
        if (seconds > BatteryLifeEstimator.MaxGap.TotalSeconds)
        {
            Rebaseline();
            DebugLog.Write($"[BATERIA] Intervalo de {seconds / 60:0} min sem amostra (suspensão?) — recomeçando a contagem.");
            return true;
        }

        var power = ReadPowerStatus();
        var onAc = power?.OnAc ?? true;
        var (watts, remainingMwh) = ReadBatteryWmi();
        if (!onAc && (now - _fullAt > FullCapacityEvery || _fullMwh is null)) { _fullMwh = ReadFullCapacity(); _fullAt = now; }
        if (now - _brightnessAt > BrightnessEvery) { _brightness = ReadBrightness(); _brightnessAt = now; }

        var cores = Math.Max(1, Environment.ProcessorCount);
        double? ownCpu = null;
        if (OwnCpu() is { } cpu)
        {
            ownCpu = Math.Max(0, (cpu - _lastOwnCpu).TotalSeconds) / (seconds * cores) * 100;
            _lastOwnCpu = cpu;
        }

        // processos só na bateria: na tomada o consumo não importa e a varredura custa
        List<ProcessCpu>? top = null;
        double? systemCpu = null;
        var procs = onAc ? null : ReadProcesses();
        if (procs is not null && _lastProcs.Count > 0)
        {
            var byName = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var (pid, p) in procs)
            {
                if (!_lastProcs.TryGetValue(pid, out var prev) || prev.Start != p.Start) continue;
                var d = (p.Cpu - prev.Cpu).TotalSeconds;
                if (d <= 0) continue;
                byName[p.Name] = byName.GetValueOrDefault(p.Name) + d;
            }
            systemCpu = byName.Values.Sum() / (seconds * cores) * 100;
            top = byName.OrderByDescending(kv => kv.Value).Take(TopProcessCount)
                .Select(kv => new ProcessCpu { Name = kv.Key, CpuPercent = Math.Round(kv.Value / (seconds * cores) * 100, 2) })
                .ToList();
            _lastProcs = procs;
        }
        else _lastProcs = procs ?? new();   // na tomada fica vazio; a 1ª amostra na bateria só cria a base

        var activities = ActivityMeter.TakeSnapshot();

        double? ourMin;
        lock (_estimateGate)
        {
            ourMin = _estimator.Update(now, onAc, watts, remainingMwh);
            _currentRemaining = ourMin is { } m ? TimeSpan.FromMinutes(m) : null;
            _currentRemainingAt = now;
            _currentWatts = _estimator.Watts;
        }

        var sample = new PowerSample
        {
            Utc = now,
            Seconds = Math.Round(seconds, 1),
            OnAc = onAc,
            Percent = power?.Percent,
            RemainingMwh = remainingMwh,
            FullMwh = _fullMwh,
            Watts = watts is { } w ? Math.Round(w, 2) : null,
            WindowsRemainingMinutes = power?.RemainingSeconds is { } rs and > 0 ? Math.Round(rs / 60.0, 1) : null,
            OurRemainingMinutes = ourMin is { } om ? Math.Round(om, 1) : null,
            State = state.State,
            Game = state.Game,
            QuickSettingsOpen = state.QuickSettingsOpen,
            LauncherCpuPercent = ownCpu is { } oc ? Math.Round(oc, 3) : null,
            SystemCpuPercent = systemCpu is { } sc ? Math.Round(sc, 2) : null,
            TopProcesses = top,
            ActivityMs = activities.Count > 0 ? activities.ToDictionary(kv => kv.Key, kv => Math.Round(kv.Value.Ms, 2)) : null,
            ActivityCount = activities.Count > 0 ? activities.ToDictionary(kv => kv.Key, kv => kv.Value.Count) : null,
            BrightnessPercent = _brightness,
            RefreshHz = ReadRefreshHz(),
            TdpWatts = GameSessionInfo.SmartTdpWatts > 0 ? GameSessionInfo.SmartTdpWatts
                : WindowsHardwareService.LastAppliedSplWatts > 0 ? WindowsHardwareService.LastAppliedSplWatts : null,
        };
        PowerLogStore.Shared.Append(sample);
        _lastSample = sample;
        NoteForSummary(sample);
        return !onAc;
    }

    private static void Rebaseline()
    {
        _lastSampleUtc = DateTime.UtcNow;
        _lastOwnCpu = OwnCpu() ?? _lastOwnCpu;
        _lastProcs = ReadProcesses();
        ActivityMeter.TakeSnapshot();
    }

    private static TimeSpan? OwnCpu()
    {
        try
        {
            using var me = Process.GetCurrentProcess();
            return me.TotalProcessorTime;
        }
        catch (Exception ex)
        {
            DebugLog.Swallowed(ex);
            return null;
        }
    }

    private static Dictionary<int, TimeSpan> _threadCpuAtStart = new();
    private static (int G0, int G2, long Bytes) _gcAtStart;

    /// <summary>
    /// CPU de cada thread do launcher agora (id do Windows → tempo). Direto no Windows
    /// (OpenThread + GetThreadTimes): pelo ProcessThread do .NET a lista saiu vazia na beta.79.
    /// </summary>
    private static string _threadReadNote = "";

    /// <summary>
    /// Tempo de processador de cada thread do launcher (id do Windows → tempo). Lista as threads
    /// pelo "retrato" do Windows (Toolhelp), sem passar pelo Process.Threads, e lê os tempos com
    /// GetThreadTimes. Quando não sai nada, <see cref="_threadReadNote"/> diz por quê (vai no log).
    /// </summary>
    private static Dictionary<int, TimeSpan> ReadThreadCpu()
    {
        var d = new Dictionary<int, TimeSpan>();
        var pid = (uint)Environment.ProcessId;
        int listed = 0, opened = 0, lastError = 0;
        var snap = CreateToolhelp32Snapshot(Th32csSnapThread, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1))
        {
            _threadReadNote = $"retrato das threads falhou (erro {Marshal.GetLastWin32Error()})";
            return d;
        }
        try
        {
            var entry = new THREADENTRY32 { dwSize = (uint)Marshal.SizeOf<THREADENTRY32>() };
            var ok = Thread32First(snap, ref entry);
            while (ok)
            {
                if (entry.th32OwnerProcessID == pid)
                {
                    listed++;
                    var h = OpenThread(ThreadQueryLimitedInformation, false, entry.th32ThreadID);
                    if (h == IntPtr.Zero) lastError = Marshal.GetLastWin32Error();
                    else
                    {
                        opened++;
                        try
                        {
                            if (GetThreadTimes(h, out _, out _, out var kernel, out var user))
                                d[(int)entry.th32ThreadID] = TimeSpan.FromTicks(kernel + user);
                            // Nome que o .NET/Avalonia deu à thread (Thread.Name vira descrição no Windows).
                            if (!OsThreadNames.ContainsKey((int)entry.th32ThreadID)
                                && GetThreadDescription(h, out var desc) >= 0 && desc != IntPtr.Zero)
                            {
                                try
                                {
                                    var name = Marshal.PtrToStringUni(desc);
                                    OsThreadNames[(int)entry.th32ThreadID] = string.IsNullOrWhiteSpace(name) ? "" : name!;
                                }
                                finally { LocalFree(desc); }
                            }
                            else lastError = Marshal.GetLastWin32Error();
                        }
                        finally { CloseHandle(h); }
                    }
                }
                entry.dwSize = (uint)Marshal.SizeOf<THREADENTRY32>();
                ok = Thread32Next(snap, ref entry);
            }
        }
        finally { CloseHandle(snap); }
        _threadReadNote = $"{listed} threads, {opened} abertas, {d.Count} com tempo{(lastError != 0 ? $", último erro {lastError}" : "")}";
        return d;
    }

    private const uint Th32csSnapThread = 0x00000004;
    private static readonly Dictionary<int, string> OsThreadNames = new();

    [DllImport("kernel32.dll")]
    private static extern int GetThreadDescription(IntPtr thread, out IntPtr description);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr mem);

    [StructLayout(LayoutKind.Sequential)]
    private struct THREADENTRY32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ThreadID;
        public uint th32OwnerProcessID;
        public int tpBasePri;
        public int tpDeltaPri;
        public uint dwFlags;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool Thread32First(IntPtr snapshot, ref THREADENTRY32 entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool Thread32Next(IntPtr snapshot, ref THREADENTRY32 entry);

    private const uint ThreadQueryLimitedInformation = 0x0800;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenThread(uint access, bool inherit, uint threadId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetThreadTimes(IntPtr thread, out long creation, out long exit, out long kernel, out long user);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    private static string DescribeThreads(double seconds)
    {
        var now = ReadThreadCpu();
        var cores = Math.Max(1, Environment.ProcessorCount);
        var top = now.Select(kv => (Id: kv.Key, Delta: kv.Value - _threadCpuAtStart.GetValueOrDefault(kv.Key)))
            .Where(x => x.Delta > TimeSpan.Zero)
            .OrderByDescending(x => x.Delta)
            .Take(10)
            .Select(x => $"{ThreadNames.Get(x.Id) ?? (OsThreadNames.TryGetValue(x.Id, out var os) && os.Length > 0 ? os : $"thread {x.Id}")} {x.Delta.TotalSeconds / (seconds * cores) * 100:0.00}%")
            .ToList();
        // Soma de todas as threads e quantas passaram de 0,05%: gasto espalhado (muitas threads
        // acordando um pouco) não aparece nas 6 maiores.
        var allDeltas = now.Select(kv => kv.Value - (_threadCpuAtStart.TryGetValue(kv.Key, out var b) ? b : TimeSpan.Zero))
            .Where(d => d > TimeSpan.Zero).ToList();
        var totalPct = allDeltas.Sum(d => d.TotalSeconds) / (seconds * cores) * 100;
        var busy = allDeltas.Count(d => d.TotalSeconds / (seconds * cores) * 100 >= 0.05);
        top.Add($"[todas as {now.Count} threads: {totalPct:0.00}%, {busy} acima de 0,05%]");   // a lista era preguiçosa e só era calculada DEPOIS da troca abaixo: tudo dava zero
        _threadCpuAtStart = now;
        var list = string.Join(", ", top);
        // GC: muita alocação vira trabalho do coletor (aparece como tempo de thread sem nome).
        var gcNow = (G0: GC.CollectionCount(0), G2: GC.CollectionCount(2), Bytes: GC.GetTotalAllocatedBytes());
        var mins = Math.Max(seconds / 60.0, 0.01);
        var gc = _gcAtStart.Bytes == 0 ? "" :
            $"; memória alocada {(gcNow.Bytes - _gcAtStart.Bytes) / mins / 1048576.0:0.0} MB/min, coletas {(gcNow.G0 - _gcAtStart.G0) / mins:0}/min (completas {gcNow.G2 - _gcAtStart.G2})";
        _gcAtStart = gcNow;
        return (list.Length == 0 ? $"sem dados ({_threadReadNote})" : list) + gc;
    }

    private static void NoteForSummary(PowerSample s)
    {
        if (s.OnAc) { _summary.Clear(); _summaryStart = DateTime.MinValue; return; }
        if (_summary.Count == 0) { _summaryStart = s.Utc; _threadCpuAtStart = ReadThreadCpu(); _gcAtStart = (GC.CollectionCount(0), GC.CollectionCount(2), GC.GetTotalAllocatedBytes()); }
        _summary.Add(s);
        if (s.Utc - _summaryStart < LogSummaryEvery) return;
        try
        {
            var r = PowerReport.Build(_summary);
            var states = string.Join(", ", r.ByState.Select(x => $"{x.State} {x.Minutes:0} min {x.AvgWatts:0.0} W"));
            var fx = string.Join(", ", r.Activities.Take(5).Select(a => $"{a.Name} {a.MsPerMinute:0} ms/min ({a.WakeupsPerMinute:0}x)"));
            var procs = string.Join(", ", r.TopProcesses.Take(6).Select(p => $"{p.Name} {p.CpuPercent:0.0}%"));
            var periodSeconds = (s.Utc - _summaryStart).TotalSeconds + s.Seconds;
            DebugLog.Write($"[BATERIA] Threads do launcher que mais gastaram: {DescribeThreads(periodSeconds)}.");
            var allocMins = Math.Max(periodSeconds / 60, 0.01);
            var alloc = ActivityMeter.TakeAllocationSnapshot().OrderByDescending(kv => kv.Value).Take(6)
                .Select(kv => $"{kv.Key} {kv.Value / allocMins / 1048576.0:0.0} MB/min");
            DebugLog.Write($"[BATERIA] Memória alocada por função: {string.Join(", ", alloc)}.");
            DebugLog.Write($"[BATERIA] {r.BatteryMinutes:0} min: média {r.AvgWatts:0.0} W ({states}); launcher {r.LauncherCpuPercent:0.00}% do processador — {fx}. Processos: {procs}. Restante: Windows {s.WindowsRemainingMinutes:0} min, launcher {s.OurRemainingMinutes:0} min.");
        }
        catch (Exception ex) { DebugLog.Swallowed(ex); }
        _summary.Clear();
    }

    private static LauncherActivityState ReadState()
    {
        var provider = _stateProvider;
        if (provider is null) return new(PowerState.Background, null, false);
        try
        {
            var op = Dispatcher.UIThread.InvokeAsync(provider, DispatcherPriority.Normal);
            return op.GetTask().Wait(TimeSpan.FromSeconds(2)) ? op.Result : new(PowerState.Background, null, false);
        }
        catch (Exception ex)
        {
            DebugLog.Swallowed(ex);
            return new(PowerState.Background, null, false);
        }
    }

    private static Dictionary<int, (string Name, TimeSpan Cpu, DateTime Start)> ReadProcesses()
    {
        var result = new Dictionary<int, (string, TimeSpan, DateTime)>();
        Process[] all;
        try { all = Process.GetProcesses(); }
        catch (Exception ex) { DebugLog.Swallowed(ex); return result; }
        foreach (var p in all)
        {
            try
            {
                if (p.Id == 0) continue;
                result[p.Id] = (p.ProcessName, p.TotalProcessorTime, p.StartTime);
            }
            catch
            {
                // processo protegido ou que acabou de fechar: fica de fora
            }
            finally { p.Dispose(); }
        }
        return result;
    }

    // --- leituras do Windows ---------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte Reserved1;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

    private static (bool OnAc, int? Percent, int? RemainingSeconds)? ReadPowerStatus()
    {
        try
        {
            if (!GetSystemPowerStatus(out var st)) return null;
            if ((st.BatteryFlag & 128) != 0) return null; // sem bateria
            int? pct = st.BatteryLifePercent <= 100 ? st.BatteryLifePercent : null;
            int? left = st.BatteryLifeTime > 0 ? st.BatteryLifeTime : null;
            return (st.ACLineStatus == 1, pct, left);
        }
        catch (Exception ex)
        {
            DebugLog.Swallowed(ex);
            return null;
        }
    }

    private static (double? Watts, int? RemainingMwh) ReadBatteryWmi()
    {
        if (DateTime.UtcNow < _wmiRetryAt) return (null, null);
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI",
                "SELECT DischargeRate, ChargeRate, RemainingCapacity FROM BatteryStatus");
            double? watts = null;
            int? mwh = null;
            using var results = searcher.Get();
            foreach (var item in results)
            {
                using var mo = (ManagementObject)item;
                var discharge = Convert.ToDouble(mo["DischargeRate"] ?? 0);
                var charge = Convert.ToDouble(mo["ChargeRate"] ?? 0);
                var capacity = Convert.ToInt32(mo["RemainingCapacity"] ?? 0);
                if (capacity > 0) mwh = (mwh ?? 0) + capacity;
                if (discharge > 0) watts = (watts ?? 0) + discharge / 1000.0;
                else if (charge > 0) watts = (watts ?? 0) - charge / 1000.0;
            }
            _wmiFailures = 0;
            return (watts, mwh);
        }
        catch (Exception ex)
        {
            // falha passageira é comum logo depois da suspensão: tenta de novo, cada vez mais espaçado
            _wmiFailures++;
            _wmiRetryAt = DateTime.UtcNow.AddMinutes(Math.Min(30, _wmiFailures * 2));
            if (_wmiFailures <= 3) DebugLog.Write($"[BATERIA] WMI BatteryStatus indisponível ({_wmiFailures}ª vez): {ex.Message}");
            return (null, null);
        }
    }

    private static int? ReadFullCapacity()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity");
            using var results = searcher.Get();
            int? total = null;
            foreach (var item in results)
            {
                using var mo = (ManagementObject)item;
                var v = Convert.ToInt32(mo["FullChargedCapacity"] ?? 0);
                if (v > 0) total = (total ?? 0) + v;
            }
            return total;
        }
        catch (Exception ex)
        {
            DebugLog.Swallowed(ex);
            return null;
        }
    }

    private static int? ReadBrightness()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
            using var results = searcher.Get();
            foreach (var item in results)
            {
                using var mo = (ManagementObject)item;
                return Convert.ToInt32(mo["CurrentBrightness"] ?? 0);
            }
        }
        catch
        {
            // monitor externo / sem suporte: sem leitura
        }
        return null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public int dmDisplayOrientation;
        public int dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsW(string? deviceName, int modeNum, ref DEVMODE devMode);

    private static int? ReadRefreshHz()
    {
        try
        {
            var dm = new DEVMODE { dmDeviceName = "", dmFormName = "" };
            dm.dmSize = (short)Marshal.SizeOf<DEVMODE>();
            return EnumDisplaySettingsW(null, -1, ref dm) && dm.dmDisplayFrequency > 1 ? dm.dmDisplayFrequency : null;
        }
        catch (Exception ex)
        {
            DebugLog.Swallowed(ex);
            return null;
        }
    }
}
