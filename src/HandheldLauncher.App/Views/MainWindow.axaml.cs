using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using HandheldLauncher.App.Diagnostics;
using HandheldLauncher.App.Input;
using HandheldLauncher.App.Platform;
using HandheldLauncher.App.ViewModels;
using HandheldLauncher.App.Views.Layouts;
using HandheldLauncher.Core.Models;
using HandheldLauncher.Core.Services;
using HandheldLauncher.Services.HidHide;
using HandheldLauncher.Services.Syncthing;

namespace HandheldLauncher.App.Views;

public partial class MainWindow : Window
{
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder lpString, int nMaxCount);

    private const int SW_RESTORE = 9;

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private static readonly IntPtr HWND_NOTOPMOST = new(-2);

    private bool _externalSettingsOpen;

    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_SHOWWINDOW = 0x0040;

    private const int RestoreHotkeyId = 0xB00;
    private const uint ModControl = 0x0002;
    private const uint ModAlt = 0x0001;
    private const uint ModNoRepeat = 0x4000;
    private const uint VkH = 0x48;

    private const int OverlayHotkeyId = 0xB01;
    private const uint VkO = 0x4F;
    private const uint WmHotkey = 0x0312;

    private const uint TrayCallbackMessage = 0x8000 + 0x51;
    private const uint NIM_ADD = 0, NIM_DELETE = 2, NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4;
    private const uint TPM_RETURNCMD = 0x0100, TPM_RIGHTBUTTON = 0x0002, TPM_NONOTIFY = 0x0080;
    private const uint MF_STRING = 0, MF_SEPARATOR = 0x00000800;
    private const int TrayMenuOpen = 1, TrayMenuExit = 2;
    private const int WmLButtonUp = 0x0202, WmLButtonDoubleClick = 0x0203, WmRButtonUp = 0x0205;
    private const uint WmSysCommand = 0x0112;
    private const int ScMonitorPower = 0xF170;

    // Declarações únicas dos serviços
    private readonly IHidHideService _hidHideService;
    private readonly SyncthingService _syncthingService;

    private static readonly IntPtr HwndBroadcast = new(0xffff);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X; public int Y; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint dwMessage, ref NotifyIconData data);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string file, int index, out IntPtr largeIcon, out IntPtr smallIcon, uint iconCount);
    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(IntPtr menu, uint flags, uint itemId, string? itemText);
    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr parameters);
    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr menu);

    private IntPtr _trayIconHandle;
    private IntPtr _unusedTrayIconHandle;
    private bool _trayIconAdded;

    private readonly GamepadPoller _gamepad = new();
    private readonly IgdbService _igdbService = new IgdbService("", "");

    private readonly DispatcherTimer _gamepadTimer;
    private DispatcherTimer? _topmostEnforcerTimer;
    private DispatcherTimer? _foregroundFighterTimer;
    private DispatcherTimer? _gameWatcherTimer;
    private GameLaunchPopupWindow? _launchPopup;
    private DispatcherTimer? _launchPopupTimer;
    private DispatcherTimer? _batteryTimer;
    private bool _hotkeyRegistered;

    private ItemsControl GamesItemsControl = null!;
    private ScrollViewer GameRowScrollViewer = null!;
    private Image HeroImage = null!;
    private Image HeroBackImage = null!;
    private ILibraryLayout _libraryLayout = null!;
    private bool _linuxQsSemFoco;
    private OverlayWindow? _overlayWindow;
    private bool _idleMarked;
    private DateTime _lastOverlayToggle = DateTime.MinValue;

    private OverlayHotkeyWatcher? _overlayHotkeyWatcher;
    private OverlayHotkeyWatcher? _inGameXInputObserver;
    private bool? _gamepadComboModeIsGame;

    public MainWindow(MainViewModel viewModel, IHidHideService hidHideService, SyncthingService syncthingService)
    {
        _hidHideService = hidHideService;
        _syncthingService = syncthingService;
        InitializeComponent();
        if (OperatingSystem.IsLinux())
        {
            // Linux sem blur: Background "Transparent" deixava ver as janelas por trás.
            TransparencyLevelHint = new[] { Avalonia.Controls.WindowTransparencyLevel.None };
            ClearValue(BackgroundProperty);
            Classes.Add("linuxSolid");
        }

        ApplyLayoutTheme();

        GamesItemsControl.ContainerPrepared += (_, e) => e.Container.Margin = ContainerMargin();

        HeroImage.PropertyChanged += OnHeroImageChanged;

        AddHandler(KeyDownEvent, OnWindowKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        _gamepadTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _gamepadTimer.Tick += OnGamepadTick;
        _gamepadTimer.Start();

        this.PropertyChanged += (s, e) =>
        {
            if (e.Property == IsVisibleProperty)
            {
                if (IsVisible)
                {
                    if (!_gamepadTimer.IsEnabled)
                    {
                        _gamepadTimer.Start();
                        DebugLog.Write("[PERF] Launcher visível. Timer do gamepad LIGADO.");
                    }
                }
                else
                {
                    // v0.25.3: com o QS aberto, o timer tem de continuar ligado
                    // mesmo que o launcher esteja minimizado (jogo em foco) —
                    // senão o controle não navega o painel.
                    if (_gamepadTimer.IsEnabled && _overlayWindow is not { IsVisible: true })
                    {
                        _gamepadTimer.Stop();
                        DebugLog.Write("[PERF] Launcher minimizado/escondido. Timer do gamepad PAUSADO.");
                    }
                }
            }
        };

        OverlayWindow.OnOverlayVisibilityChanged += (isOverlayVisible) =>
        {
            // Linux: o evdev é global — com o QS aberto o jogo também recebia os botões.
            // Mesmo interruptor do HidHide do Windows ("isolar controle no QS").
            if (OperatingSystem.IsLinux())
            {
                var isolar = AppSettingsStore.Load().IsolateControllerOnOverlay;
                _gamepad.SetExclusive(isOverlayVisible && isolar);
                DebugLog.Write($"[EVDEV] Isolamento do controle pedido={isOverlayVisible && isolar} (QS visível={isOverlayVisible}, opção 'isolar controle'={isolar}).");
            }

            DebugLog.Write($"[PERF] QS visível={isOverlayVisible}; timer={_gamepadTimer.IsEnabled}; launcher visível={IsVisible}.");
            ResetOverlayInputState(); // v0.25.9: ponte HID e diagnóstico recomeçam a cada abertura
            if (isOverlayVisible)
            {
                if (!_gamepadTimer.IsEnabled)
                {
                    _gamepadTimer.Start();
                    DebugLog.Write("[PERF] Quick Settings abriu. Timer do gamepad LIGADO.");
                }
            }
            else
            {
                // IsVisible também é true com a janela minimizada (Linux): ao fechar o QS com um
                // jogo em andamento, o foco volta ao jogo, não ao launcher.
                var linuxJogoEmFoco = OperatingSystem.IsLinux()
                    && (WindowState == WindowState.Minimized || DataContext is MainViewModel { RunningGame: not null });
                if (IsVisible && !linuxJogoEmFoco)
                {
                    Activate();
                    DebugLog.Write("[PERF] Quick Settings fechou. Launcher re-focado para navegação.");
                }
                else if (!OperatingSystem.IsWindows())
                {
                    // Linux: o timer precisa continuar vivo para o L3+R3 abrir o QS durante o jogo.
                    DebugLog.Write("[PERF] Quick Settings fechou. Foco fica com o jogo (timer do gamepad mantido).");
                }
                else if (_gamepadTimer.IsEnabled)
                {
                    _gamepadTimer.Stop();
                    DebugLog.Write("[PERF] Quick Settings fechou. Timer do gamepad PAUSADO (jogo em foco).");
                }
            }
        };

        ThreadNames.RegisterCurrent("tela (thread principal)");
        Closing += (_, _) => { DebugLog.Write("[STARTUP] Fechamento detectado."); _isShuttingDownForOverlay = true; StartShutdownWatchdog(); };

        Closed += (_, _) =>
        {
            ShutdownStep("janela fechada");
            _gamepadTimer.Stop();
            RemoveTrayIcon();
            try { InputBlockService.UnblockGamepadForGame(); }
            catch (Exception ex) { DebugLog.Write($"[InputBlock] Falha ao desbloquear gamepad no fechamento: {ex.Message}"); }
            
            ShutdownStep("fechando o Quick Settings");
            if (_overlayWindow != null)
            {
                _overlayWindow.IsAppClosing = true;
                _overlayWindow.Close();
            }
            
            UnregisterRestoreHotkeyIfNeeded();
            ShutdownStep("janela principal liberada");
            ScheduleShutdownSafetyNet();
        };

        DataContextChanged += OnDataContextChanged;

        Opened += (_, _) =>
        {
            HandheldLauncher.App.Diagnostics.StartupTimeline.MarkOnce("janela aberta na tela");
            Avalonia.Threading.Dispatcher.UIThread.Post(
                () =>
                {
                    // 0.32: só na abertura — o Opened volta a disparar a cada volta do jogo e o log
                    // mostrava "+766332 ms" como se fosse tempo de abertura.
                    if (!_idleMarked) { _idleMarked = true; HandheldLauncher.App.Diagnostics.StartupTimeline.Mark("interface ociosa (pronta para uso)"); }
                    HandheldLauncher.App.Platform.UpdateSplash.Dismiss();
                },
                Avalonia.Threading.DispatcherPriority.Background); // ApplicationIdle esperava 40+ min com o launcher escondido
            try { InputBlockService.RecoverOrphanedSuspension(); }
            catch (Exception ex) { DebugLog.Write($"[InputBlock] Falha ao recuperar suspensão órfã na abertura: {ex.Message}"); }

            StartTopmostEnforcer();
            RegisterRestoreHotkey();
            CreateTrayIcon();

            ForceForeground(allowRestore: true, forceIfGameRunning: true);

            StartForegroundFighter();

            PointerPressed += (_, _) => StopForegroundFighter();
            KeyDown += (_, _) => StopForegroundFighter();
        };

        Activated += (_, _) =>
        {
            if (OperatingSystem.IsWindows())
            {
                PowerThrottling.DisableForThisProcess();
                if (_externalSettingsOpen)
                {
                    _externalSettingsOpen = false;
                    Topmost = true;
                    DebugLog.Write("[CONNECTIVITY] Launcher retomou o foco; prioridade de janela restaurada.");
                }
            }
        };
    }

    public void ToggleOverlay()
    {
        try
        {
            var delta = (DateTime.Now - _lastOverlayToggle).TotalMilliseconds;
            if (delta < 1500) { DebugLog.Write($"[OVERLAY] Debounce {delta:F0}ms, ignorado."); return; }
            _lastOverlayToggle = DateTime.Now;

            DebugLog.Write($"[OVERLAY] Toggle. Janela={(_overlayWindow == null ? "null" : $"visible={_overlayWindow.IsVisible}")}");

            if (_overlayWindow != null && _overlayWindow.IsVisible)
            {
                DebugLog.Write("[OVERLAY] → HideWithUnblock()");
                _overlayWindow.HideWithUnblock();
            }
            else if (DataContext is MainViewModel vm)
            {
                DebugLog.Write("[OVERLAY] → RequestOpenOverlay()");
                vm.RequestOpenOverlay();
            }
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[OVERLAY] ToggleOverlay EXCEPTION: {ex}");
        }
    }

    public void InitializeGamepadComboDetection()
    {
        SetGamepadComboDetectionForGame(gameRunning: false);
        Closed += (_, _) =>
        {
            ShutdownStep("leitores do controle e ajudante");
            _overlayHotkeyWatcher?.Dispose();
            _overlayHotkeyWatcher = null;
            _inGameXInputObserver?.Dispose();
            _inGameXInputObserver = null;
            GameInputHelper.StopHelperProcess();
            ShutdownStep("leitores do controle e ajudante: ok");
        };
    }

    // v0.25.9: vigia do ajudante do L3+R3. Com o jogo na frente, o QS só
    // abre pelo ajudante (processo separado). Se ele morria no meio do jogo,
    // ninguém o reabria e o L3+R3 parava de funcionar até voltar pra
    // biblioteca. Agora, se ele morreu SOZINHO, é reaberto — no máximo uma
    // vez a cada 15 s, pra nunca virar um laço se ele morrer na partida.
    private DispatcherTimer? _helperWatchdog;
    private DateTime _lastHelperRevive = DateTime.MinValue;
    private int _helperRevivesThisGame;
    private const int MaxHelperRevivesPerGame = 3;

    private void EnsureHelperWatchdog()
    {
        if (_helperWatchdog is not null || !OperatingSystem.IsWindows()) return;
        _helperWatchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _helperWatchdog.Tick += (_, _) =>
        {
            using var __meter = HandheldLauncher.Core.Services.Power.ActivityMeter.Measure("vigia do ajudante");
            try
            {
                if (_gamepadComboModeIsGame != true || !GameInputHelper.HelperDiedUnexpectedly) return;
                if (DateTime.UtcNow - _lastHelperRevive < TimeSpan.FromSeconds(15)) return;
                var code = GameInputHelper.CurrentHelperExitCode is { } c ? $"0x{c:X8}" : "?";
                if (_helperRevivesThisGame >= MaxHelperRevivesPerGame)
                {
                    if (_helperRevivesThisGame == MaxHelperRevivesPerGame)
                    {
                        _helperRevivesThisGame++;
                        DebugLog.Write($"[OVERLAY] Ajudante do L3+R3 morreu de novo (código={code}) — {MaxHelperRevivesPerGame} tentativas neste jogo, desistindo até o próximo jogo.");
                    }
                    return;
                }
                _lastHelperRevive = DateTime.UtcNow;
                _helperRevivesThisGame++;
                DebugLog.Write($"[OVERLAY] Ajudante do L3+R3 morreu com o jogo aberto (código={code}) — reabrindo ({_helperRevivesThisGame}/{MaxHelperRevivesPerGame}).");
                GameInputHelper.StartHelperProcess();
            }
            catch (Exception ex)
            {
                DebugLog.Write($"[OVERLAY] Vigia do ajudante: {ex.GetType().Name}: {ex.Message}");
            }
        };
        _helperWatchdog.Start();
        Closed += (_, _) => { _helperWatchdog?.Stop(); _helperWatchdog = null; };
    }

    /// <summary>beta.72: o Legion Space abriu na abertura (para acordar o controle) — o launcher volta à frente.</summary>
    public void BringBackAfterLegionSpace()
    {
        try
        {
            if (DataContext is MainViewModel { RunningGame: not null }) return; // jogo aberto: não rouba a frente
            if (!AppSettingsStore.Load().KioskMode) return;                     // "Uso em PC": não se impõe
            DebugLog.Write("[CONTROLE-ACORDAR] Launcher de volta à frente depois do Legion Space.");
            RestoreFromTray();
        }
        catch (Exception ex)
        {
            DebugLog.Swallowed(ex);
        }
    }

    /// <summary>
    /// View + Menu (1 s): traz o launcher de volta. Não age com o launcher já na frente, com o
    /// Quick Settings aberto ou com o jogo em andamento NA FRENTE (no jogo, esses botões são do
    /// jogo). Vale quando o jogo fechou e o launcher ficou para trás — mesmo que o launcher ainda
    /// ache que o jogo está rodando, porque aí a janela da frente não é do jogo.
    /// </summary>
    // ---- 24/11 (log do usuário: depois de um jogo travar, o launcher foi fechado e o processo ficou
    // vivo sem janela, preso no encerramento — segurava a "instância única", então abrir de novo só
    // avisava o processo preso e nada aparecia). Agora: cada etapa do encerramento vai para o log, e
    // se ele travar por 12 s o processo sai à força (controle desmascarado antes), liberando a
    // próxima abertura.
    private static volatile string _shutdownStep = "início";
    private static int _shutdownWatchdogStarted;

    internal static void ShutdownStep(string step)
    {
        _shutdownStep = step;
        DebugLog.Write($"[ENCERRAMENTO] {step}");
    }

    /// <summary>
    /// Etapa do encerramento que pode ficar presa no Windows (eventos do sistema, threads de
    /// leitura): roda à parte e espera no máximo <paramref name="ms"/> ms.
    /// Se não responder, segue o encerramento sem ela — o processo vai acabar de qualquer jeito.
    /// </summary>
    internal static void ShutdownStepBounded(string step, Action action, int ms = 1500)
    {
        ShutdownStep(step);
        var task = System.Threading.Tasks.Task.Run(() =>
        {
            try { action(); }
            catch (Exception ex) { DebugLog.Swallowed(ex); }
        });
        if (!task.Wait(ms))
            DebugLog.Write($"[ENCERRAMENTO] '{step}' não respondeu em {ms} ms — seguindo sem esperar.");
    }

    /// <summary>
    /// 0.32 (17/12, log do usuário): depois de "leitores do controle e ajudante: ok" o encerramento parou — a
    /// saída do aplicativo (Exit) nunca chegou e o processo ficou 12 s vivo até o vigia matar. Se, 2 s depois
    /// de a janela principal fechar, o aplicativo ainda estiver de pé (outra janela aberta que segura o
    /// desligamento, por exemplo), anota quais janelas sobraram e pede o desligamento normal. Se a thread da
    /// tela estiver travada o timer não dispara — e o vigia de 12 s continua valendo.
    /// </summary>
    private static void ScheduleShutdownSafetyNet()
    {
        try
        {
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime lifetime) return;
            var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                try
                {
                    var left = lifetime.Windows.Select(w => $"{w.GetType().Name}(visível={w.IsVisible})").ToList();
                    DebugLog.Write($"[ENCERRAMENTO] 2 s depois de fechar a janela principal o aplicativo ainda está de pé. Janelas abertas: {(left.Count == 0 ? "nenhuma" : string.Join(", ", left))}. Pedindo o desligamento.");
                    lifetime.Shutdown();
                }
                catch (Exception ex) { DebugLog.Swallowed(ex); }
            };
            timer.Start();
        }
        catch (Exception ex) { DebugLog.Swallowed(ex); }
    }

    private void StartShutdownWatchdog()
    {
        if (Interlocked.Exchange(ref _shutdownWatchdogStarted, 1) == 1) return;
        var hidHide = _hidHideService;
        var t = new Thread(() =>
        {
            Thread.Sleep(TimeSpan.FromSeconds(12));
            try
            {
                DebugLog.Write($"[ENCERRAMENTO] Travou por 12 s (última etapa: {_shutdownStep}) — saindo à força para não prender a próxima abertura.");
                // diagnóstico: a thread da tela ainda responde? (se sim, a parada é de lógica; se não, é bloqueio)
                try
                {
                    var alive = Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }).GetTask().Wait(TimeSpan.FromSeconds(1));
                    DebugLog.Write($"[ENCERRAMENTO] Thread da tela respondeu ao teste: {(alive ? "sim" : "não (bloqueada)")}.");
                }
                catch (Exception ex) { DebugLog.Swallowed(ex); }
                // o próprio travamento pode estar no driver: no máximo 2 s para desmascarar o controle
                var unmask = System.Threading.Tasks.Task.Run(() => { try { hidHide.DeactivateForShutdown(); } catch (Exception ex) { DebugLog.Swallowed(ex); } });
                unmask.Wait(TimeSpan.FromSeconds(2));
                DebugLog.Flush();
            }
            catch { /* segue para a saída */ }
            try { Process.GetCurrentProcess().Kill(); } catch { Environment.Exit(1); }
        })
        { IsBackground = true, Name = "ShutdownWatchdog" };
        t.Start();
    }

    private void BringLauncherBackFromCombo()
    {
        try
        {
            if (IsVisible && WindowState != WindowState.Minimized && IsOurWindowInForeground())
            {
                DebugLog.Write("[VOLTAR] Launcher já está na frente — nada a fazer.");
                return;
            }
            if (_overlayWindow is { IsVisible: true })
            {
                DebugLog.Write("[VOLTAR] Quick Settings aberto — ignorado.");
                return;
            }
            if (DataContext is MainViewModel { RunningGame: not null } && OperatingSystem.IsWindows())
            {
                var gamePid = HandheldLauncher.App.Platform.GameSessionInfo.DetectedGamePid;
                GetWindowThreadProcessId(GetForegroundWindow(), out var foregroundPid);
                if (gamePid > 0 && foregroundPid == (uint)gamePid)
                {
                    DebugLog.Write("[VOLTAR] Jogo na frente — ignorado (use L3+R3 para o Quick Settings).");
                    return;
                }
            }
            EndStaleGameSession("View + Menu");

            DebugLog.Write("[VOLTAR] Trazendo o launcher para a frente.");
            RestoreFromTray();
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[VOLTAR] Falhou: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void SetGamepadComboDetectionForGame(bool gameRunning)
    {
        if (!OperatingSystem.IsWindows()) return;
        if (_gamepadComboModeIsGame == gameRunning) return;
        _gamepadComboModeIsGame = gameRunning;

        if (gameRunning)
        {
            EnsureHelperWatchdog();
            _helperRevivesThisGame = 0;
            _overlayHotkeyWatcher?.Dispose();
            _overlayHotkeyWatcher = null;
            GameInputHelper.StartHelperProcess();
            DebugLog.Write("[OVERLAY] Detector de L3+R3: GameInputHelper (jogo rodando).");

            _inGameXInputObserver?.Dispose();
            _inGameXInputObserver = null;
            // v0.28: só diagnóstico (não abre nada) e gasta bateria durante o jogo — desligado por padrão
            if (AppSettingsStore.Load().LogXInputDuringGame)
                _inGameXInputObserver = new OverlayHotkeyWatcher(
                    () => DebugLog.Write("[DIAG] XInput viu L3+R3 com o jogo rodando (só observação — overlay NÃO foi aberto por este detector)."),
                    observeOnly: true);
        }
        else
        {
            _inGameXInputObserver?.Dispose();
            _inGameXInputObserver = null;
            GameInputHelper.StopHelperProcess();
            _overlayHotkeyWatcher ??= new OverlayHotkeyWatcher(() =>
            {
                Dispatcher.UIThread.Post(ToggleOverlay);
            });
            DebugLog.Write("[OVERLAY] Detector de L3+R3: OverlayHotkeyWatcher (biblioteca).");
        }
    }

    public void OpenExternalUrl(string url)
    {
        try
        {
            _topmostEnforcerTimer?.Stop();
            Topmost = false;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = url, UseShellExecute = true });
            DispatcherTimer.RunOnce(() =>
            {
                if (IsVisible && _activeDialog is null)
                {
                    Topmost = true;
                    _topmostEnforcerTimer?.Start();
                }
            }, TimeSpan.FromSeconds(3));
        }
        catch (Exception ex) { DebugLog.Write($"[MAIN] Falha ao abrir URL externa: {ex.Message}"); }
    }

    private bool _overlayStartupQueued;
    private bool _isShuttingDownForOverlay;

    private void CreateOverlayAtStartup(MainViewModel vm)
    {
        var createdHere = false;
        if (_isShuttingDownForOverlay) return;
        try
        {
            if (_overlayWindow == null)
            {
                DebugLog.Write("[OVERLAY] Criando OverlayWindow na inicialização (restaura TDP/ventoinha).");
                _overlayWindow = new OverlayWindow(vm, _hidHideService);
                createdHere = true;
            }
            else DebugLog.Write("[OVERLAY] QS já criado pelo atalho antes da criação adiada.");
            // 0.29: receita que ficou aplicada (launcher fechou ou caiu com o jogo aberto) é
            // desfeita depois que o QS terminou de restaurar TDP/ventoinha — e só sem jogo aberto.
            // 0.30: jogo da biblioteca já aberto (o launcher reiniciou no meio do jogo)? Adota antes
            // do TDP inteligente começar (8 s) e da limpeza da receita (6 s).
            // A limpeza da receita espera a busca terminar (senão desfaria a receita do jogo adotado).
            var restoreAt = DateTime.UtcNow.AddSeconds(6);
            _ = AdoptThenRestoreAsync();
            async System.Threading.Tasks.Task AdoptThenRestoreAsync()
            {
                if (OperatingSystem.IsWindows()) await AdoptRunningGameAsync(vm);
                var wait = restoreAt - DateTime.UtcNow;
                if (wait > TimeSpan.Zero) await System.Threading.Tasks.Task.Delay(wait);
                if (vm.RunningGame is null) _overlayWindow?.RestoreRecipe("abertura do launcher");
            }
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[OVERLAY] Falha ao criar OverlayWindow na inicialização: {ex.Message}");
            if (createdHere) _overlayWindow = null;
        }
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        // 0.32 (auditoria, abertura): o QS era criado aqui, dentro da criação da janela principal — e o
        // construtor dele restaura TDP e ventoinha (≈1,5 s no log de 15/12) antes de a biblioteca aparecer.
        // Agora vem logo depois, com prioridade de fundo: a janela desenha primeiro. Se o atalho abrir o QS
        // antes disso, ele já é criado ali (e a restauração acontece igual, no construtor).
        if (!_overlayStartupQueued)
        {
            _overlayStartupQueued = true;
            Dispatcher.UIThread.Post(() => CreateOverlayAtStartup(vm), DispatcherPriority.Background);
        }

        SuspendGuardianService.Start(() =>
        {
            _overlayWindow?.ReapplyAfterSuspendResume();
            Dispatcher.UIThread.Post(RestoreGameFocusAfterResume);
        });
        Closed += (_, _) => ShutdownStepBounded("vigia da suspensão", SuspendGuardianService.Stop);

        // 0.27 beta.71: segurar View + Menu por 1 s traz o launcher para a frente.
        if (OperatingSystem.IsWindows())
        {
            var returnCombo = new ReturnToLauncherCombo(() => Dispatcher.UIThread.Post(BringLauncherBackFromCombo));
            Closed += (_, _) => ShutdownStepBounded("atalho View + Menu", returnCombo.Dispose);
        }

        vm.AddGameRequested += (_, _) => _ = OpenAddGameDialogAsync(vm);
        vm.EditGameRequested += (_, game) => _ = OpenEditGameDialogAsync(vm, game);
        vm.PinnedProgramOpened += (_, _) => Dispatcher.UIThread.Post(MinimizeToTaskbar);
        vm.RecipeNotesRequested += (_, game) => _ = OpenRecipeNotesDialogAsync(vm, game);
        vm.UpdateWindowRequested += (_, _) => Dispatcher.UIThread.Post(() => _ = OpenUpdateDialogAsync(vm));
        vm.LayoutPickerRequested += (_, _) => _ = OpenLayoutPickerAsync();
        vm.SettingsRequested += (_, _) => _ = OpenSettingsDialogAsync(vm);
        vm.SystemUpdateRequested += (_, _) => _ = OpenSystemUpdateDialogAsync();
        vm.DriverUpdateRequested += (_, _) => _ = OpenDriverUpdateDialogAsync();
        vm.HelpCenterRequested += (_, _) => _ = OpenHelpCenterDialogAsync();
        vm.DeviceHealthRequested += (_, _) => _ = OpenDeviceHealthDialogAsync(vm);
        vm.StorageManagerRequested += (_, _) => _ = OpenStorageManagerDialogAsync(vm);
        vm.XCloudRequested += (_, url) => OpenXCloud(url);
        vm.HealthAlerts.AlertRaised += alert => ShowHealthAlertPopup(vm, alert);

        vm.QuitRequested += (_, _) =>
        {
            WatchdogGate.MarkDeliberateQuit();
            vm.ClearOverlayNow();
            if (_overlayWindow != null) { _overlayWindow.IsAppClosing = true; _overlayWindow.Close(); }
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.Shutdown();
            else Close();
        };
        vm.TurnOffScreenRequested += (_, _) => TurnOffScreen();
        vm.RestartDeviceRequested += (_, _) => RestartDevice();
        vm.ShutdownDeviceRequested += (_, _) => ShutdownDevice();
        vm.RestartLauncherRequested += (_, _) =>
        {
            WatchdogGate.MarkDeliberateQuit();
            vm.ClearOverlayNow();
            if (_overlayWindow != null) { _overlayWindow.IsAppClosing = true; _overlayWindow.Close(); }
            RelaunchSelfAfterExit();
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.Shutdown();
            else Close();
        };
        vm.ElevationGuardRequested += async (_, req) =>
        {
            // v0.25.5 (Camada 1): sem admin, avisa antes de lançar o jogo e oferece
            // reiniciar elevado (UAC uma vez). true = reiniciar elevado.
            var restartAsAdmin = await ShowElevationGuardDialogAsync(req);
            vm.ResolveElevationGuard(restartAsAdmin);
            if (restartAsAdmin) RestartElevated(vm);
        };
        vm.GameDetailsRequested += (_, game) => _ = OpenGameDetailsDialogAsync(vm, game);

        vm.OpenOverlayRequested += (_, _) =>
        {
            try
            {
                DebugLog.Write("[OVERLAY] Handler disparado.");

                IntPtr gameHwnd = IntPtr.Zero;
                if (OperatingSystem.IsWindows())
                {
                    try { gameHwnd = GetForegroundWindow(); } catch (Exception swallowedEx) { HandheldLauncher.App.Diagnostics.DebugLog.Swallowed(swallowedEx); }
                }

                if (_overlayWindow == null)
                {
                    DebugLog.Write("[OVERLAY] Criando nova OverlayWindow (primeira vez).");
                    _overlayWindow = new OverlayWindow(vm, _hidHideService);
                }
                else
                {
                    DebugLog.Write("[OVERLAY] Reutilizando OverlayWindow existente.");
                }

                _overlayWindow.SetGameHwnd(gameHwnd);
                _overlayWindow.SetGamePid(_detectedGamePid);

                                DebugLog.Write($"[OVERLAY] Antes Show: IsVisible={_overlayWindow.IsVisible}, Pos={_overlayWindow.Position}, GameHwnd=0x{gameHwnd:X}");

                if (OperatingSystem.IsLinux())
                {
                    var prevX = HandheldLauncher.App.Platform.LinuxWindowActivator.GetActiveWindow();
                    var own = _overlayWindow.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
                    var semFoco = AppSettingsStore.Load().LinuxQsSemFoco;
                    _linuxQsSemFoco = semFoco;
                    _overlayWindow.LinuxSemFoco = semFoco;
                    // Modo experimental: o QS vira "filho" da janela ativa e nunca pede foco — nada a devolver depois.
                    // Mesmo no modo sem foco guarda a janela anterior: se o jogo se minimizar mesmo
                    // assim, o fecho do QS traz de volta (não faz nada se ele já estiver ativo).
                    _overlayWindow.SetLinuxPreviousActive(prevX == own ? IntPtr.Zero : prevX);
                    if (semFoco)
                    {
                        HandheldLauncher.App.Platform.LinuxWindowActivator.SetNoFocus(own);
                        HandheldLauncher.App.Platform.LinuxWindowActivator.SetTransientFor(own, prevX);
                        var gameX = prevX;
                        DispatcherTimer.RunOnce(() => DebugLog.Write(
                            $"[X11] Depois de abrir o QS (sem foco): janela 0x{gameX.ToInt64():x} = {HandheldLauncher.App.Platform.LinuxWindowActivator.DescribeState(gameX)}; ativa=0x{HandheldLauncher.App.Platform.LinuxWindowActivator.GetActiveWindow().ToInt64():x}"),
                            TimeSpan.FromMilliseconds(400));
                    }
                    DebugLog.Write($"[X11] Janela ativa antes do QS: 0x{prevX.ToInt64():x} (sem foco={semFoco})");
                }

                _overlayWindow.Opacity = 0;
                _overlayWindow.SetInitialPosition(); 
                _overlayWindow.Show();
                if (OperatingSystem.IsLinux() && _linuxQsSemFoco)
                {
                    var qsX = _overlayWindow.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
                    var parentX = HandheldLauncher.App.Platform.LinuxWindowActivator.GetActiveWindow();
                    if (parentX != qsX) HandheldLauncher.App.Platform.LinuxWindowActivator.SetTransientFor(qsX, parentX);
                }
                if (OperatingSystem.IsLinux() && !_linuxQsSemFoco)
                    HandheldLauncher.App.Platform.LinuxWindowActivator.RaiseWithRetry(
                        () => _overlayWindow.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero, () => _overlayWindow.IsVisible);

                // O bloco que forçava Activate() e SetForegroundWindow()
                // O WS_EX_NOACTIVATE dentro da OverlayWindow já garante que ela apareça por cima sem roubar o foco.

                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        _overlayWindow.Opacity = 1;
                        DebugLog.Write($"[OVERLAY] Mostrado (reposicionado pelo OnOpened). Pos={_overlayWindow.Position}, IsVisible={_overlayWindow.IsVisible}");
                        // v0.25.9: foto do estado de entrada (depois de mostrar, pra não atrasar o painel).
                        DebugLog.Write($"[QS-INPUT] Aberto · {DescribeInputState()}");
                    }
                    catch (Exception ex)
                    {
                        DebugLog.Write($"[OVERLAY] PostShow EXCEPTION: {ex.Message}");
                        _overlayWindow.Opacity = 1;
                    }
                }, DispatcherPriority.Loaded);

                DebugLog.Write($"[OVERLAY] Depois Show: IsVisible={_overlayWindow.IsVisible}, Pos={_overlayWindow.Position}");
            }
            catch (Exception ex)
            {
                DebugLog.Write("========== ERRO AO ABRIR OVERLAY ==========");
                DebugLog.Write(ex.ToString());
                DebugLog.Write("===========================================");
                try { _overlayWindow?.Close(); } catch (Exception swallowedEx) { HandheldLauncher.App.Diagnostics.DebugLog.Swallowed(swallowedEx); }
                _overlayWindow = null;
            }
        };

        StartGameWatcher(vm);
        StartBatteryMonitor(vm);
        StartDownloadsRefreshTimer(vm);

        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.IsFilterApplicationsActive))
            {
                if (_addButtonFocused) SetAddButtonFocused(false);
            }

            if (e.PropertyName == nameof(MainViewModel.IsFilterAllActive))
                FadeIn(GamesItemsControl, 220);

            if (e.PropertyName == nameof(MainViewModel.IsFilterCloudActive))
                UpdateCloudGrid(vm);

            if (e.PropertyName == nameof(MainViewModel.IsLaunching))
            {
                if (vm.IsLaunching && !string.IsNullOrEmpty(vm.LaunchingGameTitle))
                {
                    try { _healthPopup?.Close(); } catch (Exception swallowedEx) { DebugLog.Swallowed(swallowedEx); }
                    DebugLog.Write($"[JOGO] '{vm.LaunchingGameTitle}' abriu — minimizando launcher + popup.");
                    if (OperatingSystem.IsWindows()) HandheldLauncher.App.Platform.AdrenalinHost.StartWindowGuard(TimeSpan.FromSeconds(60), "jogo abriu");
                    if (IsVisible) MinimizeToTray();
                    ShowLaunchPopup(vm.LaunchingGameTitle, vm.LaunchingGameIconPath);
                }
                else if (!vm.IsLaunching && !OperatingSystem.IsWindows())
                {
                    // Linux: não há detector de janela do jogo (Win32); fecha o popup
                    // pouco depois de o lançamento terminar.
                    CloseLaunchPopupWithGrace();
                }
                return;
            }

            if (e.PropertyName == nameof(MainViewModel.LaunchingGameIconPath))
            {
                _launchPopup?.UpdateIcon(vm.LaunchingGameIconPath);
                return;
            }

            if (e.PropertyName == nameof(MainViewModel.RunningGame))
            {
                HandheldLauncher.App.Platform.GameSessionInfo.RunningGameId = vm.RunningGame?.Id;
                HandheldLauncher.App.Platform.FpsCapService.Shared?.Poke();
                SetGamepadComboDetectionForGame(vm.RunningGame is not null);

                if (vm.RunningGame is not null)
                {
                    if (IsVisible) MinimizeToTray();
                    ApplyRecipeForRunningGame(vm);
                }
                else
                {
                    DebugLog.Write("[JOGO] Jogo fechou — restaurando launcher.");
                    _overlayWindow?.RestoreRecipe("jogo fechou");
                    vm.RefreshRecipeBadges();   // 0.29: pode ter salvado uma receita no QS
                    if (!IsVisible) RestoreFromTray();
                    StartRenderCheckAfterGame();
                }
            }
        };

        ApplyAppearance(vm, AppSettingsStore.Load());
        _ = vm.RunUpdateLoopAsync();

        try
        {
            var settings = AppSettingsStore.Load();
            if (!settings.FirstRunDone) Dispatcher.UIThread.Post(() => _ = OpenFirstRunDialogAsync(vm), DispatcherPriority.Background);
            else if (vm.UpdatesInstalled && !settings.ModeChosen && !settings.KioskMode) Dispatcher.UIThread.Post(() => _ = OpenSettingsDialogAsync(vm), DispatcherPriority.Background);
        }
        catch (Exception swallowedEx) { HandheldLauncher.App.Diagnostics.DebugLog.Swallowed(swallowedEx); }
    }

    private async Task<bool> ShowElevationGuardDialogAsync(MainViewModel.ElevationGuardRequest request)
    {
        var dialog = new ElevationGuardWindow(request.GameTitle, request.TdpMode) { Topmost = true };
        _activeDialog = dialog;
        try { return await dialog.ShowDialog<bool>(this); }
        finally { _activeDialog = null; }
    }

    private void RestartElevated(MainViewModel vm)
    {
        WatchdogGate.MarkDeliberateQuit();
        vm.ClearOverlayNow();
        if (_overlayWindow != null) { _overlayWindow.IsAppClosing = true; _overlayWindow.Close(); }
        LauncherRestart.TryStartReplacementAsAdmin();
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.Shutdown();
        else Close();
    }

    private Window? _activeDialog;

    /// <summary>0.30: acha um jogo da biblioteca já rodando (programa com janela) e adota.</summary>
    private async System.Threading.Tasks.Task AdoptRunningGameAsync(MainViewModel vm)
    {
        try
        {
            var games = vm.AllLibraryGames.ToList();
            var me = Environment.ProcessId;
            var game = await System.Threading.Tasks.Task.Run(() =>
            {
                var paths = new List<(string, int)>();
                foreach (var p in System.Diagnostics.Process.GetProcesses())
                    using (p)
                    {
                        try
                        {
                            if (p.Id == me || p.SessionId == 0 || p.MainWindowHandle == IntPtr.Zero) continue;
                            if (p.MainModule?.FileName is { Length: > 0 } path) paths.Add((path, p.Id));
                        }
                        catch (Exception swallowedEx) { HandheldLauncher.App.Diagnostics.DebugLog.Swallowed(swallowedEx); }
                    }
                return HandheldLauncher.Core.Services.RunningGameMatcher.Match(games, paths);
            });
            if (game is { } m) vm.AdoptRunningGame(m.Game, m.Pid);
        }
        catch (Exception ex) { DebugLog.Swallowed(ex); }
    }
}
