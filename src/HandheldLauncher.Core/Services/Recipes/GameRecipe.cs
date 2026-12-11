namespace HandheldLauncher.Core.Services.Recipes;

/// <summary>
/// 0.29 — Receita de um jogo: o que o launcher ajusta ao abrir o jogo e desfaz ao fechar.
/// Cada campo nulo quer dizer "não mexer". Só entra o que o launcher sabe aplicar e conferir;
/// o resto vai em <see cref="Notes"/> (ex.: "no jogo: sombras 2, SMAA").
/// </summary>
public sealed class GameRecipe
{
    public string GameId { get; set; } = "";
    public string Title { get; set; } = "";

    /// <summary>Desligada: fica guardada, mas não é aplicada.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>TDP: perfil como o Quick Settings grava ("Custom:20", "Equilibrado"...) ou "Auto" (TDP inteligente).</summary>
    public string? TdpProfile { get; set; }

    /// <summary>Meta de FPS do TDP inteligente (só com <see cref="TdpProfile"/> = "Auto").</summary>
    public int? SmartTargetFps { get; set; }

    /// <summary>Ventoinha: nome do perfil ("Automático", "Normal", "Desempenho", "Boost"...).</summary>
    public string? FanProfile { get; set; }

    /// <summary>Resolução da tela, ex. "1920x1200".</summary>
    public string? Resolution { get; set; }

    /// <summary>Taxa de atualização da tela em Hz.</summary>
    public int? RefreshHz { get; set; }

    /// <summary>Lossless Scaling ligado/desligado.</summary>
    public bool? LosslessEnabled { get; set; }

    /// <summary>Multiplicador de quadros do Lossless (2, 3, 4...).</summary>
    public int? LosslessMultiplier { get; set; }

    /// <summary>Modo de cor da tela ("Padrão", "Vívido", "OLED", "Noturno").</summary>
    public string? ColorMode { get; set; }

    /// <summary>Plano de energia do Windows, pelo nome que aparece no Quick Settings.</summary>
    public string? PowerPlan { get; set; }

    /// <summary>Preset do HUD ("Desligado", "Mínimo", "Completo"...).</summary>
    public string? HudPreset { get; set; }

    /// <summary>0.30: geração de quadros — "amd" (AFMF do driver) ou "desligada". Lossless não entra na receita.</summary>
    public string? FrameGen { get; set; }

    /// <summary>0.30: recursos do driver AMD (null = não mexer).</summary>
    public bool? AmdAntiLag { get; set; }
    public bool? AmdSharpening { get; set; }
    public bool? AmdSuperResolution { get; set; }
    /// <summary>0.30: FSR 4.1 pelo driver (jogos DX12 com FSR 3.1).</summary>
    public bool? AmdFsr4 { get; set; }
    public bool? AmdChill { get; set; }

    /// <summary>
    /// Tela em que a receita foi salva (maior modo da tela, ex. "1920x1200"). Em outra tela
    /// (dock com monitor) a resolução e o Hz da receita não são aplicados. Ver <see cref="RecipeDisplay"/>.
    /// </summary>
    public string? DisplayKey { get; set; }

    /// <summary>Anotações para o que o launcher não controla.</summary>
    public string Notes { get; set; } = "";

    public DateTime UpdatedUtc { get; set; }

    /// <summary>Os ajustes da receita como pares (botão → valor), na ordem em que são aplicados.</summary>
    public IReadOnlyList<(string Knob, string Value)> Settings()
    {
        var list = new List<(string, string)>();
        if (!string.IsNullOrWhiteSpace(Resolution)) list.Add((RecipeKnobs.Resolution, Resolution!));
        if (RefreshHz is { } hz) list.Add((RecipeKnobs.RefreshHz, hz.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        if (!string.IsNullOrWhiteSpace(TdpProfile)) list.Add((RecipeKnobs.Tdp, TdpProfile!));
        if (SmartTargetFps is { } fps && string.Equals(TdpProfile, "Auto", StringComparison.OrdinalIgnoreCase))
            list.Add((RecipeKnobs.SmartTarget, fps.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        if (!string.IsNullOrWhiteSpace(FanProfile)) list.Add((RecipeKnobs.Fan, FanProfile!));
        if (LosslessEnabled is { } ls) list.Add((RecipeKnobs.Lossless, ls ? "on" : "off"));
        if (LosslessMultiplier is { } mult && LosslessEnabled != false)
            list.Add((RecipeKnobs.LosslessMultiplier, mult.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        if (!string.IsNullOrWhiteSpace(ColorMode)) list.Add((RecipeKnobs.Color, ColorMode!));
        if (!string.IsNullOrWhiteSpace(PowerPlan)) list.Add((RecipeKnobs.PowerPlan, PowerPlan!));
        if (!string.IsNullOrWhiteSpace(HudPreset)) list.Add((RecipeKnobs.Hud, HudPreset!));
        // 0.30: primeiro desliga o que conflita (RSR antes da nitidez etc. não importa: a receita
        // foi salva de um estado já coerente), geração de quadros por último.
        // Recursos AMD: primeiro tudo o que desliga, depois o que liga — assim nada que conflita
        // (RSR × FSR 4.1, RSR × nitidez) fica ligado junto, nem por um instante, e cada troca
        // vai para o diário de restauração (sem desligar nada "por fora").
        var amd = new List<(string Knob, bool On)>();
        if (AmdAntiLag is { } al) amd.Add((RecipeKnobs.AmdAntiLag, al));
        if (AmdSuperResolution is { } rsr) amd.Add((RecipeKnobs.AmdSuperResolution, rsr));
        if (AmdFsr4 is { } fsr) amd.Add((RecipeKnobs.AmdFsr4, fsr));
        if (AmdSharpening is { } sh) amd.Add((RecipeKnobs.AmdSharpening, sh));
        if (AmdChill is { } ch) amd.Add((RecipeKnobs.AmdChill, ch));
        foreach (var (knob, _) in amd.Where(a => !a.On)) list.Add((knob, "off"));
        foreach (var (knob, _) in amd.Where(a => a.On)) list.Add((knob, "on"));
        if (!string.IsNullOrWhiteSpace(FrameGen)) list.Add((RecipeKnobs.FrameGen, FrameGen!));
        return list;
    }

    public bool IsEmpty => Settings().Count == 0;
}

/// <summary>Nomes estáveis dos "botões" que uma receita mexe (gravados no diário de restauração).</summary>
public static class RecipeKnobs
{
    public const string Resolution = "resolucao";
    public const string RefreshHz = "hz";
    public const string Tdp = "tdp";
    public const string SmartTarget = "meta-fps";
    public const string Fan = "ventoinha";
    public const string Lossless = "lossless";
    public const string LosslessMultiplier = "lossless-mult";
    public const string Hud = "hud";
    public const string Color = "cor";
    public const string PowerPlan = "plano-energia";
    public const string FrameGen = "geracao-quadros";
    public const string AmdAntiLag = "amd-antilag";
    public const string AmdSharpening = "amd-nitidez";
    public const string AmdSuperResolution = "amd-rsr";
    public const string AmdChill = "amd-chill";
    public const string AmdFsr4 = "amd-fsr4";

    /// <summary>0.30: valores dos botões liga/desliga e da geração de quadros em português.</summary>
    public static string ValueText(string? value) => value?.ToLowerInvariant() switch
    {
        "on" => "ligado",
        "off" => "desligado",
        "amd" => "AMD",
        _ => value ?? "",
    };

    public static string Label(string knob) => knob switch
    {
        Resolution => "Resolução",
        RefreshHz => "Taxa da tela",
        Tdp => "TDP",
        SmartTarget => "Meta de FPS",
        Fan => "Ventoinha",
        Lossless => "Lossless",
        LosslessMultiplier => "Multiplicador do Lossless",
        Hud => "HUD",
        Color => "Cor",
        PowerPlan => "Plano de energia",
        FrameGen => "Geração de quadros",
        AmdAntiLag => "Anti-Lag",
        AmdSharpening => "Nitidez",
        AmdSuperResolution => "Radeon Super Resolution",
        AmdChill => "Radeon Chill",
        AmdFsr4 => "FSR 4.1",
        _ => knob,
    };
}

/// <summary>
/// 0.29 — Receita salva no Legion aplicada com o Legion no dock (11/12: ZA salvo em 1920x1200@60
/// trocou um monitor 2560x1440@240 e a conferência falhou). Resolução e Hz só valem na tela em
/// que a receita foi salva; o resto (TDP, cor, HUD...) vale em qualquer tela.
/// </summary>
public static class RecipeDisplay
{
    /// <summary>True se a resolução/Hz da receita não devem ser aplicados na tela atual.</summary>
    public static bool ShouldSkip(GameRecipe recipe, string? currentKey)
    {
        if (string.IsNullOrWhiteSpace(recipe.Resolution) && recipe.RefreshHz is null) return false;
        if (Parse(currentKey) is not { } current) return false;   // sem saber a tela: comportamento antigo
        if (Parse(recipe.DisplayKey) is { } saved)
            return saved != current;

        // Receita antiga (sem a tela anotada): pula se a resolução não cabe na tela atual
        // ou tem outra proporção (16:10 do Legion num monitor 16:9).
        if (Parse(recipe.Resolution) is not { } res) return false;
        if (res.W > current.W || res.H > current.H) return true;
        var a = (double)res.W / res.H;
        var b = (double)current.W / current.H;
        return Math.Abs(a - b) / b > 0.02;
    }

    /// <summary>Cópia da receita sem resolução e Hz.</summary>
    public static GameRecipe WithoutDisplay(GameRecipe recipe)
    {
        var copy = System.Text.Json.JsonSerializer.Deserialize<GameRecipe>(System.Text.Json.JsonSerializer.Serialize(recipe))!;
        copy.Resolution = null;
        copy.RefreshHz = null;
        return copy;
    }

    internal static (int W, int H)? Parse(string? wxh)
    {
        if (string.IsNullOrWhiteSpace(wxh)) return null;
        var parts = wxh.Trim().Split('x', 'X');
        // Sempre (maior, menor): tela em retrato (1200x1920) conta como a mesma em paisagem.
        return parts.Length == 2 && int.TryParse(parts[0], out var w) && int.TryParse(parts[1], out var h) && w > 0 && h > 0
            ? (Math.Max(w, h), Math.Min(w, h)) : null;
    }
}
