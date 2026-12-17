using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using HandheldLauncher.App.Input;
using HandheldLauncher.App.Platform;
using HandheldLauncher.Core.Services;

namespace HandheldLauncher.App.Views.Qs;

/// <summary>
/// QS 2.0 — painel do Quick Settings. Só UI: presets de TDP e resoluções vêm
/// do Core (testados). O <c>OverlayWindow</c> liga os serviços de hardware pelos
/// eventos abaixo — mantém este painel sem chamadas Windows e reutilizável.
/// </summary>
public partial class QsPanel : UserControl
{
    private readonly List<Button> _tdpButtons = new();
    private readonly List<Button> _smartFpsButtons = new();
    private readonly List<Button> _smartNavigationButtons = new();
    private readonly List<Button> _resolutionButtons = new();
    private readonly List<Button> _fanButtons = new();
    private readonly List<Button> _colorButtons = new();
    private readonly List<Button> _losslessButtons = new();
    private readonly List<Button> _captureButtons = new();
    private readonly List<Button> _amdButtons = new();
    private readonly List<Button> _hudButtons = new();
    private readonly List<Button> _powerPlanButtons = new();

    // Navegação por D-pad (mesma semântica do painel antigo).
    private readonly List<Border> _cards = new();
    private int _focusGroup = 0;   // 0.._cards.Count (o último = Fechar Menu)
    private bool _subOpen = false;
    private int _subIndex = 0;

    private int _minWatts = 5;
    private int _maxWatts = 35;
    private int _customWatts = QsPowerPresets.DesempenhoWatts;
    private bool _customPresetActive;
    // TDP personalizado: a barra fica TRAVADA até o usuário escolher "Person." (edição).
    private bool _tdpEditing;
    private int _tdpEditStartWatts;
    private PowerPreset _activePreset = PowerPreset.Normal;
    private PowerPreset _presetBeforeEdit = PowerPreset.Normal;
    private const int TdpFineStep = 1;
    private const int TdpCoarseStep = 10;
    private bool _suppressEvents = false;
    private bool _losslessOn = false;
    private const int FpsMin = 20, FpsMax = 120, FpsFineStep = 5, FpsCoarseStep = 10;
    private bool _fpsEditing;
    private int _fpsEditStart;
    private Button? _smartTargetButton;
    private Button? _smartResetButton;
    private string? _smartResetNotice;
    private bool _resetAllArmed;
    private readonly DispatcherTimer _fpsDebounce = new() { Interval = TimeSpan.FromMilliseconds(900) };
    private int _smartTargetFps = 60;          // meta em vigor (do jogo ou a padrão)
    private int _defaultTargetFps = 60;        // meta das Configurações
    private int? _gameTargetFps;               // meta própria do jogo aberto
    private string? _runningGameId;
    private string _runningGameTitle = "";
    private Button? _smartDefaultButton;
    private TextBlock? _smartDefaultLabel;
    private const string SmartDefaultTag = "smart-default";

    /// <summary>
    /// Jogo aberto agora (ou null). Com jogo aberto, a meta escolhida no painel vale só
    /// para ele e fica guardada; sem jogo, muda a meta padrão.
    /// </summary>
    /// <summary>Quem informa o jogo aberto agora (a janela do QS), para conferir no clique.</summary>
    public Func<(string? Id, string? Title)>? RunningGameProvider { get; set; }

    /// <summary>
    /// O jogo pode ter fechado (ou aberto) com o painel aberto: confere antes de gravar a
    /// meta. Se mudou, só atualiza a tela — o toque seguinte já vale para o estado certo.
    /// </summary>
    private bool RunningGameChanged()
    {
        if (RunningGameProvider is null) return false;
        var (id, title) = RunningGameProvider();
        var normalized = string.IsNullOrWhiteSpace(id) ? null : id;
        if (normalized == _runningGameId) return false;
        SetRunningGame(normalized, title);
        RefreshSmartTdp();
        return true;
    }

    public void SetRunningGame(string? gameId, string? title)
    {
        _runningGameId = string.IsNullOrWhiteSpace(gameId) ? null : gameId;
        _runningGameTitle = title ?? "";
        TxtHeaderTitle.Text = string.IsNullOrWhiteSpace(title) ? "Quick Settings" : title;
        RefreshRecipeCard();
    }

    public void SetRecipeStatus(string message) => TxtRecipeStatus.Text = message;

    private void BuildRecipeChips()
    {
        RecipeHost.Children.Clear();
        _recipeButtons.Clear();
        _recipeSaveButton = MakeChip("💾", "Deste jogo");
        _recipeSaveButton.Click += (_, _) => RequestSaveRecipe();
        _recipeButtons.Add(_recipeSaveButton);
        RecipeHost.Children.Add(_recipeSaveButton);
        // 0.31: receita padrão — vale para jogos sem receita própria (funciona sem jogo aberto).
        var defaultButton = MakeChip("💾", "Padrão");
        defaultButton.Tag = "default";
        defaultButton.Click += (_, _) => SaveDefaultRecipeRequested?.Invoke(this, EventArgs.Empty);
        _recipeButtons.Add(defaultButton);
        RecipeHost.Children.Add(defaultButton);
        RefreshRecipeCard();
    }

    private void RequestSaveRecipe()
    {
        if (_runningGameId is null) { TxtRecipeStatus.Text = "Abra um jogo para salvar a receita dele."; return; }
        SaveRecipeRequested?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshRecipeCard()
    {
        if (TxtRecipeStatus is null) return;
        TxtRecipeStatus.Text = _runningGameId is null
            ? "Padrão: salva o que está ligado aqui para os jogos sem receita. Com um jogo aberto, salve também a dele."
            : $"Deste jogo: receita de {_runningGameTitle} (no monitor vira a receita desta tela). Padrão: jogos sem receita.";
    }

    // O TDP demora ~500 ms a aplicar no EC: só mandamos depois de o dedo parar.
    private readonly DispatcherTimer _tdpDebounce = new() { Interval = TimeSpan.FromMilliseconds(450) };

    public QsPanel()
    {
        InitializeComponent();

        TdpSlider.IsEnabled = false; // travada até escolher "Person."

        _tdpDebounce.Tick += (_, _) =>
        {
            _tdpDebounce.Stop();
            // Ajuste por toque já aplicado: "cancelar" passa a voltar para este valor.
            if (_tdpEditing) { _tdpEditStartWatts = _customWatts; _presetBeforeEdit = PowerPreset.Custom; }
            TdpWattsRequested?.Invoke(this, _customWatts);
        };

        TdpSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property != Slider.ValueProperty) return;
            _customWatts = (int)Math.Round(TdpSlider.Value);
            TxtTdp.Text = $"{_customWatts} W";
            if (_suppressEvents) return;
            if (!_tdpEditing) return;
            ScheduleTdpApply();
        };

        BrightnessSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property != Slider.ValueProperty) return;
            var brightness = (int)Math.Round(BrightnessSlider.Value);
            TxtBrightness.Text = $"{brightness}%";
            if (_suppressEvents) return;
            BrightnessChanged?.Invoke(this, brightness);
        };

        BuildPowerPresets();
        BuildSmartFpsChips();
        BuildHudChips();
        BuildRecipeChips();

        // Ordem vertical do D-pad acompanha a ordem visual dos cartões.
        _cards.Add(BrightnessCard);
        _cards.Add(ResolutionCard);
        _cards.Add(ColorCard);
        _cards.Add(FanCard);
        _cards.Add(TdpCard);
        _cards.Add(HudCard);
        _cards.Add(LosslessCard);
        _cards.Add(AmdCard);
        _cards.Add(CaptureCard);
        _losslessButtons.AddRange(new[] { BtnFgOff, BtnFgAmd, BtnLosslessToggle, BtnLossless2x, BtnLossless3x, BtnLossless4x });
        _amdButtons.AddRange(new[] { BtnUpOff, BtnRsr, BtnFsr4, BtnAntiLag, BtnSharpen, BtnChill, BtnGfxAllOff });
        _captureButtons.AddRange(new[] { BtnPrint, BtnRecord });
        _cards.Add(PowerPlanCard);
        _cards.Add(RecipeCard);
        _cards.Add(VolumeCard);   // 0.30: grupo 11 (fica fora das abas, junto do brilho)
        _cards.Add(FpsLimitBox);  // 0.30: grupo 12 (limite de FPS, aba Desempenho)
        _cards.Add(RefreshCard);  // 0.31: grupo 13 (Hz, aba Tela)
        _cards.Add(InsightCard);  // 0.31: grupo 14 (dica do jogo, aba Desempenho)
        _insightNav.Add(BtnInsightApply);
        _hiddenByFeature.Add(14);
        _fpsLimitNav.Add(BtnFpsLimitToggle);
        FpsLimitSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property != Slider.ValueProperty) return;
            TxtFpsLimitValue.Text = $"{(int)Math.Round(FpsLimitSlider.Value)} FPS";
            if (_suppressEvents) return;
            _fpsLimitDebounce.Stop();
            _fpsLimitDebounce.Start();
        };
        _fpsLimitDebounce.Tick += (_, _) =>
        {
            _fpsLimitDebounce.Stop();
            var v = (int)Math.Round(FpsLimitSlider.Value / 5.0) * 5;
            if (v != CurrentFpsLimit()) SetFpsLimit(v);
        };

        _tabButtons.AddRange(new[] { TabPerf, TabGfx, TabScreen });
        VolumeSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property != Slider.ValueProperty) return;
            var volume = (int)Math.Round(VolumeSlider.Value);
            TxtVolume.Text = $"{volume}%";
            if (_suppressEvents) return;
            VolumeChanged?.Invoke(this, volume);
        };
        _headerTimer.Tick += (_, _) => RefreshHeaderFps();
        PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty) return;
            if (IsVisible) { RefreshHeaderFps(); _headerTimer.Start(); } else _headerTimer.Stop();
        };

        SelectTab(0, focusContent: false);
        RefreshFocusVisual();
    }

    // ----------------------------------------------------------------- eventos

    public event EventHandler? CloseRequested;
    public event EventHandler? SettingsRequested;
    public event EventHandler<int>? BrightnessChanged;
    public event EventHandler<bool>? LosslessToggled;
    /// <summary>0.30: escolha da geração de quadros (desligada / AMD / Lossless).</summary>
    public event EventHandler<HandheldLauncher.Core.Services.Graphics.FrameGenSource>? FrameGenRequested;
    /// <summary>0.30: liga/desliga um recurso do driver AMD ("antilag", "sharpen", "chill", ampliação "up-off"/"rsr"/"fsr4").</summary>
    public event EventHandler<string>? AmdFeatureRequested;
    /// <summary>0.30: o limite de FPS do TDP inteligente mudou (o OverlayWindow desliga o Chill).</summary>
    public event EventHandler<bool>? SmartFpsLimitChanged;
    public event EventHandler<string>? PowerPlanRequested;

    // Ponte com o painel antigo: cada evento leva o **Button de origem**, com o
    // Tag no formato que os handlers existentes esperam ("Eco", "1600x900",
    // "Automático", "1"). Assim nada do OverlayWindow é reescrito.
    public event EventHandler<int>? TdpWattsRequested;
    public event EventHandler<Button>? ResolutionRequested;
    public event EventHandler<Button>? FanRequested;
    public event EventHandler<Button>? ColorRequested;
    public event EventHandler<Button>? MultiplierRequested;
    public event EventHandler? PrintRequested;
    public event EventHandler? RecordRequested;
    public event EventHandler<int>? HudPresetRequested;
    /// <summary>0.29: "Salvar como receita deste jogo".</summary>
    public event EventHandler? SaveRecipeRequested;
    public event EventHandler? SaveDefaultRecipeRequested;

    public string? RunningGameId => _runningGameId;
    public string RunningGameTitle => _runningGameTitle;
    private readonly List<Button> _recipeButtons = new();
    private Button? _recipeSaveButton;

    // ----------------------------------------------------------------- estado

    public void Initialize(
        string? deviceId,
        int minWatts,
        int maxWatts,
        int currentWatts,
        IReadOnlyList<string> fanModes,
        IReadOnlyList<string> colorModes,
        int nativeWidth = 1920,
        int nativeHeight = 1080,
        string currentFan = "",
        int currentColor = 0,
        int currentMultiplier = 0,
        PowerPreset currentPreset = PowerPreset.Normal)
    {
        _suppressEvents = true;
        try
        {
            _minWatts = Math.Min(minWatts, maxWatts);
            _maxWatts = Math.Max(minWatts, maxWatts);
            _customWatts = Math.Clamp(currentWatts, _minWatts, _maxWatts);

            TdpSlider.Minimum = _minWatts;
            TdpSlider.Maximum = _maxWatts;
            TxtTdpMin.Text = $"{_minWatts} W";
            TxtTdpMax.Text = $"{_maxWatts} W";
            TdpSlider.Value = _customWatts;
            TxtTdp.Text = $"{_customWatts} W";

            BuildResolutions(ScreenPresets.ForDevice(deviceId, nativeWidth, nativeHeight));
            BuildFanChips(fanModes);
            BuildColorChips(colorModes);

            SelectPowerPreset(currentPreset);
            SelectFan(currentFan);
            SelectColor(currentColor);
            SelectMultiplier(currentMultiplier);
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    public void HideElevationWarning() { _elevationWarningWanted = false; ElevationWarning.IsVisible = false; }

    public void ShowElevationWarning(string message)
    {
        TxtElevationWarning.Text = message;
        _elevationWarningWanted = true;
        ElevationWarning.IsVisible = InView(4);
    }

    public void SetScreenInfo(string text) => TxtScreenInfo.Text = text;

    internal void InitializePowerPlans(IReadOnlyList<PowerPlanInfo> plans)
    {
        PowerPlanHost.Children.Clear();
        _powerPlanButtons.Clear();

        foreach (var plan in plans)
        {
            var button = MakeChip("⚡", plan.Name);
            button.Tag = plan.Guid;
            button.Classes.Set("active", plan.IsActive);
            button.Click += (_, _) => PowerPlanRequested?.Invoke(this, plan.Guid);
            _powerPlanButtons.Add(button);
            PowerPlanHost.Children.Add(button);
        }

        TxtPowerPlanStatus.Text = plans.Count == 0
            ? "Planos de energia indisponíveis nesta plataforma."
            : string.Empty;
    }

    public void SelectPowerPlan(string guid)
    {
        foreach (var button in _powerPlanButtons)
            button.Classes.Set("active", string.Equals(button.Tag?.ToString(), guid, StringComparison.OrdinalIgnoreCase));
    }

    public void SetPowerPlanStatus(string message) => TxtPowerPlanStatus.Text = message;

    /// <summary>Bateria mostrada no rodapé (o painel não tem DataContext).</summary>
    public void SetBattery(string text)
    {
        TxtBattery.Text = text;
        // 0.30: o ícone acompanha a carga (primeiro número do texto, ex.: "78% · 1h10").
        var m = System.Text.RegularExpressions.Regex.Match(text ?? "", @"(\d{1,3})\s*%");
        if (m.Success && int.TryParse(m.Groups[1].Value, out var pct))
            BatteryFill.Width = Math.Max(1.5, 11 * Math.Clamp(pct, 0, 100) / 100.0);
    }

    /// <summary>0.30: volume do sistema (0–100) mostrado na barra; -1 = desconhecido.</summary>
    public void SetVolume(int percent)
    {
        _suppressEvents = true;
        if (percent >= 0) VolumeSlider.Value = Math.Clamp(percent, 0, 100);
        TxtVolume.Text = percent >= 0 ? $"{VolumeSlider.Value:0}%" : "—";
        _suppressEvents = false;
    }

    public event EventHandler<int>? VolumeChanged;

    /// <summary>0.30: FPS do jogo para o cabeçalho (null = sem leitura). Lido a cada segundo com o painel aberto.</summary>
    public Func<double?>? FpsProvider { get; set; }

    private readonly DispatcherTimer _headerTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    private void RefreshHeaderFps()
    {
        double? fps = null;
        try { fps = FpsProvider?.Invoke(); } catch (Exception swallowedEx) { HandheldLauncher.App.Diagnostics.DebugLog.Swallowed(swallowedEx); }
        TxtHeaderFps.Text = fps is { } v && v > 0 ? $"{Math.Round(v):0}" : "";
        TxtHeaderFpsUnit.Text = fps is { } w && w > 0 ? "FPS" : "";
        RefreshSummary();
    }

    // ---- 0.30: abas (Desempenho, Gráficos, Tela, Sistema) ----
    private int _tab;
    private readonly List<Button> _tabButtons = new();
    /// <summary>Grupos (índices de _cards) de cada aba, na ordem da tela. Brilho (0) e volume (11) ficam fora das abas.</summary>
    /// <summary>12/12: Sistema saiu — receita e plano de energia foram para Desempenho, captura ficou fixa.</summary>
    private static readonly int[][] TabGroups = { new[] { 14, 4, 12, 3, 9, 10 }, new[] { 6, 7 }, new[] { 1, 13, 2, 5 } };
    private const int VolumeGroup = 11, CaptureGroup = 8, FpsLimitGroup = 12;
    private static bool IsFixedGroup(int g) => g == 0 || g == VolumeGroup || g == CaptureGroup;

    private void OnTabClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string t } && int.TryParse(t, out var i)) SelectTab(i, focusContent: false);
    }

    private void SelectTab(int index, bool focusContent)
    {
        var previousTab = _tab;
        _tab = ((index % TabGroups.Length) + TabGroups.Length) % TabGroups.Length;
        for (var i = 0; i < _tabButtons.Count; i++) _tabButtons[i].Classes.Set("active", i == _tab);
        for (var g = 0; g < _cards.Count; g++)
            if (!IsFixedGroup(g)) _cards[g].IsVisible = InView(g) && CardAllowed(g);
        ElevationWarning.IsVisible = InView(4) && _elevationWarningWanted;
        _subOpen = false;
        _subIndex = 0;
        if (IsListStyle)
        {
            // Lista/Resumo: LB/RB pulam de seção (seção sem cartão visível é saltada); a rolagem acompanha o foco.
            var step = index < previousTab ? -1 : 1;
            for (var tries = 0; tries < TabGroups.Length && !TabGroups[_tab].Any(g => _cards[g].IsVisible); tries++)
                _tab = ((_tab + step) % TabGroups.Length + TabGroups.Length) % TabGroups.Length;
            if (focusContent || (!IsFixedGroup(_focusGroup) && _focusGroup != _cards.Count))
                _focusGroup = TabGroups[_tab].FirstOrDefault(g => _cards[g].IsVisible, 0);
            if (!focusContent) QsScroll.Offset = new Avalonia.Vector(0, 0);
            RefreshFocusVisual();
            return;
        }
        QsScroll.Offset = new Avalonia.Vector(0, 0);
        if (focusContent || (!IsFixedGroup(_focusGroup) && _focusGroup != _cards.Count))
            _focusGroup = TabGroups[_tab].FirstOrDefault(g => _cards[g].IsVisible, 0);
        RefreshFocusVisual();
    }

    // ---- 0.31: estilo do QS (Configurações → Aparência) ----
    private int _style;
    private bool IsListStyle => _style is 1 or 2;

    /// <summary>O cartão aparece no estilo atual? (Abas: só os da aba; Lista/Resumo: todos.)</summary>
    private bool InView(int group) => IsListStyle || TabGroups[_tab].Contains(group);

    /// <summary>0 Abas, 1 Lista, 2 Resumo. Chamado a cada abertura com o valor das Configurações.</summary>
    public void SetStyle(int style)
    {
        style = Math.Clamp(style, 0, 2);
        if (style == _style) return;
        _style = style;
        TabBarHost.IsVisible = !IsListStyle;
        SecPerf.IsVisible = SecGfx.IsVisible = SecScreen.IsVisible = IsListStyle;
        SummaryStrip.IsVisible = _style == 2;
        RefreshSummary();
        SelectTab(0, focusContent: false);
    }

    /// <summary>Resumo: FPS, watts, temperatura e bateria (atualiza junto com o FPS do cabeçalho).</summary>
    public void RefreshSummary()
    {
        if (_style != 2) return;
        TxtSumFps.Text = string.IsNullOrEmpty(TxtHeaderFps.Text) ? "—" : TxtHeaderFps.Text;
        TxtSumWatts.Text = string.IsNullOrWhiteSpace(TxtTdp.Text) ? "—" : TxtTdp.Text;
        var temp = HandheldLauncher.App.Platform.GameSessionInfo.CpuTemperatureC;
        TxtSumTemp.Text = temp > 0 ? $"{Math.Round(temp):0} °C" : "—";
        TxtSumBattery.Text = string.IsNullOrWhiteSpace(TxtBattery.Text) ? "—" : TxtBattery.Text;
    }

    /// <summary>Cartões que o código antigo esconde (ex.: Lossless fora do Windows, receita sem jogo) continuam escondidos.</summary>
    private readonly HashSet<int> _hiddenByFeature = new();
    private bool _elevationWarningWanted;
    private bool CardAllowed(int group) => !_hiddenByFeature.Contains(group);

    /// <summary>Ordem do D-pad: brilho, volume, cartões da aba, Fechar.</summary>
    private List<int> NavOrder()
    {
        var order = new List<int> { 0, VolumeGroup, CaptureGroup };
        if (IsListStyle) order.AddRange(TabGroups.SelectMany(t => t).Where(g => _cards[g].IsVisible));
        else order.AddRange(TabGroups[_tab].Where(g => _cards[g].IsVisible));
        order.Add(_cards.Count);
        return order;
    }

    public void SetBrightness(int percent)
    {
        _suppressEvents = true;
        BrightnessSlider.Value = Math.Clamp(percent, 0, 100);
        TxtBrightness.Text = $"{BrightnessSlider.Value:0}%";
        _suppressEvents = false;
    }

    public void SetFanStatus(string text) => TxtFanStatus.Text = text;

    private void ScheduleTdpApply()
    {
        _tdpDebounce.Stop();
        _tdpDebounce.Start();
    }

    // ----------------------------------------------------------------- seleção

    public void SelectPowerPreset(PowerPreset preset)
    {
        for (var i = 0; i < _tdpButtons.Count; i++)
        {
            var isSmart = ReferenceEquals(_tdpButtons[i], _smartButton);
            _tdpButtons[i].Classes.Set("active", isSmart ? _smartOn : !_smartOn && _tdpButtons[i].Tag is PowerPreset p && p == preset);
            _tdpButtons[i].Opacity = _smartOn && !isSmart ? 0.5 : 1;
        }

        // 0.30: selo do modo ao lado dos watts.
        TxtTdpMode.Text = _smartOn ? "Inteligente" : preset switch
        {
            PowerPreset.Eco => "Eco",
            PowerPreset.Desempenho => "Desempenho",
            PowerPreset.Custom => "Personalizado",
            _ => "Normal",
        };

        // v0.25.3: no "Person." o D-pad ajusta o slider diretamente.
        _activePreset = preset;
        _customPresetActive = preset == PowerPreset.Custom;
        if (TdpSlider is not null) TdpSlider.IsEnabled = !_smartOn && _tdpEditing;
        if (TxtTdpHint is not null && !_tdpEditing && !_fpsEditing)
            TxtTdpHint.Text = _smartOn ? SmartHint()
                : _customPresetActive ? "Personalizado ativo • selecione Person. e A para ajustar" : "";
    }

    // ---- v0.27: TDP inteligente no painel
    private const string SmartTag = "smart";
    private Button? _smartButton;
    private bool _smartOn;

    /// <summary>Relê a opção a cada abertura do painel (pode ter mudado nas Configurações).</summary>
    /// <summary>O painel vai ser escondido: nenhum ajuste fica aberto (o da meta aplica um toque pendente).</summary>
    public void CancelEdits()
    {
        EndTdpEdit(apply: false);
        if (_fpsEditing) EndFpsEdit(apply: _fpsDebounce.IsEnabled);
        _resetAllArmed = false;
    }

    public void RefreshSmartTdp()
    {
        // Ajuste da meta que ficou aberto de outra vez: descarta sem gravar nada.
        if (_fpsEditing) { _fpsEditing = false; _fpsDebounce.Stop(); }
        _resetAllArmed = false;
        _subOpen = false;
        _subIndex = 0;
        _smartOn = OperatingSystem.IsWindows() && ReadSmartTdpSetting();
        if (_smartOn) EndTdpEdit(apply: false); // ligado em outro lugar: o ajuste manual aberto não vale mais
        try
        {
            var settings = HandheldLauncher.Core.Services.AppSettingsStore.Load();
            _defaultTargetFps = NormalizeSmartTarget(settings.SmartTdpTargetFps);
        }
        catch { _defaultTargetFps = 60; }
        _gameTargetFps = _runningGameId is null
            ? null
            : HandheldLauncher.Core.Services.SmartTdp.SmartTdpTargetStore.Shared.Get(_runningGameId);
        if (_gameTargetFps is { } own) _gameTargetFps = NormalizeSmartTarget(own);
        _smartTargetFps = _gameTargetFps ?? _defaultTargetFps;
        SelectPowerPreset(_activePreset);
        RefreshSmartFpsVisuals();

        // Com o modo inteligente no comando, o número mostrado é o que ele está aplicando.
        var watts = HandheldLauncher.App.Platform.GameSessionInfo.SmartTdpWatts;
        if (!_tdpEditing) TxtTdp.Text = _smartOn && watts > 0 ? $"{watts} W" : $"{_customWatts} W";
    }

    private static string SmartHint()
    {
        var watts = HandheldLauncher.App.Platform.GameSessionInfo.SmartTdpWatts;
        var possible = HandheldLauncher.App.Platform.GameSessionInfo.SmartTdpPossibleFps;
        if (watts > 0 && possible > 0)
        {
            // Sugere uma meta que o jogo alcança com folga (múltiplo de 5 abaixo do possível).
            var suggested = Math.Max(FpsMin, (int)Math.Floor(possible * 0.95 / FpsFineStep) * FpsFineStep);
            return $"Meta fora de alcance agora: o jogo dá ~{possible} FPS ({watts} W) • para economizar, baixe a meta para {suggested}";
        }
        return watts > 0
            ? $"Modo inteligente no comando: {watts} W agora, TDP e ventoinha"
            : "Modo inteligente: ajusta TDP e ventoinha sozinho durante o jogo";
    }

    private static bool ReadSmartTdpSetting()
    {
        try { return HandheldLauncher.Core.Services.AppSettingsStore.Load().SmartTdpEnabled; }
        catch { return false; }
    }

    private static int NormalizeSmartTarget(int fps) =>
        fps <= 0 ? 60 : Math.Clamp((int)Math.Round(fps / (double)FpsFineStep) * FpsFineStep, FpsMin, FpsMax);

    private void BuildSmartFpsChips()
    {
        SmartFpsHost.Children.Clear();
        _smartFpsButtons.Clear();
        _smartNavigationButtons.Clear();

        // 0.30: a meta é escolhida em opções prontas (pedido do usuário: só a meta, sem barra).
        foreach (var fps in SmartTargetPresets)
        {
            var chip = MakeChip(null, $"{fps}");
            chip.Tag = $"meta:{fps}";
            chip.MinWidth = 52;
            var value = fps;
            chip.Click += (_, _) => SetSmartTdpTargetFps(value);
            _smartFpsButtons.Add(chip);
            SmartFpsHost.Children.Add(chip);
        }

        // 0.30: limite de FPS (vale com qualquer TDP): Livre / 30 / 40 / 60 / 120.
        FpsLimitHost.Children.Clear();
        _fpsLimitButtons.Clear();
        foreach (var fps in HandheldLauncher.Core.Services.FpsLimitStore.Presets)
        {
            var chip = MakeChip(null, fps == 0 ? "Livre" : $"{fps}");
            chip.Tag = $"limit:{fps}";
            chip.MinWidth = 52;
            var value = fps;
            chip.Click += (_, _) => SetFpsLimit(value);
            _fpsLimitButtons.Add(chip);
            FpsLimitHost.Children.Add(chip);
        }

        _fpsDebounce.Tick += (_, _) =>
        {
            _fpsDebounce.Stop();
            if (!_fpsEditing) return;
            // Ajuste por toque já aplicado: "cancelar" passa a voltar para este valor.
            var touched = NormalizeSmartTarget((int)Math.Round(FpsSlider.Value));
            SetSmartTdpTargetFps(touched);
            if (_smartTargetFps == touched) _fpsEditStart = touched; // só se gravou de verdade
        };
        FpsSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property != Slider.ValueProperty) return;
            TxtFps.Text = $"{(int)Math.Round(FpsSlider.Value)} FPS";
            if (_suppressEvents || !_fpsEditing) return;
            _fpsDebounce.Stop();
            _fpsDebounce.Start();
        };

        RefreshSmartFpsVisuals();
    }

    private void RefreshSmartFpsVisuals()
    {
        SmartFpsCard.IsVisible = _smartOn;
        TdpSlider.IsEnabled = !_smartOn && _tdpEditing;
        foreach (var button in _tdpButtons)
        {
            var isSmart = ReferenceEquals(button, _smartButton);
            button.IsEnabled = !_smartOn || isSmart;
        }

        var gameOpen = _runningGameId is not null;
        TxtSmartFpsTitle.Text = (gameOpen && !string.IsNullOrWhiteSpace(_runningGameTitle)
            ? $"Meta de FPS em {_runningGameTitle}"
            : "Meta de FPS padrão") + $" · {_smartTargetFps}"
            + (CurrentFpsLimit() is var cap && cap > 0 && cap < _smartTargetFps ? $" (limitada a {cap} pelo limite de FPS)" : "");
        if (!_smartOn && _fpsEditing) EndFpsEdit(apply: false);
        foreach (var chip in _smartFpsButtons)
            chip.Classes.Set("active", Equals(chip.Tag, $"meta:{_smartTargetFps}"));

        var limit = CurrentFpsLimit();
        TxtFpsLimitTitle.Text = (gameOpen && !string.IsNullOrWhiteSpace(_runningGameTitle)
            ? $"Travar FPS em {_runningGameTitle}"
            : "Travar FPS");
        foreach (var chip in _fpsLimitButtons)
            chip.Classes.Set("active", Equals(chip.Tag, $"limit:{limit}"));
        // 12/12: cartão próprio — botão liga/desliga e, ligado, a barra.
        BtnFpsLimitToggle.Content = limit > 0 ? "Ligado" : "Desligado";
        BtnFpsLimitToggle.Classes.Set("active", limit > 0);
        FpsLimitSliderRow.IsVisible = limit > 0;
        if (limit > 0)
        {
            _lastFpsLimit = limit;
            _suppressEvents = true;
            FpsLimitSlider.Value = Math.Clamp(limit, (int)FpsLimitSlider.Minimum, (int)FpsLimitSlider.Maximum);
            TxtFpsLimitValue.Text = $"{(int)FpsLimitSlider.Value} FPS";
            _suppressEvents = false;
        }

        // Navegação do cartão (D-pad): modos/inteligente, metas (com o inteligente) e o limite.
        _smartNavigationButtons.Clear();
        if (_smartOn)
        {
            if (_smartButton is not null) _smartNavigationButtons.Add(_smartButton);
            _smartNavigationButtons.AddRange(_smartFpsButtons);
        }
        else _smartNavigationButtons.AddRange(_tdpButtons);
    }

    private readonly List<Button> _fpsLimitButtons = new();
    private readonly List<Button> _fpsLimitNav = new();
    private readonly DispatcherTimer _fpsLimitDebounce = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private int _lastFpsLimit = 30;

    private void OnFpsLimitToggleClick(object? sender, RoutedEventArgs e) => ToggleFpsLimitCard();

    /// <summary>Liga (com o último valor, 30 da primeira vez) ou desliga o limite de FPS.</summary>
    private void ToggleFpsLimitCard()
    {
        _fpsLimitDebounce.Stop();
        SetFpsLimit(CurrentFpsLimit() > 0 ? 0 : _lastFpsLimit);
    }
    private static readonly int[] SmartTargetPresets = { 30, 40, 60, 120 };

    /// <summary>Limite que vale agora: o do jogo aberto, senão o padrão (0 = livre).</summary>
    private int CurrentFpsLimit()
    {
        try { return HandheldLauncher.Core.Services.FpsLimitStore.Shared.Effective(_runningGameId); }
        catch { return 0; }
    }

    /// <summary>0.30: limite de FPS do jogo aberto (ou o padrão, sem jogo). Vale com qualquer TDP.</summary>
    private void SetFpsLimit(int fps)
    {
        if (RunningGameChanged()) return;
        var store = HandheldLauncher.Core.Services.FpsLimitStore.Shared;
        var ok = _runningGameId is { } gameId ? store.Set(gameId, _runningGameTitle, fps) : store.SetDefault(fps);
        HandheldLauncher.App.Diagnostics.DebugLog.Write(
            $"[QS] Limite de FPS {(_runningGameId is null ? "padrão" : $"de '{_runningGameTitle}'")}: {(fps == 0 ? "livre" : fps + " FPS")}{(ok ? "" : " (não gravou no disco; vale até fechar)")}.");
        RefreshSmartFpsVisuals();
        SmartFpsLimitChanged?.Invoke(this, fps > 0);   // aplica já e mantém um limitador só (Chill)
    }

    private void SetSmartTdpTargetFps(int fps)
    {
        fps = NormalizeSmartTarget(fps);
        if (RunningGameChanged()) return;

        if (_runningGameId is { } gameId)
        {
            if (_gameTargetFps == fps) return;
            if (!HandheldLauncher.Core.Services.SmartTdp.SmartTdpTargetStore.Shared.Set(gameId, _runningGameTitle, fps))
                HandheldLauncher.App.Diagnostics.DebugLog.Write("[QS] Não consegui gravar a meta do jogo no disco; vale até o launcher fechar.");
            _gameTargetFps = fps;
            _smartTargetFps = fps;
            RefreshSmartFpsVisuals();
            HandheldLauncher.App.Diagnostics.DebugLog.Write($"[QS] Meta do TDP inteligente para '{_runningGameTitle}': {fps} FPS.");
            if (_smartOn) SyncRecipeWithSmart();
            return;
        }

        if (fps == _defaultTargetFps) return;
        try
        {
            var settings = HandheldLauncher.Core.Services.AppSettingsStore.Load();
            settings.SmartTdpTargetFps = fps;
            HandheldLauncher.Core.Services.AppSettingsStore.Save(settings);
        }
        catch (Exception ex)
        {
            HandheldLauncher.App.Diagnostics.DebugLog.Write($"[QS] Não consegui salvar a meta de FPS: {ex.Message}");
            return;
        }

        _defaultTargetFps = fps;
        _smartTargetFps = fps;
        RefreshSmartFpsVisuals();
        HandheldLauncher.App.Diagnostics.DebugLog.Write($"[QS] Meta padrão do TDP inteligente alterada para {fps} FPS.");
    }

    /// <summary>O jogo aberto volta a usar a meta padrão.</summary>
    private void ClearGameSmartTarget()
    {
        if (RunningGameChanged()) return;
        if (_runningGameId is not { } gameId || _gameTargetFps is null) return;
        HandheldLauncher.Core.Services.SmartTdp.SmartTdpTargetStore.Shared.Set(gameId, _runningGameTitle, null);
        _gameTargetFps = null;
        _smartTargetFps = _defaultTargetFps;
        RefreshSmartFpsVisuals();
        HandheldLauncher.App.Diagnostics.DebugLog.Write($"[QS] '{_runningGameTitle}' volta à meta padrão ({_defaultTargetFps} FPS).");
    }

    private void SetSmartTdp(bool on)
    {
        try
        {
            var settings = HandheldLauncher.Core.Services.AppSettingsStore.Load();
            settings.SmartTdpEnabled = on;
            HandheldLauncher.Core.Services.AppSettingsStore.Save(settings);
        }
        catch (Exception ex)
        {
            HandheldLauncher.App.Diagnostics.DebugLog.Write($"[QS] Não consegui gravar o modo inteligente: {ex.Message}");
            return;
        }

        _smartOn = on;
        HandheldLauncher.App.Diagnostics.DebugLog.Write($"[QS] TDP inteligente {(on ? "ligado" : "desligado")} pelo painel.");
        if (on) SyncRecipeWithSmart();
        if (on) EndTdpEdit(apply: false); else EndFpsEdit(apply: false);
        SelectPowerPreset(_activePreset);
        RefreshSmartFpsVisuals();
        if (!on && !_tdpEditing) TxtTdp.Text = $"{_customWatts} W";
    }

    /// <summary>
    /// 12/12 (modo inteligente integrado à receita): ligar o inteligente — ou mudar a meta — com o
    /// jogo aberto atualiza a receita dele, que passa a abrir o jogo no inteligente com essa meta.
    /// Assim a receita nunca mais desliga o inteligente que o usuário escolheu.
    /// </summary>
    private void SyncRecipeWithSmart()
    {
        if (_runningGameId is not { } gameId) return;
        try
        {
            var store = HandheldLauncher.Core.Services.Recipes.GameRecipeStore.Shared;
            if (store.Get(gameId) is not { } recipe) return;
            if (string.Equals(recipe.TdpProfile, "Auto", StringComparison.OrdinalIgnoreCase) && recipe.SmartTargetFps == _smartTargetFps) return;
            recipe.TdpProfile = "Auto";
            recipe.SmartTargetFps = _smartTargetFps;
            recipe.FanProfile = null;   // com o inteligente, a ventoinha é dele
            if (store.Save(recipe))
            {
                TxtRecipeStatus.Text = $"Receita atualizada: TDP inteligente, meta {_smartTargetFps} FPS.";
                HandheldLauncher.App.Diagnostics.DebugLog.Write($"[RECEITA] '{_runningGameTitle}': TDP inteligente (meta {_smartTargetFps}) gravado na receita.");
            }
        }
        catch (Exception ex) { HandheldLauncher.App.Diagnostics.DebugLog.Write($"[RECEITA] Não consegui atualizar a receita: {ex.Message}"); }
    }

    // v0.25.3: HUD de desempenho de volta ao QS 2.0 (Off/Resumido/Médio/Completo).
    private void BuildHudChips()
    {
        HudHost.Children.Clear();
        _hudButtons.Clear();

        var labels = new[] { "Desligado", "Mín", "Méd", "Completo" };
        var emojis = new[] { "🚫", "📉", "📊", "📈" };
        for (var i = 0; i < labels.Length; i++)
        {
            var index = i;
            var button = MakeChip(emojis[i], labels[i]);
            button.Tag = index;
            button.Click += (_, _) => { SelectHud(index); HudPresetRequested?.Invoke(this, index); };
            _hudButtons.Add(button);
            HudHost.Children.Add(button);
        }

        SelectHud(0);
    }

    public void SelectHud(int preset)
    {
        for (var i = 0; i < _hudButtons.Count; i++)
            _hudButtons[i].Classes.Set("active", i == preset);
    }

    /// <summary>Preset vindo das settings (0..3).</summary>
    public void SetHud(int preset) => SelectHud(Math.Clamp(preset, 0, Math.Max(0, _hudButtons.Count - 1)));

    public void SelectFan(string label)
    {
        for (var i = 0; i < _fanButtons.Count; i++)
            _fanButtons[i].Classes.Set("active", Equals(_fanButtons[i].Tag, label));
    }

    public void SelectColor(int index)
    {
        for (var i = 0; i < _colorButtons.Count; i++)
            _colorButtons[i].Classes.Set("active", i == index);
    }

    public void SelectMultiplier(int index)
    {
        var buttons = new[] { BtnLossless2x, BtnLossless3x, BtnLossless4x };
        for (var i = 0; i < buttons.Length; i++)
            buttons[i].Classes.Set("active", i == index);
    }

    public void SelectResolution(string wxh)
    {
        foreach (var b in _resolutionButtons)
            b.Classes.Set("active", Equals(b.Tag, wxh));
    }

    public void SetLossless(bool on)
    {
        _losslessOn = on;
        BtnLosslessToggle.Classes.Set("active", on);
        if (on) { BtnFgOff.Classes.Set("active", false); BtnFgAmd.Classes.Set("active", false); }
    }

    /// <summary>0.30: mostra o estado real da geração de quadros e dos recursos AMD.</summary>
    public void SetGraphics(HandheldLauncher.Core.Services.Graphics.GraphicsState state, bool amdAvailable, bool afmfAvailable, string status, bool fsr4Available = false,
        bool antiLagAvailable = true, bool sharpenAvailable = true, bool rsrAvailable = true, bool chillAvailable = true)
    {
        var fg = state.FrameGen;
        _losslessOn = fg == HandheldLauncher.Core.Services.Graphics.FrameGenSource.Lossless;
        BtnFgOff.Classes.Set("active", fg == HandheldLauncher.Core.Services.Graphics.FrameGenSource.Off);
        // 0.32 (15/12): com a do launcher desligada e a do jogo ligada, o botão não diz "Desligada" (o ARC
        // estava gerando quadros e o QS parecia dizer que não). Tocar nele continua sendo "nenhuma do launcher".
        BtnFgOff.Content = fg == HandheldLauncher.Core.Services.Graphics.FrameGenSource.Off && state.GameFrameGen == true ? "Do jogo" : "Desligada";
        BtnFgAmd.Classes.Set("active", fg == HandheldLauncher.Core.Services.Graphics.FrameGenSource.Amd);
        BtnLosslessToggle.Classes.Set("active", _losslessOn);
        BtnFgAmd.IsEnabled = afmfAvailable;
        foreach (var b in _amdButtons) b.IsEnabled = amdAvailable;
        BtnGfxAllOff.IsEnabled = true;   // 0.31: desliga também a geração de quadros (Lossless)
        BtnAntiLag.Classes.Set("active", state.AntiLag);
        BtnSharpen.Classes.Set("active", state.Sharpening);
        BtnRsr.Classes.Set("active", state.Rsr);
        BtnFsr4.Classes.Set("active", state.Fsr4);
        BtnUpOff.Classes.Set("active", !state.Rsr && !state.Fsr4);
        BtnFsr4.IsEnabled = amdAvailable && fsr4Available;
        // 0.30: recurso que o driver diz não suportar fica apagado (11/12: RSR "não suportado" no Legion).
        BtnAntiLag.IsEnabled = amdAvailable && antiLagAvailable;
        BtnSharpen.IsEnabled = amdAvailable && sharpenAvailable;
        BtnRsr.IsEnabled = amdAvailable && rsrAvailable;
        BtnChill.IsEnabled = amdAvailable && chillAvailable;
        BtnChill.Classes.Set("active", state.Chill);
        TxtGraphicsStatus.Text = status;
    }

    private void OnFrameGenClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag, IsEnabled: true }) return;
        var source = tag switch
        {
            "amd" => HandheldLauncher.Core.Services.Graphics.FrameGenSource.Amd,
            "lossless" => HandheldLauncher.Core.Services.Graphics.FrameGenSource.Lossless,
            _ => HandheldLauncher.Core.Services.Graphics.FrameGenSource.Off,
        };
        FrameGenRequested?.Invoke(this, source);
    }

    private void OnAmdFeatureClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag, IsEnabled: true }) AmdFeatureRequested?.Invoke(this, tag);
    }

    // ----------------------------------------------------------------- grelha

    private void BuildPowerPresets()
    {
        TdpPresetsHost.Children.Clear();
        _tdpButtons.Clear();

        foreach (var preset in QsPowerPresets.All)
        {
            var button = MakeChip(EmojiFor(preset), LabelFor(preset));
            button.Tag = preset;
            button.Click += (_, _) => OnPowerPresetClick(preset);
            _tdpButtons.Add(button);
            TdpPresetsHost.Children.Add(button);
        }

        // v0.27: TDP inteligente como mais uma opção da fila. Com o Auto ligado os perfis e o
        // slider ficam travados e aparece a escolha da meta de FPS; para voltar ao manual,
        // desliga-se o Auto.
        _smartButton = MakeChip("🧠", "Auto");
        _smartButton.Tag = SmartTag;
        _smartButton.Click += (_, _) => SetSmartTdp(!_smartOn);
        // O serviço do modo inteligente só existe no Windows.
        if (OperatingSystem.IsWindows())
        {
            _tdpButtons.Add(_smartButton);
            TdpPresetsHost.Children.Add(_smartButton);
        }
        _smartOn = OperatingSystem.IsWindows() && ReadSmartTdpSetting();

        SelectPowerPreset(PowerPreset.Normal);
        RefreshSmartFpsVisuals();
    }

    private static string EmojiFor(PowerPreset preset) => preset switch
    {
        PowerPreset.Eco => "🍃",
        PowerPreset.Normal => "🎯",
        PowerPreset.Desempenho => "🚀",
        _ => "🎚",
    };

    private static string LabelFor(PowerPreset preset) => preset switch
    {
        PowerPreset.Eco => "Eco",
        PowerPreset.Normal => "Normal",
        PowerPreset.Desempenho => "Desemp.",
        _ => "Person.",
    };

    /// <summary>12/12: ícones do QS (traço, grade 24×24) no lugar dos emojis — a chave é o emoji antigo.</summary>
    private static readonly Dictionary<string, string> QsIcons = new()
    {
        ["💾"] = "M5 3 H16 L21 8 V19 A2 2 0 0 1 19 21 H5 A2 2 0 0 1 3 19 V5 A2 2 0 0 1 5 3 Z M7 3 V8 H15 V3 M7 21 V14 H17 V21",
        ["⚡"] = "M13 2 L4 14 H11 L10 22 L19 10 H12 Z",
        ["🚫"] = "M12 3 A9 9 0 1 1 12 21 A9 9 0 1 1 12 3 Z M5.6 5.6 L18.4 18.4",
        ["📉"] = "M3 20 H21 M8 15 V20",
        ["📊"] = "M3 20 H21 M7 14 V20 M12 10 V20",
        ["📈"] = "M3 20 H21 M6 15 V20 M10 11 V20 M14 7 V20 M18 3 V20",
        ["🧠"] = "M12 3 L13.8 9.2 L20 11 L13.8 12.8 L12 19 L10.2 12.8 L4 11 L10.2 9.2 Z",
        ["🍃"] = "M5 19 C5 10 11 5 20 4 C19 13 14 19 5 19 Z M5 19 L13 11",
        ["🎯"] = "M4 17 A8 8 0 1 1 20 17 M12 13 L16 9",
        ["🚀"] = "M5 12 L12 5 L19 12 M5 19 L12 12 L19 19",
        ["🎚"] = "M4 6 H20 M4 12 H20 M4 18 H20 M9 4 V8 M15 10 V14 M7 16 V20",
        ["🖥️"] = "M4 4 H20 A2 2 0 0 1 22 6 V15 A2 2 0 0 1 20 17 H4 A2 2 0 0 1 2 15 V6 A2 2 0 0 1 4 4 Z M8 21 H16 M12 17 V21",
        ["🤖"] = "M12 10 A2 2 0 1 1 12 14 A2 2 0 1 1 12 10 Z M12 10 C12 6 13 3 16 3 C18 3 18 6 16 8 M14 12 C18 12 21 13 21 16 C21 18 18 18 16 16 M12 14 C12 18 11 21 8 21 C6 21 6 18 8 16 M10 12 C6 12 3 11 3 8 C3 6 6 6 8 8",
        ["🤫"] = "M4 9 H8 L13 5 V19 L8 15 H4 Z M17 9 L22 14 M22 9 L17 14",
        ["⚖️"] = "M3 12 C6 8 9 8 12 12 C15 16 18 16 21 12",
        ["🔥"] = "M12 3 C15 7 18 9 18 14 A6 6 0 0 1 6 14 C6 11 8 9 9 7 C10 9 11 10 12 10 C12 7 12 5 12 3 Z",
        ["✳️"] = "M12 10 A2 2 0 1 1 12 14 A2 2 0 1 1 12 10 Z",
        ["⚪"] = "M12 3 A9 9 0 1 1 12 21 A9 9 0 1 1 12 3 Z M12 3 V21",
        ["💡"] = "M12 3 C16 8 18 11 18 14 A6 6 0 0 1 6 14 C6 11 8 8 12 3 Z",
        ["⚫"] = "M12 3 A9 9 0 1 1 12 21 A9 9 0 1 1 12 3 Z M12 8 A4 4 0 1 1 12 16 A4 4 0 1 1 12 8 Z",
        ["🌙"] = "M20 14 A8 8 0 1 1 10 4 A6 6 0 0 0 20 14 Z",
    };

    private Button MakeChip(string? emoji, string label)
    {
        var stack = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Vertical,
            Spacing = 2,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        if (!string.IsNullOrEmpty(emoji))
        {
            // 12/12: ícones de traço no lugar dos emojis (seguem a cor do botão: normal e ativo).
            if (QsIcons.TryGetValue(emoji, out var data))
            {
                var path = new Avalonia.Controls.Shapes.Path
                {
                    Data = Avalonia.Media.Geometry.Parse(data),
                    Width = 18, Height = 18,
                    Stretch = Avalonia.Media.Stretch.Uniform,
                    StrokeThickness = 1.8,
                    StrokeLineCap = Avalonia.Media.PenLineCap.Round,
                    StrokeJoin = Avalonia.Media.PenLineJoin.Round,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                };
                path.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty,
                    new Avalonia.Data.Binding("Foreground") { RelativeSource = new Avalonia.Data.RelativeSource(Avalonia.Data.RelativeSourceMode.FindAncestor) { AncestorType = typeof(Button) } });
                stack.Children.Add(path);
            }
            else stack.Children.Add(new TextBlock { Text = emoji, FontSize = 16, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center });
        }
        stack.Children.Add(new TextBlock { Text = label, FontSize = 11, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center });

        return new Button
        {
            Content = stack,
            Classes = { "pill" },
            Focusable = false,
            Height = 46,
            Padding = new Avalonia.Thickness(10, 4),
        };
    }

    /// <summary>
    /// Esquece o TDP aprendido — do jogo aberto (todas as metas) ou, sem jogo aberto, de todos
    /// os jogos. Para quando o Auto ficou preso num valor alto: ele volta a procurar do zero.
    /// </summary>
    private void ResetSmartLearning()
    {
        if (RunningGameChanged()) { _resetAllArmed = false; return; } // a tela foi atualizada; o próximo toque vale
        var gameId = _runningGameId;
        if (gameId is null && !_resetAllArmed)
        {
            // Sem jogo aberto apaga o de TODOS os jogos: pede um segundo toque.
            _resetAllArmed = true;
            TxtTdpHint.Text = "Apagar o aprendizado de TODOS os jogos? Aperte Resetar de novo para confirmar.";
            return;
        }
        _resetAllArmed = false;
        int cleared;
        try { cleared = HandheldLauncher.Core.Services.SmartTdp.SmartTdpStore.Shared.Clear(gameId); }
        catch (Exception ex)
        {
            HandheldLauncher.App.Diagnostics.DebugLog.Write($"[QS] Não consegui resetar o aprendizado: {ex.Message}");
            return;
        }

        HandheldLauncher.App.Platform.GameSessionInfo.NoteLearningReset(gameId);
        var where = gameId is null ? "todos os jogos" : $"'{_runningGameTitle}'";
        _smartResetNotice = gameId is null
            ? "Aprendizado apagado de todos os jogos. Cada jogo volta a procurar o TDP do zero."
            : $"Aprendizado de {_runningGameTitle} apagado. O Auto volta a procurar o TDP agora.";
        TxtTdpHint.Text = _smartResetNotice;
        HandheldLauncher.App.Diagnostics.DebugLog.Write($"[QS] Aprendizado do TDP inteligente resetado ({where}; {cleared} valor(es)).");
    }

    // ---- Meta de FPS: ajuste pela barra (mesmo jeito do TDP personalizado) ----
    private void BeginFpsEdit()
    {
        if (!_smartOn) return;
        _fpsEditing = true;
        _fpsEditStart = _smartTargetFps;
        FpsSlider.IsEnabled = true;
        _smartTargetButton?.Classes.Set("active", true);
        TxtTdpHint.Text = $"◀ ▶ {FpsFineStep} FPS · ▲ ▼ {FpsCoarseStep} FPS · A aplica · B cancela";
    }

    private void EndFpsEdit(bool apply)
    {
        if (!_fpsEditing) return;
        _fpsEditing = false;
        _fpsDebounce.Stop();
        FpsSlider.IsEnabled = false;
        var chosen = NormalizeSmartTarget((int)Math.Round(FpsSlider.Value));
        if (apply && chosen != _smartTargetFps) SetSmartTdpTargetFps(chosen);
        else if (!apply && _fpsEditStart != _smartTargetFps) SetSmartTdpTargetFps(_fpsEditStart);
        SelectPowerPreset(_activePreset); // repõe a dica da linha
        RefreshSmartFpsVisuals();
    }

    private void AdjustFpsEdit(int delta)
    {
        var next = Math.Clamp((int)Math.Round(FpsSlider.Value) + delta, FpsMin, FpsMax);
        _suppressEvents = true;
        FpsSlider.Value = next;
        _suppressEvents = false;
        TxtFps.Text = $"{next} FPS";
    }

    /// <summary>Com o ajuste da meta aberto, o controle é só dele. true = ação consumida.</summary>
    private bool HandleFpsEdit(GamepadAction action)
    {
        switch (action)
        {
            case GamepadAction.MoveLeft: AdjustFpsEdit(-FpsFineStep); return true;
            case GamepadAction.MoveRight: AdjustFpsEdit(FpsFineStep); return true;
            case GamepadAction.MoveUp: AdjustFpsEdit(FpsCoarseStep); return true;
            case GamepadAction.MoveDown: AdjustFpsEdit(-FpsCoarseStep); return true;
            case GamepadAction.Confirm: EndFpsEdit(apply: true); RefreshFocusVisual(); return true;
            case GamepadAction.Back: EndFpsEdit(apply: false); RefreshFocusVisual(); return true;
            case GamepadAction.GlobalMenu:
            case GamepadAction.ToggleQuickSettings:
                EndFpsEdit(apply: false);
                return false; // deixa fechar o painel
            default: return true;
        }
    }

    private void BeginTdpEdit()
    {
        _presetBeforeEdit = _activePreset;
        _tdpEditing = true;
        _tdpEditStartWatts = (int)Math.Round(TdpSlider.Value);
        TdpSlider.IsEnabled = true;
        SelectPowerPreset(PowerPreset.Custom);
        TxtTdpHint.Text = $"◀ ▶ {TdpFineStep} W · ▲ ▼ {TdpCoarseStep} W · A aplica · B cancela";
    }

    private void EndTdpEdit(bool apply)
    {
        if (!_tdpEditing) return;
        _tdpEditing = false;
        TdpSlider.IsEnabled = false;
        _tdpDebounce.Stop();

        if (apply)
        {
            _customWatts = (int)Math.Round(TdpSlider.Value);
            TxtTdp.Text = $"{_customWatts} W";
            SelectPowerPreset(PowerPreset.Custom);
            TdpWattsRequested?.Invoke(this, _customWatts);
        }
        else
        {
            _suppressEvents = true;
            TdpSlider.Value = _tdpEditStartWatts;
            _suppressEvents = false;
            _customWatts = _tdpEditStartWatts;
            TxtTdp.Text = $"{_tdpEditStartWatts} W";
            SelectPowerPreset(_presetBeforeEdit);
        }
    }

    private void AdjustTdpEdit(int delta)
    {
        var next = Math.Clamp((int)Math.Round(TdpSlider.Value) + delta, _minWatts, _maxWatts);
        _suppressEvents = true;
        TdpSlider.Value = next;
        _suppressEvents = false;
        _customWatts = next;
        TxtTdp.Text = $"{next} W";
    }

    /// <summary>Com a edição do TDP aberta, o controle é só dela. true = ação consumida.</summary>
    private bool HandleTdpEdit(GamepadAction action)
    {
        switch (action)
        {
            case GamepadAction.MoveLeft: AdjustTdpEdit(-TdpFineStep); return true;
            case GamepadAction.MoveRight: AdjustTdpEdit(TdpFineStep); return true;
            case GamepadAction.MoveUp: AdjustTdpEdit(TdpCoarseStep); return true;
            case GamepadAction.MoveDown: AdjustTdpEdit(-TdpCoarseStep); return true;
            case GamepadAction.Confirm: EndTdpEdit(apply: true); RefreshFocusVisual(); return true;
            case GamepadAction.Back: EndTdpEdit(apply: false); RefreshFocusVisual(); return true;
            case GamepadAction.GlobalMenu:
            case GamepadAction.ToggleQuickSettings:
                EndTdpEdit(apply: false);
                return false; // deixa fechar o painel
            default: return true;
        }
    }

    private void OnPowerPresetClick(PowerPreset preset)
    {
        if (_smartOn) return; // o modo inteligente bloqueia ajustes manuais
        if (preset == PowerPreset.Custom) { BeginTdpEdit(); return; }
        EndTdpEdit(apply: false);

        var watts = QsPowerPresets.Resolve(preset, _minWatts, _maxWatts, _customWatts);

        _suppressEvents = true;
        TdpSlider.Value = watts;
        _suppressEvents = false;

        _customWatts = watts;
        TxtTdp.Text = $"{watts} W";
        SelectPowerPreset(preset);

        _tdpDebounce.Stop();
        TdpWattsRequested?.Invoke(this, watts);
    }

    private void BuildResolutions(IReadOnlyList<ScreenPreset> presets)
    {
        ResolutionHost.Children.Clear();
        _resolutionButtons.Clear();

        foreach (var preset in presets)
        {
            var button = MakeChip("🖥️", preset.Label);
            button.Tag = $"{preset.Width}x{preset.Height}";
            button.Click += (_, _) => ActivateResolution(button);
            _resolutionButtons.Add(button);
            ResolutionHost.Children.Add(button);
        }
    }

    /// <summary>0.30: resoluções da tela atual (refeitas a cada abertura: o dock troca a tela).</summary>
    public void SetResolutions(IReadOnlyList<ScreenPreset> presets, string? currentWxh)
    {
        var tags = presets.Select(p => $"{p.Width}x{p.Height}").ToList();
        if (!tags.SequenceEqual(_resolutionButtons.Select(b => b.Tag?.ToString() ?? "")))
            BuildResolutions(presets);
        foreach (var b in _resolutionButtons) b.Classes.Set("active", Equals(b.Tag, currentWxh));
    }

    // ---- 0.31: dica do jogo ----
    private readonly List<Button> _insightNav = new();
    private int? _insightTarget;
    private string? _insightAction;
    public event EventHandler<string>? InsightActionRequested;

    /// <summary>Dica do jogo aberto (null = sem dica ainda). Aplicar usa a meta e a primeira sugestão de gráficos.</summary>
    public void SetInsight(string? text, int? targetFps, string? action = null)
    {
        _insightTarget = targetFps;
        _insightAction = action;
        var show = !string.IsNullOrWhiteSpace(text) && _runningGameId is not null;
        TxtInsight.Text = text ?? "";
        BtnInsightApply.IsVisible = targetFps is > 0 || action is not null;
        if (show) _hiddenByFeature.Remove(14); else _hiddenByFeature.Add(14);
        InsightCard.IsVisible = show && InView(14);
    }

    private void OnInsightApplyClick(object? sender, RoutedEventArgs e) => ApplyInsight();

    /// <summary>Aplica a dica: modo inteligente com a meta da dica e o FPS travado nela (e a receita acompanha).</summary>
    private void ApplyInsight()
    {
        if (_runningGameId is null) return;
        HandheldLauncher.App.Diagnostics.DebugLog.Write($"[QS] Dica do jogo aplicada em '{_runningGameTitle}': meta {(_insightTarget?.ToString() ?? "-")}, gráficos {(_insightAction ?? "-")}.");
        if (_insightTarget is { } fps)
        {
            SetSmartTdpTargetFps(fps);
            if (!_smartOn) SetSmartTdp(true);
            SetFpsLimit(fps);
        }
        if (_insightAction is { } action) InsightActionRequested?.Invoke(this, action);
        TxtInsight.Text += " — aplicada.";
    }

    // ---- 0.31: taxa de atualização (Hz) ----
    private readonly List<Button> _refreshButtons = new();
    public event EventHandler<int>? RefreshRateRequested;

    /// <summary>Hz aceitos na resolução atual da tela em uso (do menor ao maior) e o atual.</summary>
    public void SetRefreshRates(IReadOnlyList<int> rates, int current)
    {
        var tags = rates.Select(r => r.ToString()).ToList();
        if (!tags.SequenceEqual(_refreshButtons.Select(b => b.Tag?.ToString() ?? "")))
        {
            RefreshHost.Children.Clear();
            _refreshButtons.Clear();
            foreach (var hz in rates)
            {
                var button = MakeChip(null, $"{hz} Hz");
                button.Tag = hz.ToString();
                button.Click += (_, _) => ActivateRefresh(button);
                _refreshButtons.Add(button);
                RefreshHost.Children.Add(button);
            }
        }
        foreach (var b in _refreshButtons) b.Classes.Set("active", Equals(b.Tag, current.ToString()));
        RefreshCard.IsVisible = InView(13) && rates.Count > 1;
        if (rates.Count > 1) _hiddenByFeature.Remove(13); else _hiddenByFeature.Add(13);
    }

    private void ActivateRefresh(Button button)
    {
        if (!int.TryParse(button.Tag?.ToString(), out var hz)) return;
        foreach (var other in _refreshButtons) other.Classes.Remove("active");
        button.Classes.Add("active");
        RefreshRateRequested?.Invoke(this, hz);
    }

    private void ActivateResolution(Button button)
    {
        foreach (var other in _resolutionButtons) other.Classes.Remove("active");
        button.Classes.Add("active");
        ResolutionRequested?.Invoke(this, button);
    }

    private void BuildFanChips(IReadOnlyList<string> labels)
    {
        FanHost.Children.Clear();
        _fanButtons.Clear();
        if (labels is null) return;

        foreach (var label in labels)
        {
            var button = MakeChip(FanEmoji(label), FanLabel(label));
            button.Tag = label; // handler antigo lê o nome por extenso
            button.Click += (_, _) => ActivateFan(button);
            _fanButtons.Add(button);
            FanHost.Children.Add(button);
        }
    }

    private static string FanLabel(string label) => label switch
    {
        "Automático" => "Auto",
        "Silencioso" => "Silenc",
        "Desempenho" => "Desemp",
        _ => label,
    };

    private static string FanEmoji(string label) => label switch
    {
        "Automático" => "🤖",
        "Silencioso" => "🤫",
        "Normal" => "⚖️",
        "Desempenho" => "🚀",
        "Boost" => "🔥",
        _ => "✳️",
    };

    private static string ColorEmoji(int index) => index switch
    {
        0 => "⚪",
        1 => "💡",
        2 => "⚫",
        _ => "🌙",
    };

    private void ActivateFan(Button button)
    {
        foreach (var other in _fanButtons) other.Classes.Remove("active");
        button.Classes.Add("active");
        FanRequested?.Invoke(this, button);
    }

    private void BuildColorChips(IReadOnlyList<string> labels)
    {
        ColorHost.Children.Clear();
        _colorButtons.Clear();
        if (labels is null) return;

        for (var i = 0; i < labels.Count; i++)
        {
            var button = MakeChip(ColorEmoji(i), labels[i]);
            button.Tag = i.ToString(); // handler antigo lê o índice 0..3
            button.Click += (_, _) => ActivateColor(button);
            _colorButtons.Add(button);
            ColorHost.Children.Add(button);
        }
    }

    private void ActivateColor(Button button)
    {
        foreach (var other in _colorButtons) other.Classes.Remove("active");
        button.Classes.Add("active");
        ColorRequested?.Invoke(this, button);
    }

    // ----------------------------------------------------------------- cliques

    private void OnCloseClick(object? sender, RoutedEventArgs e) { EndTdpEdit(apply: false); EndFpsEdit(apply: false); CloseRequested?.Invoke(this, EventArgs.Empty); }

    // Engrenagem do rodapé: o OverlayWindow fecha o painel e pede as
    // Configurações ao MainViewModel (mesma rota do menu global).
    private void OnSettingsClick(object? sender, RoutedEventArgs e) => SettingsRequested?.Invoke(this, EventArgs.Empty);


    private void OnLosslessMultiplierClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button clicked || clicked.Tag is not string tag || !int.TryParse(tag, out var multiplier))
            return;

        SelectMultiplier(multiplier - 2); // 2x→0, 3x→1, 4x→2
        MultiplierRequested?.Invoke(this, clicked);
    }

    private void OnPrintClick(object? sender, RoutedEventArgs e) => PrintRequested?.Invoke(this, EventArgs.Empty);

    private void OnRecordClick(object? sender, RoutedEventArgs e) => RecordRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// 18/11: o botão diz o que está acontecendo — "🎥 Gravar" normal, "⏹ Parar" vermelho enquanto
    /// grava. Antes ele ficava igual nos dois casos e nada na tela dizia que a gravação estava
    /// rodando. O tempo decorrido aparece no selo "GRAVANDO" (RecordingUx).
    /// </summary>
    public void SetRecordingVisual(bool isRecording)
    {
        if (BtnRecord is null) return;
        BtnRecord.Content = isRecording ? "■  Parar" : "●  Gravar";
        // Remove sempre antes de pôr: Classes é lista, Add repetido empilha a mesma classe e o
        // botão ficava vermelho depois de parar.
        BtnRecord.Classes.Remove("recording");
        if (isRecording) BtnRecord.Classes.Add("recording");
    }

    /// <summary>18/11: resposta do botão de print ("Enviando..." / "Capturado!"); null volta ao normal.</summary>
    public void SetPrintFeedback(string? text)
    {
        if (BtnPrint is null) return;
        BtnPrint.Content = string.IsNullOrEmpty(text) ? "Print" : text;
        BtnPrint.Classes.Remove("active");
        if (!string.IsNullOrEmpty(text)) BtnPrint.Classes.Add("active");
    }

    // ----------------------------------------------------------------- D-pad

    public void HandleGamepadAction(GamepadAction action)
    {
        if (_tdpEditing && HandleTdpEdit(action)) return;
        if (_fpsEditing && HandleFpsEdit(action)) return;

        switch (action)
        {
            case GamepadAction.MoveUp: Move(-1); break;
            case GamepadAction.MoveDown: Move(1); break;
            case GamepadAction.MoveLeft: SubMove(-1); break;
            case GamepadAction.MoveRight: SubMove(1); break;
            case GamepadAction.Confirm: Confirm(); break;
            case GamepadAction.PreviousFilter: SelectTab(_tab - 1, focusContent: true); break;
            case GamepadAction.NextFilter: SelectTab(_tab + 1, focusContent: true); break;
            case GamepadAction.Back:
                if (_subOpen) { _subOpen = false; _subIndex = 0; }
                else CloseRequested?.Invoke(this, EventArgs.Empty);
                RefreshFocusVisual();
                break;
            case GamepadAction.GlobalMenu:
            case GamepadAction.ToggleQuickSettings:
                CloseRequested?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    private void Move(int dir)
    {
        if (_subOpen) { SubMove(dir); return; }
        var order = NavOrder();
        var at = order.IndexOf(_focusGroup);
        if (at < 0) at = 0;
        _focusGroup = order[Math.Clamp(at + dir, 0, order.Count - 1)];
        RefreshFocusVisual();
    }

    private void SubMove(int dir)
    {
        // v0.25.3: TDP personalizado — com o preset "Person." ativo, ←/→ altera
        // o slider de watts sem precisar de tocar no ecrã.
        var items = ItemsFor(_focusGroup);
        if (items is null)
        {
            // sliders (Brilho): esquerda/direita ajusta de 5 em 5
            if (_focusGroup == 0 && BrightnessSlider is not null)
                BrightnessSlider.Value = Math.Clamp(BrightnessSlider.Value + (dir * 5), 0, 100);
            else if (_focusGroup == VolumeGroup)
                VolumeSlider.Value = Math.Clamp(VolumeSlider.Value + (dir * 5), 0, 100);
            return;
        }
        // Limite de FPS ligado: ←/→ mexem na barra direto (A liga/desliga).
        if (_focusGroup == FpsLimitGroup && FpsLimitSliderRow.IsVisible)
        {
            FpsLimitSlider.Value = Math.Clamp(FpsLimitSlider.Value + (dir * 5), FpsLimitSlider.Minimum, FpsLimitSlider.Maximum);
            return;
        }

        _subIndex = Math.Clamp(_subIndex + dir, 0, items.Count - 1);
        RefreshFocusVisual();
    }

    private void Confirm()
    {
        if (!_subOpen)
        {
            if (_focusGroup == _cards.Count) { CloseRequested?.Invoke(this, EventArgs.Empty); return; }
            _subOpen = true;
            _subIndex = 0;
            RefreshFocusVisual();
            return;
        }

        Activate(_focusGroup, _subIndex);
        _subOpen = false;
        RefreshFocusVisual();
    }

    private List<Button>? ItemsFor(int group) => group switch
    {
        1 => _resolutionButtons,
        2 => _colorButtons,
        3 => _fanButtons,
        4 => _smartNavigationButtons,
        5 => _hudButtons,
        6 => _losslessButtons,
        7 => _amdButtons,
        8 => _captureButtons,
        9 => _powerPlanButtons,
        10 => _recipeButtons,
        12 => _fpsLimitNav,
        13 => _refreshButtons,
        14 => _insightNav,
        _ => null, // 0 = Brilho (slider), 11 = Fechar
    };

    private void Activate(int group, int index)
    {
        switch (group)
        {
            case 1:
                if (index >= 0 && index < _resolutionButtons.Count)
                    ActivateResolution(_resolutionButtons[index]);
                break;
            case 2:
                if (index >= 0 && index < _colorButtons.Count)
                    ActivateColor(_colorButtons[index]);
                break;
            case 3:
                if (index >= 0 && index < _fanButtons.Count)
                    ActivateFan(_fanButtons[index]);
                break;
            case 4:
                if (index < 0 || index >= _smartNavigationButtons.Count) break;
                {
                    var item = _smartNavigationButtons[index];
                    if (ReferenceEquals(item, _smartButton)) SetSmartTdp(!_smartOn);
                    else if (item.Tag is PowerPreset p) OnPowerPresetClick(p);
                    else if (item.Tag is string t && t.StartsWith("meta:", StringComparison.Ordinal)) SetSmartTdpTargetFps(int.Parse(t[5..]));
                    else if (item.Tag is string l && l.StartsWith("limit:", StringComparison.Ordinal)) SetFpsLimit(int.Parse(l[6..]));
                    else item.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                break;
            case 5:
                if (index >= 0 && index < _hudButtons.Count)
                    HudPresetRequested?.Invoke(this, index);
                break;
            case 6:
                if (index >= 0 && index <= 2) OnFrameGenClick(_losslessButtons[index], new RoutedEventArgs());
                else if (index >= 3 && index < _losslessButtons.Count)
                    OnLosslessMultiplierClick(_losslessButtons[index], new RoutedEventArgs());
                break;
            case 7:
                if (index >= 0 && index < _amdButtons.Count) OnAmdFeatureClick(_amdButtons[index], new RoutedEventArgs());
                break;
            case 8:
                if (index == 0) PrintRequested?.Invoke(this, EventArgs.Empty);
                else RecordRequested?.Invoke(this, EventArgs.Empty);
                break;
            case 9:
                if (index >= 0 && index < _powerPlanButtons.Count)
                    PowerPlanRequested?.Invoke(this, _powerPlanButtons[index].Tag?.ToString() ?? string.Empty);
                break;
            case 10:
                if (index >= 0 && index < _recipeButtons.Count && Equals(_recipeButtons[index].Tag, "default"))
                    SaveDefaultRecipeRequested?.Invoke(this, EventArgs.Empty);
                else RequestSaveRecipe();
                break;
            case 12:
                ToggleFpsLimitCard();
                break;
            case 14:
                ApplyInsight();
                break;
            case 13:
                if (index >= 0 && index < _refreshButtons.Count) ActivateRefresh(_refreshButtons[index]);
                break;
        }
    }

    private void RefreshFocusVisual()
    {
        for (var i = 0; i < _cards.Count; i++)
            _cards[i].Classes.Set("focused", i == _focusGroup);

        BtnCloseMenu.Classes.Set("active", !_subOpen && _focusGroup == _cards.Count);

        // cursor (foco de navegação) dentro de um grupo
        for (var group = 0; group <= _cards.Count; group++)
        {
            var items = ItemsFor(group);
            if (items is null) continue;
            for (var i = 0; i < items.Count; i++)
                items[i].Classes.Set("cursor", _subOpen && group == _focusGroup && i == _subIndex);
        }

        // v0.25.3: manter o cartão focado visível (o QS tem mais cartões do que
        // a altura do painel — sem isto o D-pad "desaparecia" no fim da lista).
        if (_focusGroup >= 0 && _focusGroup < _cards.Count)
            _cards[_focusGroup].BringIntoView();

        if (_subOpen)
        {
            var focused = ItemsFor(_focusGroup);
            if (focused is not null && _subIndex >= 0 && _subIndex < focused.Count)
                focused[_subIndex].BringIntoView();
        }
    }
}
