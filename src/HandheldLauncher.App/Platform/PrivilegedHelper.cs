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

        // A primeira instância exige ser a primeira com esse nome: se outro programa já criou o pipe,
        // o ajudante não entra nele (ficaria com a ACL de quem o criou).
        NamedPipeServerStream? next;
        try { next = CreateServer(first: true); Interlocked.Increment(ref _liveInstances); }
        catch (Exception ex) { DebugLog.Write($"[AJUDANTE] O pipe já existe ou não pôde ser criado ({ex.GetType().Name}: {ex.Message}); saindo."); return 1; }

        while (!stop.IsCancellationRequested)
        {
            var server = next;
            next = null;
            try
            {
                // sem nenhuma instância viva o nome some: a próxima volta a exigir ser a primeira
                if (server is null)
                {
                    server = CreateServer(first: Volatile.Read(ref _liveInstances) == 0);
                    Interlocked.Increment(ref _liveInstances);
                }
            }
            catch (Exception ex)
            {
                // todas as instâncias ocupadas (ou falha passageira): espera e tenta de novo, nunca sai por isso
                DebugLog.Write($"[AJUDANTE] Sem instância livre do pipe ({ex.GetType().Name}); tentando de novo.");
                try { Task.Delay(500, stop.Token).GetAwaiter().GetResult(); } catch (OperationCanceledException) { break; }
                continue;
            }
            try
            {
                server.WaitForConnectionAsync(stop.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) { server.Dispose(); Interlocked.Decrement(ref _liveInstances); break; }
            catch (Exception ex) { server.Dispose(); Interlocked.Decrement(ref _liveInstances); DebugLog.Write($"[AJUDANTE] Conexão recusada: {ex.GetType().Name}: {ex.Message}"); continue; }
            _ = Task.Run(async () =>
            {
                try { await ServeAsync(server); }
                finally { Interlocked.Decrement(ref _liveInstances); }
            });
        }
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

    private static int _liveInstances;

    private static NamedPipeServerStream CreateServer(bool first)
    {
        // Dono: o padrão do token elevado (Administradores). O usuário só lê/escreve — não muda a ACL.
        var security = new PipeSecurity();
        using var me = WindowsIdentity.GetCurrent();
        var user = me.User!;
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        return NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.InOut, 4, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None), 1024, 1024, security);
    }

    private static async Task ServeAsync(NamedPipeServerStream server)
    {
        using (server)
        {
            try
            {
                // pedido curto, com prazo: quem conecta e fica calado não segura uma instância do pipe
                using var cts = new CancellationTokenSource(2000);
                var line = await ReadBoundedLineAsync(server, 256, cts.Token).ConfigureAwait(false);
                if (line is null) return;
                var reply = Encoding.UTF8.GetBytes(Handle(line) + "\n");
                await server.WriteAsync(reply, CancellationToken.None).ConfigureAwait(false);
                await server.FlushAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { DebugLog.Write($"[AJUDANTE] Conexão falhou: {ex.GetType().Name}: {ex.Message}"); }
        }
    }

    /// <summary>Lê até '\n' sem passar de <paramref name="max"/> bytes. Null se a linha for longa demais ou a conexão fechar.</summary>
    internal static async Task<string?> ReadBoundedLineAsync(Stream stream, int max, CancellationToken token)
    {
        var buffer = new byte[max];
        var count = 0;
        while (count < max)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(count, max - count), token).ConfigureAwait(false);
            if (n == 0) return null;
            var end = Array.IndexOf(buffer, (byte)'\n', count, n);
            count += n;
            if (end >= 0) return Encoding.UTF8.GetString(buffer, 0, end).TrimEnd('\r');
        }
        return null;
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

    /// <summary>
    /// Um pedido por conexão. Null = ajudante fora do ar (não conectou ou não é o nosso): o chamador
    /// faz sozinho. Depois de enviado, sem resposta no prazo vira "err prazo" — sem cair no caminho
    /// local, para o pedido atrasado do ajudante não atropelar um mais novo.
    /// Depois de 3 falhas de conexão seguidas, descansa 30 s antes de tentar de novo.
    /// </summary>
    private static string? Send(string request, int timeoutMs) =>
        // 0.31 beta.103 → beta.104: chamado também na thread da interface. Esperar uma tarefa assíncrona
        // ali travava o launcher (a continuação precisava da própria thread que esperava): ARC Raiders
        // ficava em "Abrindo…" e o Quick Settings não abria. Tudo roda fora da thread da interface.
        Task.Run(() => SendCore(request, timeoutMs)).GetAwaiter().GetResult();

    private static string? SendCore(string request, int timeoutMs)
    {
        if (Environment.TickCount64 < Interlocked.Read(ref _downUntil)) return null;
        NamedPipeClientStream? pipe = null;
        try
        {
            pipe = new NamedPipeClientStream(".", PrivilegedHelper.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            try { pipe.Connect(500); }
            catch (Exception ex) { NoteFailure($"sem conexão: {ex.GetType().Name}"); return null; }
            if (!IsOurHelper(pipe)) { NoteFailure("servidor do pipe não é o ajudante do launcher"); return null; }
            Interlocked.Exchange(ref _failuresInRow, 0);

            using var cts = new CancellationTokenSource(timeoutMs);
            try
            {
                var bytes = Encoding.UTF8.GetBytes(request + "\n");
                pipe.WriteAsync(bytes, cts.Token).AsTask().ConfigureAwait(false).GetAwaiter().GetResult();
                pipe.Flush();
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException)
            {
                NoteFailure($"pedido não entregue: {ex.GetType().Name}");   // nem chegou: o chamador faz sozinho
                return null;
            }
            try
            {
                var reply = PrivilegedHelper.ReadBoundedLineAsync(pipe, 512, cts.Token).ConfigureAwait(false).GetAwaiter().GetResult();
                Interlocked.Exchange(ref _hangsInRow, 0);
                return reply ?? "err sem resposta";
            }
            catch (OperationCanceledException)
            {
                DebugLog.Write($"[AJUDANTE] Sem resposta em {timeoutMs} ms para '{request}'.");
                NoteHang();
                return "err prazo";
            }
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[AJUDANTE] Pedido '{request}' falhou: {ex.GetType().Name}: {ex.Message}");
            return "err falha";
        }
        finally { pipe?.Dispose(); }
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

    private static int _hangsInRow;

    /// <summary>Ajudante travado (3 pedidos seguidos sem resposta): encerra o que o launcher abriu, descansa 30 s e reabre.</summary>
    private static void NoteHang()
    {
        if (Interlocked.Increment(ref _hangsInRow) < 3) return;
        Interlocked.Exchange(ref _hangsInRow, 0);
        DebugLog.Write("[AJUDANTE] 3 pedidos seguidos sem resposta — reiniciando o ajudante; enquanto isso o launcher faz sozinho.");
        Interlocked.Exchange(ref _downUntil, Environment.TickCount64 + 30_000);
        try { if (_started is { HasExited: false } p) { p.Kill(); p.WaitForExit(3000); } } catch (Exception ex) { DebugLog.Swallowed(ex); }
        StartIfNeeded();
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
