using System.Diagnostics;
using System.Runtime.InteropServices;
using HandheldLauncher.App.Diagnostics;

namespace HandheldLauncher.App.Platform;

/// <summary>
/// 0.30 — O driver AMD só aceita LIGAR/DESLIGAR o AFMF quando o programa do Adrenalin
/// (RadeonSoftware.exe) está rodando — confirmado no Legion em 11/12: com ele fechado o pedido
/// voltava ADLX_FAIL sempre; com ele aberto, as trocas deram certo. O Anti-Lag e os outros não
/// dependem disso.
///
/// Garante o Adrenalin rodando em segundo plano, como numa instalação normal (na bandeja):
///  1) a tarefa de inicialização da própria AMD ("StartCN"), que roda como o usuário, sem administrador;
///  2) se ela não existir, o comando da AMD (cncmd.exe restart) — só quando o Adrenalin está FECHADO;
///  3) numa tentativa seguinte (ou já na primeira, se for o Adrenalin da Microsoft Store, como no
///     Legion), abre pelo Explorer (sem administrador) e minimiza a janela que NÓS abrimos.
/// No máximo uma tentativa a cada 5 min e no máximo 2 falhas por sessão (quem fechou o Adrenalin de
/// propósito não fica vendo ele reabrir). Fica aberto depois: fechar pode desfazer o que o driver aplicou.
/// </summary>
internal static class AdrenalinHost
{
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    private const int SW_MINIMIZE = 6;

    private static readonly object Sync = new();
    private static long _lastAttempt = long.MinValue / 2;
    private static int _failures, _attempts;
    private static bool _pathLogged;

    private static readonly string[] Dirs =
    {
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AMD", "CNext", "CNext"),
        @"C:\Program Files\AMD\CNext\CNext",
    };

    public static bool IsRunning()
    {
        try
        {
            var list = Process.GetProcessesByName("RadeonSoftware");
            try
            {
                if (list.Length > 0 && !_pathLogged)
                {
                    _pathLogged = true;
                    try { DebugLog.Write($"[AMD] Adrenalin rodando: {list[0].MainModule?.FileName}"); } catch { }
                }
                return list.Length > 0;
            }
            finally { foreach (var p in list) p.Dispose(); }
        }
        catch { return false; }
    }

    /// <summary>Garante o Adrenalin rodando. Pode esperar alguns segundos: nunca chamar na thread da tela.</summary>
    public static bool EnsureRunning()
    {
        if (!OperatingSystem.IsWindows()) return false;
        if (IsRunning()) return true;
        if (!Monitor.TryEnter(Sync)) return false;   // já tem uma tentativa em andamento
        try
        {
            if (IsRunning()) return true;
            var now = Environment.TickCount64;
            if (_failures >= 2 || now - _lastAttempt < 5 * 60_000) return false;
            _lastAttempt = now;
            var dir = Dirs.FirstOrDefault(d => File.Exists(Path.Combine(d, "RadeonSoftware.exe")));
            // 11/12 (beta.93): no Legion o Adrenalin é o da Microsoft Store (pasta WindowsApps), não o
            // de C:\Program Files\AMD\CNext. Esse só abre pelo menu Iniciar (AppID).
            var appId = dir is null ? FindStoreAppId() : null;
            if (dir is null && appId is null) { DebugLog.Write("[AMD] Adrenalin não encontrado (nem em Program Files nem na Store)."); _failures++; return false; }

            bool ok;
            if (dir is not null && _attempts++ == 0)
            {
                // Tentativa 1: o jeito da própria AMD (sem janela). Espera o tempo todo, sem misturar caminhos.
                var how = RunTask("StartCN") ? "tarefa StartCN" : RunCncmd(dir) ? "cncmd" : null;
                ok = how is not null && WaitFor(15_000);
                DebugLog.Write(ok ? $"[AMD] Adrenalin iniciado em segundo plano ({how})." : "[AMD] Adrenalin não abriu pela inicialização da AMD.");
            }
            else
            {
                // Abre pelo Explorer (como o usuário, sem administrador) e minimiza a janela que abrimos.
                var target = dir is not null ? $"\"{Path.Combine(dir, "RadeonSoftware.exe")}\"" : $"shell:AppsFolder\\{appId}";
                using (Process.Start(new ProcessStartInfo("explorer.exe", target) { UseShellExecute = false })) { }
                ok = WaitFor(15_000);
                if (ok) StartWindowGuard(TimeSpan.FromSeconds(90), "aberto pelo launcher");   // vigia sem segurar quem pediu
                DebugLog.Write(ok ? $"[AMD] Adrenalin aberto ({(dir is not null ? "Program Files" : "Store: " + appId)})." : "[AMD] Adrenalin não abriu a tempo.");
                if (!ok) LogAmdProcesses();
            }
            if (!ok) _failures++;
            return ok;
        }
        catch (Exception ex) { DebugLog.Write($"[AMD] Não consegui abrir o Adrenalin: {ex.Message}"); _failures++; return false; }
        finally { Monitor.Exit(Sync); }
    }

    private static string? _appId;
    private static bool _appIdSearched;

    /// <summary>AppID do Adrenalin da Microsoft Store (pelo menu Iniciar). Null se não houver.</summary>
    private static string? FindStoreAppId()
    {
        if (_appIdSearched) return _appId;
        try
        {
            const string ps = "(Get-StartApps | Where-Object { $_.AppID -like '*!*' -and ($_.AppID -like '*AMDRadeonSoftware*' -or $_.Name -like 'AMD Software*' -or $_.Name -like 'AMD Radeon Software*') } | Select-Object -First 1).AppID";
            using var p = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -Command \"{ps}\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
            if (p is null) return null;
            var outTask = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(10_000)) { try { p.Kill(); } catch { } return null; }
            _appIdSearched = true;   // só depois de o PowerShell responder (um início lento não vira "não instalado")
            var id = outTask.Result.Trim();
            _appId = id.Length > 0 && id.Contains('!') ? id : null;
            DebugLog.Write(_appId is null ? "[AMD] Adrenalin da Store não achado no menu Iniciar." : $"[AMD] Adrenalin da Store: {_appId}");
            return _appId;
        }
        catch (Exception ex) { DebugLog.Swallowed(ex); return null; }
    }

    /// <summary>Diagnóstico: o que está rodando a partir da pasta da AMD (o nome do programa pode ser outro).</summary>
    private static void LogAmdProcesses()
    {
        try
        {
            var found = new List<string>();
            foreach (var p in Process.GetProcesses())
                using (p)
                {
                    string? path = null;
                    try { path = p.MainModule?.FileName; } catch { }
                    if (path is not null && path.Contains("AdvancedMicroDevices", StringComparison.OrdinalIgnoreCase)) found.Add(path);
                }
            DebugLog.Write(found.Count == 0 ? "[AMD] Nenhum programa da AMD (Store) rodando." : "[AMD] Programas da AMD rodando: " + string.Join(" | ", found.Distinct()));
        }
        catch (Exception ex) { DebugLog.Swallowed(ex); }
    }

    private static bool RunTask(string name)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("schtasks.exe", $"/Run /TN \"{name}\"") { UseShellExecute = false, CreateNoWindow = true });
            if (p is null) return false;
            if (!p.WaitForExit(5000)) return false;
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    private static bool RunCncmd(string dir)
    {
        var cncmd = Path.Combine(dir, "cncmd.exe");
        if (!File.Exists(cncmd) || IsRunning()) return false;   // "restart" só com o Adrenalin fechado
        using (Process.Start(new ProcessStartInfo(cncmd, "restart") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir })) { }
        return true;
    }

    private static bool WaitFor(int ms)
    {
        var until = Environment.TickCount64 + ms;
        while (Environment.TickCount64 < until)
        {
            if (IsRunning()) { Thread.Sleep(2000); return true; }   // tempo para ele se ligar ao driver
            Thread.Sleep(250);
        }
        return false;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    private const uint GW_OWNER = 4;

    private const int SW_SHOWMINNOACTIVE = 7;
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x80, WS_EX_TOPMOST = 0x8, WS_EX_LAYERED = 0x80000;
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);

    private static readonly object GuardSync = new();
    private static long _guardUntil;
    private static bool _guardRunning;

    /// <summary>
    /// 0.31 (relato de 12/12: "o Adrenalin fica abrindo junto com o launcher e não minimizado"):
    /// durante <paramref name="duration"/>, a janela principal do Adrenalin que aparecer é minimizada
    /// sem roubar o foco — a da Store se mostra sozinha (tela cheia) uns segundos depois de subir, às
    /// vezes de novo ao terminar de carregar, e também quando a inicialização do Windows o abre. Vale
    /// na abertura do launcher, quando o launcher o abre e quando um jogo abre. Sobreposições dele
    /// (Alt+R, métricas: janelas de ferramenta, em camadas ou sempre por cima) não são tocadas. Se a
    /// janela voltar 4 vezes, a pessoa está usando o Adrenalin de propósito: a vigia para.
    /// </summary>
    public static void StartWindowGuard(TimeSpan duration, string reason)
    {
        if (!OperatingSystem.IsWindows()) return;
        var until = Environment.TickCount64 + (long)duration.TotalMilliseconds;
        lock (GuardSync)
        {
            if (until > _guardUntil) _guardUntil = until;   // nunca encurta um prazo maior
            if (_guardRunning) return;                       // já vigiando: só estendeu o prazo
            _guardRunning = true;
        }
        _ = Task.Run(() => GuardLoop(reason));
    }

    private static void GuardLoop(string reason)
    {
        var minimized = 0;
        long lastAt = 0;
        try
        {
            while (true)
            {
                lock (GuardSync)
                {
                    // a saída e a marca "parado" acontecem juntas: um pedido que chegue agora inicia outra vigia
                    if (Environment.TickCount64 >= _guardUntil || minimized >= 4) { _guardRunning = false; return; }
                }
                var pids = new HashSet<uint>();
                foreach (var p in Process.GetProcessesByName("RadeonSoftware"))
                    using (p) pids.Add((uint)p.Id);
                var n = 0;
                if (pids.Count > 0)
                    EnumWindows((h, _) =>
                    {
                        if (IsWindowVisible(h) && !IsIconic(h) && GetWindow(h, GW_OWNER) == IntPtr.Zero
                            && GetWindowThreadProcessId(h, out var pid) != 0 && pids.Contains(pid)
                            && ((long)GetWindowLongPtr(h, GWL_EXSTYLE) & (WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_LAYERED)) == 0)
                        { ShowWindowAsync(h, SW_SHOWMINNOACTIVE); n++; }
                        return true;
                    }, IntPtr.Zero);
                if (n > 0)
                {
                    var now = Environment.TickCount64;
                    // a mesma aparição dá várias janelas/voltas seguidas: conta uma por segundo e meio
                    if (now - lastAt > 1500)
                    {
                        minimized++;
                        DebugLog.Write($"[AMD] Janela do Adrenalin minimizada ({reason}, vez {minimized}).");
                        if (minimized >= 4) DebugLog.Write("[AMD] O Adrenalin voltou a aparecer 4 vezes — parece aberto de propósito; parei de minimizar.");
                    }
                    lastAt = now;
                }
                Thread.Sleep(400);
            }
        }
        catch (Exception ex)
        {
            DebugLog.Swallowed(ex);
            lock (GuardSync) _guardRunning = false;
        }
    }
}
