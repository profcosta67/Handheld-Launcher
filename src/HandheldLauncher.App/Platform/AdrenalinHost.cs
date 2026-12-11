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
                if (ok) MinimizeOurWindow();
                DebugLog.Write(ok ? $"[AMD] Adrenalin aberto e minimizado ({(dir is not null ? "Program Files" : "Store: " + appId)})." : "[AMD] Adrenalin não abriu a tempo.");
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

    /// <summary>Minimiza só a janela que abrimos agora (até ~3 s). Minimizar volta normal pela bandeja.</summary>
    private static void MinimizeOurWindow()
    {
        try
        {
            for (var i = 0; i < 12; i++)
            {
                foreach (var p in Process.GetProcessesByName("RadeonSoftware"))
                    using (p)
                        if (p.MainWindowHandle != IntPtr.Zero) { ShowWindow(p.MainWindowHandle, SW_MINIMIZE); return; }
                Thread.Sleep(250);
            }
            DebugLog.Write("[AMD] Janela do Adrenalin não encontrada para minimizar.");
        }
        catch (Exception ex) { DebugLog.Swallowed(ex); }
    }
}
