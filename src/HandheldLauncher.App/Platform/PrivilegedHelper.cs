#if WINDOWS
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using HandheldLauncher.App.Diagnostics;

namespace HandheldLauncher.App.Platform;

/// <summary>
/// 0.31 — ajudante privilegiado (docs/admin-helper.md, etapa 2). O mesmo HandheldLauncher.exe
/// com <c>--privileged-helper</c>: sem janela, elevado, executa uma LISTA FECHADA de ações de
/// hardware pedidas pelo launcher por um named pipe local:
/// <list type="bullet">
/// <item><c>ping</c> → versão do ajudante;</item>
/// <item><c>tdp &lt;modo&gt;</c> → só modos do launcher (perfis ou "Custom:N" dentro do teto do aparelho);</item>
/// <item><c>fan &lt;perfil&gt;</c> → só Silencioso/Normal/Desempenho/Boost;</item>
/// <item><c>temp</c> → temperatura do processador (LibreHardwareMonitor).</item>
/// </list>
/// Nada de "rodar comando qualquer". O pipe só aceita o usuário atual (mais SYSTEM e
/// administradores), nunca a rede. Nesta etapa o launcher continua administrador: ele mesmo abre o
/// ajudante (sem UAC, herda a elevação) com <c>--parent</c> e o ajudante sai quando o launcher sai.
/// Se o ajudante falhar, o launcher faz a ação ele mesmo (caminho antigo).
/// </summary>
internal static class PrivilegedHelper
{
    public const string Argument = "--privileged-helper";
    private const int MaxArgLength = 40;

    public static string PipeName => $"HandheldLauncher.Privileged.{Process.GetCurrentProcess().SessionId}";

    private static WindowsHardwareService? _hardware;
    private static LenovoFanCurveService? _fan;
    private static HandheldLauncher.App.Services.IHardwareMonitorService? _monitor;
    private static readonly object HardwareSync = new();

    /// <summary>Ponto de entrada do processo ajudante. Devolve o código de saída.</summary>
    public static int Run(string[] args)
    {
        if (!ElevationService.IsElevated)
        {
            DebugLog.Write("[AJUDANTE] Aberto sem administrador — nada a fazer; saindo.");
            return 3;
        }

        using var single = new Mutex(true, @"Local\HandheldLauncher_PrivilegedHelper", out var createdNew);
        if (!createdNew)
        {
            DebugLog.Write("[AJUDANTE] Já existe um ajudante rodando nesta sessão; saindo.");
            return 0;
        }

        var parentPid = 0;
        var i = Array.IndexOf(args, "--parent");
        if (i >= 0 && i + 1 < args.Length) int.TryParse(args[i + 1], out parentPid);

        WindowsHardwareService.IsHelperProcess = true;
        DebugLog.Write($"[AJUDANTE] Rodando (pid={Environment.ProcessId}, pipe={PipeName}, pai={(parentPid > 0 ? parentPid.ToString() : "nenhum")}).");
        using var stop = new CancellationTokenSource();
        if (parentPid > 0) WatchParent(parentPid, stop);

        try
        {
            while (!stop.IsCancellationRequested)
            {
                var server = CreateServer();
                try
                {
                    server.WaitForConnectionAsync(stop.Token).GetAwaiter().GetResult();
                }
                catch (OperationCanceledException) { server.Dispose(); break; }
                _ = Task.Run(() => Serve(server));
            }
        }
        catch (Exception ex) { DebugLog.Write($"[AJUDANTE] Erro no pipe: {ex.GetType().Name}: {ex.Message}"); return 1; }
        lock (HardwareSync)
        {
            try { _fan?.Dispose(); } catch { }   // devolve a curva original da ventoinha, como o launcher fazia
        }
        DebugLog.Write("[AJUDANTE] Encerrado.");
        return 0;
    }

    private static void WatchParent(int pid, CancellationTokenSource stop)
    {
        try
        {
            var parent = Process.GetProcessById(pid);
            _ = Task.Run(() =>
            {
                try { parent.WaitForExit(); } catch { }
                DebugLog.Write("[AJUDANTE] O launcher fechou — encerrando o ajudante.");
                stop.Cancel();
            });
        }
        catch { stop.Cancel(); }   // pai já não existe
    }

    private static NamedPipeServerStream CreateServer()
    {
        var security = new PipeSecurity();
        using var me = WindowsIdentity.GetCurrent();
        var user = me.User!;
        security.SetOwner(user);
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        return NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.InOut, 4, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 1024, 1024, security);
    }

    private static void Serve(NamedPipeServerStream server)
    {
        using (server)
        {
            try
            {
                using var reader = new StreamReader(server, Encoding.UTF8, false, 1024, leaveOpen: true);
                using var writer = new StreamWriter(server, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
                var line = reader.ReadLine();
                if (line is null || line.Length > 200) return;
                writer.WriteLine(Handle(line));
            }
            catch (Exception ex) { DebugLog.Write($"[AJUDANTE] Conexão falhou: {ex.GetType().Name}: {ex.Message}"); }
        }
    }

    /// <summary>Executa um pedido. Resposta: "ok [dado]" ou "err motivo".</summary>
    internal static string Handle(string line)
    {
        var parts = line.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return "err vazio";
        var op = parts[0];
        var arg = parts.Length > 1 ? parts[1].Trim() : string.Empty;
        if (arg.Length > MaxArgLength) return "err argumento longo";

        switch (op)
        {
            case "ping":
                return "ok " + (typeof(PrivilegedHelper).Assembly.GetName().Version?.ToString() ?? "?");

            case "tdp":
            {
                if (!IsValidTdpMode(arg)) { DebugLog.Write($"[AJUDANTE] TDP recusado (modo inválido): '{arg}'"); return "err modo"; }
                lock (HardwareSync)
                {
                    _hardware ??= new WindowsHardwareService();
                    var ok = _hardware.SetTdpMode(arg);
                    DebugLog.Write($"[AJUDANTE] TDP {arg}: {(ok ? "aplicado" : "não aplicado")}.");
                    return ok ? $"ok {WindowsHardwareService.LastAppliedSplWatts}" : "err tdp";
                }
            }

            case "fan":
            {
                if (arg is not ("Silencioso" or "Normal" or "Desempenho" or "Boost")) { DebugLog.Write($"[AJUDANTE] Ventoinha recusada (perfil inválido): '{arg}'"); return "err perfil"; }
                lock (HardwareSync)
                {
                    _fan ??= new LenovoFanCurveService();
                    var ok = _fan.TryApplyPreset(arg, out var message);
                    DebugLog.Write($"[AJUDANTE] Ventoinha {arg}: {message}");
                    return ok ? "ok" : "err " + Sanitize(message);
                }
            }

            case "fan-auto":
            {
                lock (HardwareSync)
                {
                    _fan?.RestoreOriginal();
                    DebugLog.Write("[AJUDANTE] Ventoinha: curva original restaurada (Automático).");
                    return "ok";
                }
            }

            case "temp":
            {
                lock (HardwareSync)
                {
                    _monitor ??= HandheldLauncher.App.Services.HardwareMonitor.Create();
                    var t = _monitor.GetCpuTemperature();
                    return t is { } v && v > 0 ? "ok " + v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) : "err sem leitura";
                }
            }

            default:
                DebugLog.Write($"[AJUDANTE] Pedido desconhecido recusado: '{op}'");
                return "err desconhecido";
        }
    }

    /// <summary>Perfis do launcher ou "Custom:N" (N inteiro). O teto do aparelho é aplicado pelo próprio SetTdpMode.</summary>
    internal static bool IsValidTdpMode(string mode)
    {
        if (string.IsNullOrWhiteSpace(mode)) return false;
        if (HandheldLauncher.Core.Services.TdpProfiles.IsCustom(mode))
            return HandheldLauncher.Core.Services.TdpProfiles.WattsFor(mode) is > 0;
        return Array.IndexOf(HandheldLauncher.Core.Services.TdpProfiles.Presets, mode) >= 0;
    }

    private static string Sanitize(string s) => s.Replace('\r', ' ').Replace('\n', ' ');
}

/// <summary>Lado do launcher: fala com o ajudante. Nunca lança; null = ajudante fora do ar.</summary>
internal static class PrivilegedHelperClient
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out uint serverPid);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref uint size);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    private const uint ProcessQueryLimitedInformation = 0x1000;

    private static Process? _started;
    private static long _downUntil;
    private static int _failuresInRow;

    /// <summary>
    /// Usa o ajudante? Sem administrador, sempre. Como administrador (esta etapa), só com
    /// UsePrivilegedHelper ligado (padrão nesta beta, para validar o caminho no aparelho).
    /// </summary>
    public static bool ShouldUse => _shouldUse.Value;

    // lido uma vez (settings.json; vale na próxima abertura) — o TDP inteligente chama a cada poucos segundos
    private static readonly Lazy<bool> _shouldUse = new(() =>
    {
        if (!OperatingSystem.IsWindows()) return false;
        if (!ElevationService.IsElevated) return true;
        try { return HandheldLauncher.Core.Services.AppSettingsStore.Load().UsePrivilegedHelper; } catch { return false; }
    });

    /// <summary>Launcher elevado: abre o ajudante (herda a elevação, sem UAC). Sem efeito se já estiver rodando.</summary>
    public static void StartIfNeeded()
    {
        if (!OperatingSystem.IsWindows() || !ElevationService.IsElevated || !ShouldUse) return;
        try
        {
            if (_started is { HasExited: false }) return;
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add(PrivilegedHelper.Argument);
            psi.ArgumentList.Add("--parent");
            psi.ArgumentList.Add(Environment.ProcessId.ToString());
            _started = Process.Start(psi);
            DebugLog.Write($"[AJUDANTE] Iniciado pelo launcher (pid={_started?.Id}).");
        }
        catch (Exception ex) { DebugLog.Write($"[AJUDANTE] Não consegui iniciar: {ex.Message}"); }
    }

    /// <summary>TDP pelo ajudante: true/false = resposta dele; null = fora do ar (o chamador faz sozinho).</summary>
    public static bool? Tdp(string mode, out int appliedSplWatts)
    {
        appliedSplWatts = 0;
        var reply = Send("tdp " + mode, 8000);
        if (reply is null) return null;
        if (!reply.StartsWith("ok", StringComparison.Ordinal)) return false;
        var parts = reply.Split(' ');
        if (parts.Length > 1) int.TryParse(parts[1], out appliedSplWatts);
        return true;
    }

    public static bool? Fan(string preset, out string message)
    {
        var reply = Send("fan " + preset, 8000);
        message = reply is null ? "ajudante fora do ar" : reply.StartsWith("ok", StringComparison.Ordinal) ? "aplicada pelo ajudante" : reply;
        return reply is null ? null : reply.StartsWith("ok", StringComparison.Ordinal);
    }

    public static bool? FanRestore()
    {
        var reply = Send("fan-auto", 8000);
        return reply is null ? null : reply.StartsWith("ok", StringComparison.Ordinal);
    }

    public static float? Temperature()
    {
        var reply = Send("temp", 3000);
        if (reply is null || !reply.StartsWith("ok ", StringComparison.Ordinal)) return null;
        return float.TryParse(reply.AsSpan(3), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    /// <summary>Um pedido por conexão. Depois de 3 falhas seguidas, descansa 30 s antes de tentar de novo.</summary>
    private static string? Send(string request, int timeoutMs)
    {
        if (Environment.TickCount64 < Interlocked.Read(ref _downUntil)) return null;
        try
        {
            using var pipe = new NamedPipeClientStream(".", PrivilegedHelper.PipeName, PipeDirection.InOut, PipeOptions.None);
            pipe.Connect(500);
            if (!IsOurHelper(pipe)) { NoteFailure("servidor do pipe não é o ajudante do launcher"); return null; }
            pipe.ReadTimeout = timeoutMs;
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, leaveOpen: true);
            writer.WriteLine(request);
            var task = reader.ReadLineAsync();
            if (!task.Wait(timeoutMs)) { NoteFailure($"sem resposta em {timeoutMs} ms para '{request}'"); return null; }
            Interlocked.Exchange(ref _failuresInRow, 0);
            return task.Result;
        }
        catch (Exception ex) { NoteFailure($"{ex.GetType().Name}: {ex.Message}"); return null; }
    }

    /// <summary>O servidor do pipe tem de ser este mesmo HandheldLauncher.exe (evita outro programa se passar pelo ajudante).</summary>
    private static bool IsOurHelper(NamedPipeClientStream pipe)
    {
        try
        {
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out var pid)) return false;
            // QueryFullProcessImageName com acesso limitado funciona mesmo com o ajudante elevado e o launcher não.
            var h = OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (h == IntPtr.Zero) return false;
            try
            {
                var sb = new StringBuilder(1024);
                var size = (uint)sb.Capacity;
                if (!QueryFullProcessImageName(h, 0, sb, ref size)) return false;
                return string.Equals(Path.GetFullPath(sb.ToString()), Path.GetFullPath(Environment.ProcessPath ?? ""), StringComparison.OrdinalIgnoreCase);
            }
            finally { CloseHandle(h); }
        }
        catch { return false; }
    }

    private static void NoteFailure(string why)
    {
        var n = Interlocked.Increment(ref _failuresInRow);
        if (n <= 3) DebugLog.Write($"[AJUDANTE] Pedido falhou ({why}) — o launcher faz sozinho.");
        if (n >= 3)
        {
            Interlocked.Exchange(ref _downUntil, Environment.TickCount64 + 30_000);
            StartIfNeeded();
        }
    }
}
#endif
