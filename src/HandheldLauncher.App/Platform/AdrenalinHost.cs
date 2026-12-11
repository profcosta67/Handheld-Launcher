using System.Diagnostics;
using System.Runtime.InteropServices;
using HandheldLauncher.App.Diagnostics;

namespace HandheldLauncher.App.Platform;

/// <summary>
/// 0.30 — O driver AMD só aceita LIGAR/DESLIGAR o AFMF quando o programa do Adrenalin
/// (RadeonSoftware.exe) está rodando — confirmado no Legion em 11/12: com ele fechado o pedido
/// voltava ADLX_FAIL sempre; com ele aberto, 8 de 8 trocas deram certo. O Anti-Lag e os outros
/// não dependem disso.
///
/// Aqui o launcher garante o Adrenalin rodando em segundo plano, sem janela: primeiro pelo próprio
/// comando da AMD (cncmd.exe restart, o mesmo da tarefa de inicialização do Adrenalin), senão
/// abrindo o RadeonSoftware.exe e escondendo a janela. Ele fica aberto (como numa instalação normal,
/// na bandeja) — fechar pode desfazer o que o driver aplicou.
/// </summary>
internal static class AdrenalinHost
{
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    private const int SW_HIDE = 0;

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
            foreach (var p in list) p.Dispose();
            return list.Length > 0;
        }
        catch { return false; }
    }

    /// <summary>Garante o Adrenalin rodando sem janela. Espera até <paramref name="waitMs"/>. True se está rodando.</summary>
    public static bool EnsureRunning(int waitMs = 10_000)
    {
        if (!OperatingSystem.IsWindows()) return false;
        if (IsRunning()) return true;
        var dir = Dirs.FirstOrDefault(d => File.Exists(Path.Combine(d, "RadeonSoftware.exe")));
        if (dir is null) { DebugLog.Write("[AMD] Adrenalin não encontrado (RadeonSoftware.exe)."); return false; }
        try
        {
            var cncmd = Path.Combine(dir, "cncmd.exe");
            if (File.Exists(cncmd))
            {
                using var p = Process.Start(new ProcessStartInfo(cncmd, "restart") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir });
                if (WaitForAdrenalin(waitMs / 2)) { DebugLog.Write("[AMD] Adrenalin iniciado em segundo plano (cncmd restart)."); return true; }
            }
            using (Process.Start(new ProcessStartInfo(Path.Combine(dir, "RadeonSoftware.exe")) { UseShellExecute = true, WorkingDirectory = dir, WindowStyle = ProcessWindowStyle.Minimized })) { }
            var ok = WaitForAdrenalin(waitMs / 2);
            if (ok) HideWindows();
            DebugLog.Write(ok ? "[AMD] Adrenalin aberto e escondido." : "[AMD] Adrenalin não abriu a tempo.");
            return ok;
        }
        catch (Exception ex) { DebugLog.Write($"[AMD] Não consegui abrir o Adrenalin: {ex.Message}"); return false; }
    }

    private static bool WaitForAdrenalin(int ms)
    {
        var until = Environment.TickCount64 + ms;
        while (Environment.TickCount64 < until)
        {
            if (IsRunning()) { Thread.Sleep(2000); return true; }   // dá um tempo para ele se ligar ao driver
            Thread.Sleep(250);
        }
        return false;
    }

    /// <summary>Esconde as janelas do Adrenalin abertas por nós (fica só na bandeja).</summary>
    private static void HideWindows()
    {
        try
        {
            for (var i = 0; i < 12; i++)
            {
                foreach (var p in Process.GetProcessesByName("RadeonSoftware"))
                    using (p)
                        if (p.MainWindowHandle != IntPtr.Zero) ShowWindow(p.MainWindowHandle, SW_HIDE);
                Thread.Sleep(250);
            }
        }
        catch (Exception ex) { DebugLog.Swallowed(ex); }
    }
}
