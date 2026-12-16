using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using HandheldLauncher.App.Diagnostics;

namespace HandheldLauncher.App.Views;

/// <summary>
/// v0.16.3: o Quick Settings aparecia NO MEIO da tela, sobre um fundo cinza
/// (prints do usuário, 05/11, Eden). O log mostrou que o launcher colocava a
/// janela na direita (1460,175) e, entre uma abertura e outra, ela estava em
/// 740,175 — o centro exato de uma tela 1920x1200. Nenhum código do launcher
/// centraliza o overlay, então algo de fora move a janela.
///
/// Aqui: (1) a cada segundo com o overlay visível, se ele não está onde o
/// launcher colocou, volta pra direita e registra no log; (2) na primeira vez
/// em cada abertura, registra quais janelas cobrem a tela inteira nesse
/// momento — pra descobrir de quem é o fundo cinza.
/// </summary>
public partial class OverlayWindow
{
    private PixelPoint? _expectedPosition;
    private bool _moveLoggedThisShow;
    private static int _fullscreenDumps;

    private void RememberExpectedPosition(PixelPoint position) => _expectedPosition = position;

    /// <summary>Chamado pelo vigia de topmost (1x por segundo) enquanto o overlay está visível.</summary>
    private void GuardPosition()
    {
        try
        {
            if (!IsVisible || _expectedPosition is not { } expected) return;
            var current = Position;
            if (Math.Abs(current.X - expected.X) <= 4 && Math.Abs(current.Y - expected.Y) <= 4) return;

            if (!_moveLoggedThisShow)
            {
                _moveLoggedThisShow = true;
                DebugLog.Write($"[OVERLAY] Janela movida por fora para {current.X},{current.Y} (esperado {expected.X},{expected.Y}) — voltando pra direita.");
                LogFullscreenWindows();
            }
            PositionOnRightEdge();
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[OVERLAY] GuardPosition EXCEPTION: {ex.Message}");
        }
    }

    /// <summary>Novo ciclo de abertura: volta a registrar uma mudança de posição.</summary>
    private void ResetPositionGuardForShow()
    {
        _moveLoggedThisShow = false;
        _blockLoggedThisShow = false;
    }

    // 0.27 beta.70: o vigia acima corrigia DEPOIS (até 250 ms), e o painel aparecia um instante
    // no meio da tela. No log de 17/11 a janela ia para 740,175 a cada abertura com o Xbox em
    // tela cheia (XboxPcApp) por baixo. Agora o movimento é barrado ANTES de acontecer
    // (WM_WINDOWPOSCHANGING): enquanto o painel está visível, só vale a posição que o launcher
    // escolheu. O vigia continua como rede de segurança.
    private const uint WM_WINDOWPOSCHANGING = 0x0046;
    private const uint WM_SHOWWINDOW = 0x0018;
    private const int SW_PARENTOPENING = 3;

    /// <summary>
    /// 0.32: rede de segurança do caso acima — se a janela nativa do QS está visível mas o QS está
    /// fechado, esconde de novo. Chamado depois de o launcher voltar do jogo.
    /// </summary>
    public void HideGhostIfAny(string when)
    {
        try
        {
            if (!OperatingSystem.IsWindows() || IsVisible) return;
            var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle == IntPtr.Zero || !IsWindowVisible(handle)) return;
            ShowWindow(handle, 0 /* SW_HIDE */);
            DebugLog.Write($"[OVERLAY] QS fechado estava visível na tela ({when}) — escondido de novo.");
        }
        catch (Exception ex) { DebugLog.Swallowed(ex); }
    }
    private bool _moveBlockerInstalled;
    private DateTime _ghostShowLoggedAt = DateTime.MinValue;
    private bool _blockLoggedThisShow;

    private void InstallMoveBlocker()
    {
        if (_moveBlockerInstalled || !OperatingSystem.IsWindows()) return;
        try
        {
            Avalonia.Controls.Win32Properties.AddWndProcHookCallback(this, OnMoveBlockerWndProc);
            _moveBlockerInstalled = true;
        }
        catch (Exception ex)
        {
            DebugLog.Swallowed(ex);
        }
    }

    private IntPtr OnMoveBlockerWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // 0.32 (print de 15/12): o QS fechado reaparecia no meio da tela, parado e sem clique, quando
        // o launcher voltava do jogo. O Windows reexibe as janelas "donas" escondidas quando a dona
        // (o launcher, minimizado durante o jogo) é restaurada — WM_SHOWWINDOW com SW_PARENTOPENING.
        // Para o Avalonia o QS continua fechado (não desenha nem recebe clique): o que se vê é um fantasma.
        if (msg == WM_SHOWWINDOW && wParam != IntPtr.Zero && lParam == (IntPtr)SW_PARENTOPENING && !IsVisible)
        {
            DebugLog.Write("[OVERLAY] Windows tentou reexibir o QS fechado junto com o launcher — barrado.");
            handled = true;
            return IntPtr.Zero;
        }
        if (msg != WM_WINDOWPOSCHANGING || lParam == IntPtr.Zero) return IntPtr.Zero;
        try
        {
            var pos = Marshal.PtrToStructure<WINDOWPOS>(lParam);
            // 0.32 (16/12, beta.111): o fantasma voltou por outro caminho (sem SW_PARENTOPENING) e só foi
            // escondido 0,3 s depois — o suficiente para aparecer por cima da tela do Xbox. Qualquer
            // pedido de "mostrar" com o QS fechado perde o SWP_SHOWWINDOW aqui. O Show() do próprio QS
            // já marca IsVisible=true antes de chegar ao Windows, então não é afetado.
            if (!IsVisible && (pos.flags & SWP_SHOWWINDOW) != 0)
            {
                pos.flags &= ~SWP_SHOWWINDOW;
                Marshal.StructureToPtr(pos, lParam, false);
                if ((DateTime.UtcNow - _ghostShowLoggedAt).TotalSeconds > 10)
                {
                    _ghostShowLoggedAt = DateTime.UtcNow;
                    DebugLog.Write("[OVERLAY] Pedido para mostrar o QS fechado barrado (SWP_SHOWWINDOW).");
                }
                return IntPtr.Zero;
            }
            if (!IsVisible || _expectedPosition is not { } expected) return IntPtr.Zero;
            if ((pos.flags & SWP_NOMOVE) != 0) return IntPtr.Zero;
            if (Math.Abs(pos.x - expected.X) <= 4 && Math.Abs(pos.y - expected.Y) <= 4) return IntPtr.Zero;

            if (!_blockLoggedThisShow)
            {
                _blockLoggedThisShow = true;
                DebugLog.Write($"[OVERLAY] Movimento de fora barrado: pediram {pos.x},{pos.y}; fica em {expected.X},{expected.Y}.");
            }
            pos.x = expected.X;
            pos.y = expected.Y;
            Marshal.StructureToPtr(pos, lParam, false);
        }
        catch (Exception ex)
        {
            DebugLog.Swallowed(ex);
        }
        return IntPtr.Zero; // segue o processamento normal, já com a posição certa
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPOS
    {
        public IntPtr hwnd;
        public IntPtr hwndInsertAfter;
        public int x;
        public int y;
        public int cx;
        public int cy;
        public uint flags;
    }

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    /// <summary>
    /// Lista (em ordem Z, de cima pra baixo) as janelas visíveis que cobrem
    /// quase a tela toda. No máximo 5 vezes por sessão pra não encher o log.
    /// </summary>
    private void LogFullscreenWindows()
    {
        if (!OperatingSystem.IsWindows()) return; // usa user32.dll
        if (_fullscreenDumps >= 5) return;
        _fullscreenDumps++;
        try
        {
            var screen = Screens.Primary ?? (Screens.All.Count > 0 ? Screens.All[0] : null);
            if (screen is null) return;
            var bounds = screen.Bounds;
            var lines = new List<string>();
            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
                if (!GetWindowRect(hwnd, out var r)) return true;
                var w = r.Right - r.Left;
                var h = r.Bottom - r.Top;
                if (w < bounds.Width * 0.9 || h < bounds.Height * 0.9) return true;

                var title = new StringBuilder(128);
                GetWindowText(hwnd, title, title.Capacity);
                var cls = new StringBuilder(128);
                GetClassName(hwnd, cls, cls.Capacity);
                GetWindowThreadProcessId(hwnd, out var pid);
                string process;
                try { using var p = Process.GetProcessById((int)pid); process = p.ProcessName; }
                catch { process = $"pid {pid}"; }
                lines.Add($"'{title}' ({process}, classe {cls}) {r.Left},{r.Top} {w}x{h}");
                return lines.Count < 15;
            }, IntPtr.Zero);

            DebugLog.Write(lines.Count == 0
                ? "[OVERLAY] Nenhuma janela de tela cheia visível agora."
                : "[OVERLAY] Janelas de tela cheia (de cima pra baixo): " + string.Join(" | ", lines));
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[OVERLAY] LogFullscreenWindows EXCEPTION: {ex.Message}");
        }
    }
}
