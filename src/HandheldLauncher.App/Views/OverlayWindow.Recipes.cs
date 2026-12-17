using HandheldLauncher.App.Diagnostics;
using HandheldLauncher.App.Platform;
using HandheldLauncher.Core.Services;
using HandheldLauncher.Core.Services.Recipes;
using HandheldLauncher.Core.Services.SmartTdp;

namespace HandheldLauncher.App.Views;

/// <summary>
/// 0.29 — Receitas por jogo. O Quick Settings já sabe ler e mudar tudo o que uma receita mexe
/// (TDP, meta, ventoinha, tela, cor, plano de energia, HUD); aqui cada ajuste vira um
/// <see cref="IRecipeKnob"/> que usa exatamente os mesmos caminhos do QS. As regras de aplicar,
/// conferir e desfazer (com o diário no disco) ficam no <see cref="RecipeApplier"/>, no Core.
/// Tudo roda na thread da interface.
/// </summary>
public partial class OverlayWindow
{
    private RecipeApplier? _recipeApplier;
    private string _recipeGameId = "";
    private string _recipeGameTitle = "";

    private RecipeApplier Recipes => _recipeApplier ??= new RecipeApplier(BuildRecipeKnobs());

    private sealed class Knob : IRecipeKnob
    {
        private readonly Func<string?> _read;
        private readonly Func<string, bool> _write;
        public Knob(string name, Func<string?> read, Func<string, bool> write) { Name = name; _read = read; _write = write; }
        public string Name { get; }
        public string? Read() => _read();
        public bool Write(string value) => _write(value);
    }

    private IEnumerable<IRecipeKnob> BuildRecipeKnobs()
    {
        var list = new List<IRecipeKnob>
        {
            new Knob(RecipeKnobs.Tdp, ReadRecipeTdp, WriteRecipeTdp),
            new Knob(RecipeKnobs.SmartTarget,
                () => (SmartTdpTargetStore.Shared.Get(_recipeGameId) ?? AppSettingsStore.Load().SmartTdpTargetFps).ToString(),
                v => int.TryParse(v, out var fps) && SmartTdpTargetStore.Shared.Set(_recipeGameId, _recipeGameTitle, fps)),
            new Knob(RecipeKnobs.Fan, () => _currentFanMode, v => { ApplyFanMode(v); return _currentFanMode == v; }),
            new Knob(RecipeKnobs.Color, () => ColorNames[Math.Clamp(_currentColor, 0, ColorNames.Length - 1)], WriteRecipeColor),
            new Knob(RecipeKnobs.Hud, () => PerformanceHud.PresetNames[Math.Clamp(_currentHudIndex, 0, PerformanceHud.PresetNames.Length - 1)], WriteRecipeHud),
            new Knob(RecipeKnobs.Resolution, () => ReadDisplay().Res, WriteRecipeResolution),
            new Knob(RecipeKnobs.RefreshHz, () => ReadDisplay().Hz, WriteRecipeHz),
        };
        if (OperatingSystem.IsWindows())
        {
            // 0.30: recursos do driver AMD e geração de quadros (só se o driver responde).
            list.Add(new Knob(RecipeKnobs.FrameGen, ReadRecipeFrameGen, WriteRecipeFrameGen));
            list.Add(new Knob(RecipeKnobs.AmdAntiLag, () => ReadRecipeAmdFlag(AmdGraphics.Feature.AntiLag), v => WriteRecipeAmdFlag(AmdGraphics.Feature.AntiLag, v)));
            list.Add(new Knob(RecipeKnobs.AmdSharpening, () => ReadRecipeAmdFlag(AmdGraphics.Feature.Sharpening), v =>
            {
                // A nitidez não liga junto com o RSR (ele já aplica nitidez).
                if (IsOn(v) && AmdGraphics.IsEnabled(AmdGraphics.Feature.SuperResolution) == true)
                { DebugLog.Write("[RECEITA] Nitidez não ligada: o Radeon Super Resolution está ligado."); return false; }
                return WriteRecipeAmdFlag(AmdGraphics.Feature.Sharpening, v);
            }));
            list.Add(new Knob(RecipeKnobs.AmdSuperResolution, () => ReadRecipeAmdFlag(AmdGraphics.Feature.SuperResolution), v =>
            {
                // Um ampliador de imagem só: nada de RSR com o Lossless; ligar o RSR desliga a nitidez.
                // Um ampliador de imagem só; nitidez não junto. Conflito com algo que a receita não
                // desligou: recusa (nada é desligado "por fora" do diário de restauração).
                if (IsOn(v) && _lsfgIsActive) { DebugLog.Write("[RECEITA] RSR não ligado: o Lossless está ligado."); return false; }
                if (IsOn(v) && AmdGraphics.IsEnabled(AmdGraphics.Feature.FsrUpgrade) == true) { DebugLog.Write("[RECEITA] RSR não ligado: o FSR 4.1 está ligado."); return false; }
                if (IsOn(v) && AmdGraphics.IsEnabled(AmdGraphics.Feature.Sharpening) == true) { DebugLog.Write("[RECEITA] RSR não ligado: a nitidez está ligada."); return false; }
                return WriteRecipeAmdFlag(AmdGraphics.Feature.SuperResolution, v);
            }));
            list.Add(new Knob(RecipeKnobs.AmdFsr4, () => ReadRecipeAmdFlag(AmdGraphics.Feature.FsrUpgrade), v =>
            {
                // Uma ampliação só.
                if (IsOn(v) && AmdGraphics.IsEnabled(AmdGraphics.Feature.SuperResolution) == true) { DebugLog.Write("[RECEITA] FSR 4.1 não ligado: o RSR está ligado."); return false; }
                return WriteRecipeAmdFlag(AmdGraphics.Feature.FsrUpgrade, v);
            }));
            list.Add(new Knob(RecipeKnobs.AmdChill, () => ReadRecipeAmdFlag(AmdGraphics.Feature.Chill), v =>
            {
                // Um limitador de FPS só: com o limite do TDP inteligente ligado, o Chill fica desligado.
                if (string.Equals(v, "on", StringComparison.OrdinalIgnoreCase))
                    try { if (FpsLimitStore.Shared.Effective(GameSessionInfo.RunningGameId) > 0) { DebugLog.Write("[RECEITA] Chill não ligado: o limite de FPS está ligado."); return false; } } catch (Exception swallowedEx) { HandheldLauncher.App.Diagnostics.DebugLog.Swallowed(swallowedEx); }
                return WriteRecipeAmdFlag(AmdGraphics.Feature.Chill, v);
            }));
        }
        if (OperatingSystem.IsWindows())
            list.Add(new Knob(RecipeKnobs.PowerPlan,
                () => PowerPlanService.GetAvailablePlans().FirstOrDefault(p => p.IsActive)?.Name,
                v =>
                {
                    var plan = PowerPlanService.GetAvailablePlans().FirstOrDefault(p => string.Equals(p.Name, v, StringComparison.OrdinalIgnoreCase));
                    if (plan is null || !PowerPlanService.SetActivePlan(plan.Guid)) return false;
                    NewQsPanel?.SelectPowerPlan(plan.Guid);
                    return true;
                }));
        return list;
    }

    private static readonly string[] ColorNames = { "Padrão", "Vívido", "OLED", "Noturno" };

    private string? ReadRecipeTdp()
    {
        try { if (AppSettingsStore.Load().SmartTdpEnabled) return "Auto"; } catch { return null; }
        return _currentTdp;
    }

    private bool WriteRecipeTdp(string value)
    {
        var auto = string.Equals(value, "Auto", StringComparison.OrdinalIgnoreCase);
        try
        {
            var settings = AppSettingsStore.Load();
            if (settings.SmartTdpEnabled != auto)
            {
                settings.SmartTdpEnabled = auto;
                AppSettingsStore.Save(settings);
            }
        }
        catch (Exception ex) { DebugLog.Write($"[RECEITA] Não consegui gravar o modo do TDP: {ex.Message}"); return false; }
        NewQsPanel?.RefreshSmartTdp();
        return auto || ApplyTdp(value);
    }

    private bool WriteRecipeColor(string value)
    {
        var index = Array.FindIndex(ColorNames, n => string.Equals(n, value, StringComparison.OrdinalIgnoreCase));
        if (index < 0 || !_hardwareService.SetColorMode(ColorNames[index])) return false;
        SetColorButtonVisual(index);
        SaveSetting("ColorMode", index.ToString());
        _viewModel.UpdateHudColorMode(ColorNames[index]);
        NewQsPanel?.SelectColor(index);
        return true;
    }

    private bool WriteRecipeHud(string value)
    {
        var index = Array.FindIndex(PerformanceHud.PresetNames, n => string.Equals(n, value, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return false;
        _currentHudIndex = index;
        _viewModel.SetOverlayPreset(index);
        SetHudButtonVisual(index);
        NewQsPanel?.SetHud(index);
        return true;
    }

    private (string? Res, string? Hz) ReadDisplay()
    {
        try
        {
            var info = _hardwareService.GetDisplayInfo();   // "1920x1200 60Hz"
            var parts = info.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var res = parts.Length > 0 && parts[0].Contains('x') ? parts[0] : null;
            var hz = parts.Length > 1 ? parts[1].Replace("Hz", "", StringComparison.OrdinalIgnoreCase) : null;
            return (res, hz);
        }
        catch { return (null, null); }
    }

    private bool WriteRecipeResolution(string wxh)
    {
        var parts = wxh.Split('x');
        if (parts.Length != 2 || !int.TryParse(parts[0], out var w) || !int.TryParse(parts[1], out var h)) return false;
        if (!int.TryParse(ReadDisplay().Hz, out var hz)) hz = 60;
        _hardwareService.SetDisplayMode(w, h, hz);
        WaitDisplay(d => d.Res == wxh);
        NewQsPanel?.SelectResolution(wxh);
        if (OperatingSystem.IsWindows())
            Avalonia.Threading.DispatcherTimer.RunOnce(() => DisplayColorManager.ReapplyCurrent(), TimeSpan.FromMilliseconds(1500));
        Avalonia.Threading.DispatcherTimer.RunOnce(() => { UpdateScreenInfoText(); FitToScreen(); }, TimeSpan.FromMilliseconds(1200));
        return true;
    }

    /// <summary>Espera (até 1,5 s) a leitura da tela refletir a troca, para a conferência não dar falso "não conferido".</summary>
    private void WaitDisplay(Func<(string? Res, string? Hz), bool> done)
    {
        for (var i = 0; i < 10 && !done(ReadDisplay()); i++) Thread.Sleep(150);
    }

    private bool WriteRecipeHz(string value)
    {
        var (res, _) = ReadDisplay();
        var parts = (res ?? "").Split('x');
        if (parts.Length != 2 || !int.TryParse(parts[0], out var w) || !int.TryParse(parts[1], out var h)
            || !int.TryParse(value, out var hz)) return false;
        _hardwareService.SetDisplayMode(w, h, hz);
        WaitDisplay(d => d.Hz == value);   // a troca de Hz leva um instante para aparecer na leitura
        Avalonia.Threading.DispatcherTimer.RunOnce(UpdateScreenInfoText, TimeSpan.FromMilliseconds(1200));
        return true;
    }

    // ----------------------------------------------------------------- uso pelo launcher

    /// <summary>0.29: a última aplicação deixou resolução/Hz de fora por ser outra tela (dock).</summary>
    public bool LastRecipeSkippedDisplay { get; private set; }

    /// <summary>Jogo abrindo: aplica a receita dele (se houver). Devolve o relatório, ou null sem receita.</summary>
    /// <summary>0.30: jogo da receita que ficou aplicada (diário no disco), ou null.</summary>
    public string? PendingRecipeGameId() { try { return Recipes.Pending()?.GameId; } catch { return null; } }

    /// <summary>0.31: qual receita valeu na última abertura (jogo, desta tela/dock ou padrão).</summary>
    public RecipeResolver.Kind LastRecipeKind { get; private set; }

    public RecipeReport? ApplyRecipeFor(string gameId, string title, bool isApplication = false)
    {
        try
        {
            var screen = DisplayIdentity.CurrentKey();
            var (recipe, kind) = RecipeResolver.Resolve(GameRecipeStore.Shared, gameId, title, screen, isApplication);
            LastRecipeKind = kind;
            if (recipe is null) return null;
            if (kind != RecipeResolver.Kind.Game)
                DebugLog.Write($"[RECEITA] '{title}': vale a receita {(kind == RecipeResolver.Kind.Default ? "padrão (o jogo não tem receita própria)" : $"desta tela ({screen})")}.");
            _recipeGameId = gameId;
            _recipeGameTitle = title;
            if (RecipeDisplay.ShouldSkip(recipe, screen))
            {
                DebugLog.Write($"[RECEITA] '{title}': tela diferente da receita (agora {screen}, receita {recipe.DisplayKey ?? recipe.Resolution}) — resolução e Hz ficam como estão.");
                recipe = RecipeDisplay.WithoutDisplay(recipe);
                LastRecipeSkippedDisplay = true;
            }
            else LastRecipeSkippedDisplay = false;
            var (report, restoredFirst) = Recipes.Apply(recipe);
            if (restoredFirst is not null)
                DebugLog.Write($"[RECEITA] Desfeita a receita pendente de '{restoredFirst.Title}' antes: {restoredFirst.Summary()}");
            DebugLog.Write($"[RECEITA] '{title}' aplicada: {report.Summary()}");
            _ = RefreshGraphicsIfIdleAsync();   // 0.30: indicador FG do HUD e QS com o estado novo
            return report;
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[RECEITA] Erro ao aplicar a receita de '{title}': {ex.Message}");
            return null;
        }
    }

    /// <summary>Jogo fechou (ou abertura depois de queda): desfaz o que a receita mudou.</summary>
    public RecipeReport? RestoreRecipe(string reason)
    {
        try
        {
            if (Recipes.Pending() is { } pending)
            {
                _recipeGameId = pending.GameId;
                _recipeGameTitle = pending.Title;
            }
            var report = Recipes.Restore();
            if (report is not null)
            {
                DebugLog.Write($"[RECEITA] Desfeita ({reason}) a receita de '{report.Title}': {report.Summary()}");
                _ = RefreshGraphicsIfIdleAsync();
            }
            return report;
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[RECEITA] Erro ao desfazer a receita: {ex.Message}");
            return null;
        }
    }

    private static bool IsOn(string value) => string.Equals(value, "on", StringComparison.OrdinalIgnoreCase);

    private static bool? ReadAmdBool(AmdGraphics.Feature feature) =>
        OperatingSystem.IsWindows() && AmdGraphics.Available ? AmdGraphics.IsEnabled(feature) : null;

    /// <summary>"Salvar como receita": o estado de agora vira a receita do jogo (notas são mantidas).</summary>
    public GameRecipe? SaveCurrentAsRecipe(string gameId, string title)
    {
        // 0.31: jogo com receita salva em outra tela → esta vira a receita desta tela (dock).
        var screenKey = DisplayIdentity.CurrentKey();
        var saveId = RecipeResolver.SaveId(GameRecipeStore.Shared, gameId, screenKey);
        var saveTitle = saveId == gameId ? title : $"{title} (tela {screenKey})";
        LastSaveWasScreen = saveId != gameId;
        return SaveCurrentAs(saveId, saveTitle, gameId);
    }

    public bool LastSaveWasScreen { get; private set; }

    /// <summary>0.31: o estado de agora vira a receita padrão (jogos sem receita própria).</summary>
    public GameRecipe? SaveCurrentAsDefaultRecipe() => SaveCurrentAs(RecipeResolver.DefaultId, RecipeResolver.DefaultTitle, null);

    private GameRecipe? SaveCurrentAs(string recipeId, string title, string? gameId)
    {
        var existing = GameRecipeStore.Shared.Get(recipeId);
        _recipeGameId = gameId ?? recipeId;
        _recipeGameTitle = title;
        var tdp = ReadRecipeTdp();
        var (res, hz) = ReadDisplay();
        string? plan = null;
        if (OperatingSystem.IsWindows())
            try { plan = PowerPlanService.GetAvailablePlans().FirstOrDefault(p => p.IsActive)?.Name; } catch (Exception swallowedEx) { HandheldLauncher.App.Diagnostics.DebugLog.Swallowed(swallowedEx); }

        var recipe = new GameRecipe
        {
            GameId = recipeId,
            Title = title,
            Enabled = true,
            TdpProfile = tdp,
            SmartTargetFps = tdp == "Auto" ? ((gameId is null ? null : SmartTdpTargetStore.Shared.Get(gameId)) ?? AppSettingsStore.Load().SmartTdpTargetFps) : null,
            // Com o TDP inteligente quem manda na ventoinha é ele: não grava a ventoinha.
            FanProfile = tdp == "Auto" ? null : _currentFanMode,
            Resolution = res,
            RefreshHz = int.TryParse(hz, out var h) ? h : null,
            ColorMode = ColorNames[Math.Clamp(_currentColor, 0, ColorNames.Length - 1)],
            PowerPlan = plan,
            HudPreset = PerformanceHud.PresetNames[Math.Clamp(_currentHudIndex, 0, PerformanceHud.PresetNames.Length - 1)],
            DisplayKey = DisplayIdentity.CurrentKey(),
            // 0.30: geração de quadros e recursos AMD como estão agora (Lossless não entra).
            FrameGen = OperatingSystem.IsWindows() ? ReadRecipeFrameGen() : null,
            AmdAntiLag = ReadAmdBool(AmdGraphics.Feature.AntiLag),
            AmdSharpening = ReadAmdBool(AmdGraphics.Feature.Sharpening),
            AmdSuperResolution = ReadAmdBool(AmdGraphics.Feature.SuperResolution),
            AmdFsr4 = ReadAmdBool(AmdGraphics.Feature.FsrUpgrade),
            AmdChill = ReadAmdBool(AmdGraphics.Feature.Chill),
            Notes = existing?.Notes ?? "",
        };
        if (!GameRecipeStore.Shared.Save(recipe))
        {
            DebugLog.Write($"[RECEITA] Não consegui gravar a receita de '{title}' no disco.");
            return null;
        }
        DebugLog.Write($"[RECEITA] Salva para '{title}': {string.Join(", ", recipe.Settings().Select(s => $"{RecipeKnobs.Label(s.Knob)} {s.Value}"))}");
        return recipe;
    }
}
