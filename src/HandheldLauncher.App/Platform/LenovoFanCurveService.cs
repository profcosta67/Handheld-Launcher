using System.Management;
using HandheldLauncher.App.Diagnostics;

namespace HandheldLauncher.App.Platform;

/// <summary>
/// Lenovo Legion Go Fan Method WMI interface (GUID 92549549-4BDE-4F06-AC04-CE8BF898DBAA).
/// Only enables writes on the explicitly supported Legion Go 8AHP2 model.
/// The firmware table is always read before a complete-table write.
/// </summary>
public sealed class LenovoFanCurveService : IDisposable
{
    private const string Namespace = @"root\WMI";
    private const string Query = "SELECT * FROM LENOVO_FAN_METHOD";
    private const int PointCount = 10;
    private static readonly int[] Temperatures = [10,20,30,40,50,60,70,80,90,100];
    private readonly object _sync = new();
    private int[]? _original;
    private bool _hasWrittenCurve;
    private bool _disposed;

    public bool IsSupportedModel
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            try
            {
                using var searcher = new ManagementObjectSearcher(
                    @"root\CIMV2", "SELECT Manufacturer FROM Win32_ComputerSystem");
                foreach (ManagementObject item in searcher.Get())
                {
                    using (item)
                    {
                        var manufacturer = item["Manufacturer"]?.ToString() ?? string.Empty;
                        return manufacturer.Contains("Lenovo", StringComparison.OrdinalIgnoreCase)
                            && GetProductVersion()?.Equals("Legion Go 8AHP2", StringComparison.OrdinalIgnoreCase) == true;
                    }
                }
            }
            catch (Exception ex) { DebugLog.Write($"[FAN] Falha ao validar DMI: {ex.Message}"); }
            return false;
        }
    }

    public static string? GetProductVersion()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\CIMV2", "SELECT Version FROM Win32_ComputerSystemProduct");
            foreach (ManagementObject item in searcher.Get())
            {
                try { return item["Version"]?.ToString(); }
                finally { item.Dispose(); }
            }
        }
        catch (Exception ex) { DebugLog.Write($"[FAN] Não foi possível identificar o modelo: {ex.Message}"); }
        return null;
    }

    public bool TryRead(out int[] curve, out string message)
    {
        lock (_sync)
        {
            curve = [];
            if (!IsSupportedModel) { message = "Disponível somente no Legion Go 2 (8AHP2)."; return false; }
            try
            {
                var result = InvokeGet();
                if (result is null) { message = "A interface Fan Method não está disponível."; return false; }
                curve = result;
                _original ??= (int[])result.Clone();
                message = "Curva original lida com sucesso.";
                return true;
            }
            catch (Exception ex)
            {
                message = $"Falha ao ler a curva: {ex.GetBaseException().Message}";
                DebugLog.Write("[FAN] " + message);
                return false;
            }
        }
    }

    public bool TryApplyPreset(string mode, out string message)
    {
#if WINDOWS
        // 0.31: pelo ajudante privilegiado quando ele estiver no ar (ele guarda a curva original).
        if (!WindowsHardwareService.IsHelperProcess && PrivilegedHelperClient.ShouldUse
            && PrivilegedHelperClient.Fan(mode, out var helperMessage) is { } viaHelper)
        {
            message = helperMessage;
            return viaHelper;
        }
#endif
        lock (_sync)
        {
            if (!IsSupportedModel) { message = "Modelo não suportado."; return false; }
            try
            {
                var current = InvokeGet();
                if (current is null) { message = "Fan Method indisponível."; return false; }
                _original ??= (int[])current.Clone();
                var target = BuildPreset(mode, current);
                // Se o alvo já é a curva atual, não precisa enviar nem reler
if (target.SequenceEqual(current))
{
    message = $"Curva {mode} já é a atual — nada a alterar.";
    DebugLog.Write($"[FAN] {mode}: alvo igual à curva atual, pulando Set.");
    return true;
}
                if (!InvokeSet(target))
                {
                    try { InvokeSet(current); }
                    catch (Exception ex) { DebugLog.Write($"[FAN] Falha ao reenviar curva anterior após recusa do firmware: {ex.Message}"); }
                    message = "O firmware recusou a curva; tabela anterior reenviada.";
                    return false;
                }
                _hasWrittenCurve = true;
                var verify = InvokeGet();
                if (verify is null || !verify.SequenceEqual(target))
                {
                    // Revert to the exact table read immediately before this write.
                    InvokeSet(current);
                    var rollback = InvokeGet();
                    if (rollback is not null && rollback.SequenceEqual(current)
                        && _original is not null && rollback.SequenceEqual(_original))
                        _hasWrittenCurve = false;
                    message = "A leitura de confirmação divergiu; curva anterior reenviada.";
                    DebugLog.Write("[FAN] Readback divergente; curva anterior restaurada.");
                    return false;
                }
                message = $"Curva {mode} aplicada e confirmada pelo firmware.";
                DebugLog.Write($"[FAN] Perfil {mode} aplicado; pontos: {string.Join(",", verify)}.");
                return true;
            }
            catch (Exception ex)
            {
                message = $"Falha ao aplicar curva: {ex.GetBaseException().Message}";
                DebugLog.Write("[FAN] " + message);
                return false;
            }
        }
    }

    public void RestoreOriginal()
    {
#if WINDOWS
        // 0.31: a curva pode ter sido gravada pelo ajudante; ele restaura a dele (e aqui segue a local, se houver).
        if (!WindowsHardwareService.IsHelperProcess && PrivilegedHelperClient.ShouldUse)
            PrivilegedHelperClient.FanRestore();
#endif
        lock (_sync)
        {
            if (_disposed || !_hasWrittenCurve || _original is null || !IsSupportedModel) return;
            try
            {
                var current = InvokeGet();
                if (current is null) return;
                if (current.SequenceEqual(_original))
                {
                    _original = null;
                    _hasWrittenCurve = false;
                    return;
                }
                if (InvokeSet(_original))
                {
                    var verify = InvokeGet();
                    if (verify is not null && verify.SequenceEqual(_original))
                    {
                        DebugLog.Write("[FAN] Curva original restaurada e confirmada.");
                        _original = null;
                        _hasWrittenCurve = false;
                    }
                    else DebugLog.Write("[FAN] Restauração solicitada, mas leitura de confirmação divergiu; backup mantido.");
                }
                else DebugLog.Write("[FAN] Firmware recusou a restauração da curva original; backup mantido.");
            }
            catch (Exception ex) { DebugLog.Write($"[FAN] Falha ao restaurar curva original: {ex.GetBaseException().Message}; backup mantido."); }
        }
    }

    private int[]? InvokeGet()
    {
        using var searcher = new ManagementObjectSearcher(Namespace, Query);
        foreach (ManagementObject item in searcher.Get())
        {
            using (item)
            using (var input = item.GetMethodParameters("Fan_Get_Table"))
            {
                input["FanID"] = (byte)1;
                input["SensorID"] = (byte)1;
                using var output = item.InvokeMethod("Fan_Get_Table", input, null);
                if (output is null)
                    throw new InvalidDataException("Fan_Get_Table não retornou objeto de saída.");

                // O contrato WMI define duas tabelas independentes:
                // FanTable/FanTableSize e SensorTable/SensorTableSize.
                // FanTable contém somente os valores de controle; SensorTable contém temperaturas.
                if (output["FanTableSize"] is null || output["SensorTableSize"] is null)
                    throw new InvalidDataException("Fan_Get_Table não retornou FanTableSize e SensorTableSize.");

                int speedCount = Convert.ToInt32(output["FanTableSize"]);
                int tempCount = Convert.ToInt32(output["SensorTableSize"]);
                if (speedCount != PointCount || tempCount != PointCount)
                    throw new InvalidDataException($"Tabela inesperada: {speedCount} pontos de velocidade e {tempCount} temperaturas; esperados {PointCount} de cada.");

                if (output["FanTable"] is not uint[] speedData)
                    throw new InvalidDataException($"FanTable possui tipo inesperado: {output["FanTable"]?.GetType().FullName ?? "null"}.");
                if (output["SensorTable"] is not uint[] temperatureData)
                    throw new InvalidDataException($"SensorTable possui tipo inesperado: {output["SensorTable"]?.GetType().FullName ?? "null"}.");
                if (speedData.Length < speedCount || temperatureData.Length < tempCount)
                    throw new InvalidDataException($"Tabelas WMI truncadas: FanTable={speedData.Length}/{speedCount}, SensorTable={temperatureData.Length}/{tempCount}.");

                var speeds = new int[PointCount];
                for (int i = 0; i < PointCount; i++)
                {
                    if (speedData[i] > 115)
                        throw new InvalidDataException($"Valor de controle fora da faixa validada no Legion Go: {speedData[i]}.");
                    if (temperatureData[i] != Temperatures[i])
                        throw new InvalidDataException($"Temperatura inesperada no ponto {i + 1}: {temperatureData[i]}°C; esperado {Temperatures[i]}°C.");
                    speeds[i] = (int)speedData[i];
                }
                DebugLog.Write($"[FAN] Fan_Get_Table lido: FanTableSize={speedCount}, SensorTableSize={tempCount}; controles={string.Join(",", speeds)}.");
                return speeds;
            }
        }
        return null;
    }

    private bool InvokeSet(int[] speeds)
    {
        if (speeds.Length != PointCount || speeds.Any(v => v is < 0 or > 115))
            throw new ArgumentOutOfRangeException(nameof(speeds), "A curva deve conter dez valores entre 0 e 115.");
        using var searcher = new ManagementObjectSearcher(Namespace, Query);
        foreach (ManagementObject item in searcher.Get())
        {
            using (item)
            using (var input = item.GetMethodParameters("Fan_Set_Table"))
            {
                var payload = new byte[64];
                payload[0] = 0xff;
                payload[1] = 0x01;
                WriteUInt32(payload, 2, PointCount);
                for (int i = 0; i < PointCount; i++) WriteUInt16(payload, 6 + i * 2, speeds[i]);
                payload[26] = 1; // temperature type
                WriteUInt32(payload, 27, PointCount);
                for (int i = 0; i < PointCount; i++) WriteUInt16(payload, 31 + i * 2, Temperatures[i]);
                payload[51] = 0x5a;
                WriteUInt16(payload, 53, 100);
                input["FanTable"] = payload;
                // Fan_Set_Table é declarado no MOF da Lenovo como método void,
                // sem parâmetros de saída. Portanto, output == null não significa
                // rejeição: a confirmação real é feita relendo a curva em TryApplyPreset.
                using var output = item.InvokeMethod("Fan_Set_Table", input, null);
                if (output?.Properties["ReturnValue"]?.Value is not null
                    && Convert.ToUInt32(output["ReturnValue"]) != 0)
                    throw new InvalidOperationException($"Fan_Set_Table retornou código {output["ReturnValue"]}.");
                DebugLog.Write($"[FAN] Fan_Set_Table enviado; objeto de saída={(output is null ? "ausente (esperado para método void)" : "presente")}. Aguardando leitura de confirmação.");
                return true;
            }
        }
        return false;
    }

    private static int[] BuildPreset(string mode, int[] current)
{
    // Presets calibrados pro Legion Go 2 (controles 0-115)
    int[] values = mode switch
    {
        "Silencioso" => [5, 10, 15, 20, 30, 40, 50, 65, 80, 95],
        "Normal"     => [15, 20, 25, 30, 40, 55, 70, 85, 95, 100],
        "Desempenho" => [20, 25, 35, 45, 60, 72, 84, 94, 100, 100],
        "Boost"      => [27, 29, 32, 36, 50, 70, 85, 95, 100, 100],
        _ => throw new ArgumentException("O modo Automático não grava uma curva.", nameof(mode))
    };

    // Piso de segurança: nunca abaixo disso (protege contra superaquecimento)
    int[] floor = [0, 0, 0, 0, 5, 10, 15, 20, 30, 50];

    // Silent/Normal: permite ficar MAIS SUAVE que a curva atual
    // Desempenho/Boost: mantém o piso da curva atual (nunca menos agressivo)
    bool allowBelowCurrent = mode is "Silencioso" or "Normal";

    for (int i = 0; i < PointCount; i++)
    {
        values[i] = Math.Max(values[i], floor[i]);
        if (!allowBelowCurrent)
            values[i] = Math.Max(values[i], current[i]);
        if (i > 0)
            values[i] = Math.Max(values[i], values[i - 1]);   // monotônico
    }
    return values;
}

    private static void WriteUInt16(byte[] target, int offset, int value)
    {
        target[offset] = (byte)(value & 0xff);
        target[offset + 1] = (byte)((value >> 8) & 0xff);
    }

    private static void WriteUInt32(byte[] target, int offset, int value)
    {
        for (int i = 0; i < 4; i++) target[offset + i] = (byte)((value >> (8 * i)) & 0xff);
    }

    public void Dispose()
    {
        if (_disposed) return;
        RestoreOriginal();
        _disposed = true;
    }
}
