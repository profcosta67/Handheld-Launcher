namespace HandheldLauncher.Core.Services.SessionDiary;

/// <summary>
/// 0.31 — "Dica do jogo" (o modo IA do Marcelo): cruza o diário das partidas — FPS por TDP,
/// estabilidade (FPS baixo ÷ médio) e quantas partidas já houve — e resume o melhor ponto do jogo
/// neste aparelho: a maior taxa que ele segura, com quantos watts, onde para de compensar subir o
/// TDP e se o jogo é estável. Temperatura entra quando o diário passar a registrá-la.
/// </summary>
public sealed record GameInsight(
    int? TargetFps,
    int? Watts,
    int? PlateauWatts,
    double MaxFps,
    string Stability,
    int Sessions,
    string Text)
{
    /// <summary>
    /// 0.31: sugestões de gráficos, com a ação que o QS sabe aplicar:
    /// "amd" (geração AMD), "lossless" (Lossless 2x), "sharpen" (nitidez), "rsr1080" (1080p + RSR).
    /// </summary>
    public IReadOnlyList<(string Text, string Action)> Suggestions { get; init; } = Array.Empty<(string, string)>();

    /// <summary>Primeira sugestão (é a que o Aplicar do QS usa junto com a meta).</summary>
    public string? SuggestedAction => Suggestions.Count > 0 ? Suggestions[0].Action : null;

    public static readonly int[] Targets = { 30, 40, 60, 120 };
    public const int MinSessions = 2;

    /// <summary>Null enquanto não houver dado suficiente (menos de 2 partidas com FPS medido por TDP).</summary>
    public static GameInsight? Build(IReadOnlyList<SessionRecord> sessionsOfOneGame, int deviceMaxWatts)
    {
        var measured = sessionsOfOneGame.Where(s => s.FpsByTdp is { Count: > 0 }).ToList();
        if (measured.Count < MinSessions) return null;
        var guide = EnergyGuide.Build(measured, deviceMaxWatts, Targets);
        if (guide is null || !guide.HasAnyMeasurement) return null;

        // A maior taxa que o jogo segura com o que já foi medido.
        var best = guide.Targets.Where(t => t.Kind == EnergyAdviceKind.Recommended).OrderByDescending(t => t.TargetFps).FirstOrDefault();

        // Onde para de compensar: o FPS máximo já sai com esses watts e ainda foi medido bem acima.
        int? plateau = guide.MaxFpsWatts <= guide.HighestWattsMeasured - 3 ? guide.MaxFpsWatts : null;

        // Estabilidade: FPS baixo (1%) ÷ FPS médio nas últimas partidas.
        var ratios = measured.OrderBy(s => s.StartedUtc).TakeLast(10)
            .Where(s => s.AvgFps is > 0 && s.LowFps is > 0)
            .Select(s => s.LowFps!.Value / s.AvgFps!.Value).ToList();
        var stability = ratios.Count == 0 ? "" : ratios.Average() switch
        {
            >= 0.8 => "estável",
            >= 0.65 => "algumas quedas",
            _ => "muitas quedas",
        };

        var parts = new List<string>();
        if (best is { Watts: { } w })
            parts.Add($"{best.TargetFps} FPS com ~{w} W");
        else
            parts.Add($"não segura 30 FPS — no máximo ~{guide.MaxFps:0} FPS com {guide.MaxFpsWatts} W");
        if (plateau is { } p && (best?.Watts is null || p >= best.Watts)) parts.Add($"acima de {p} W quase não ganha FPS");
        if (stability.Length > 0) parts.Add(stability);
        // Temperatura (média das últimas partidas com leitura).
        var temps = measured.OrderBy(s => s.StartedUtc).TakeLast(5).Where(s => s.AvgCpuTempC is > 0).Select(s => s.AvgCpuTempC!.Value).ToList();
        if (temps.Count > 0)
        {
            var t = temps.Average();
            parts.Add(t >= 90 ? $"esquenta muito (~{t:0} °C): baixe o TDP" : t >= 80 ? $"quente (~{t:0} °C)" : $"~{t:0} °C");
        }

        var suggestions = Suggest(measured, best?.TargetFps);
        if (suggestions.Count > 0) parts.Add("experimente: " + string.Join(", ", suggestions.Select(x => x.Text)));

        return new GameInsight(best?.TargetFps, best?.Watts, plateau, guide.MaxFps, stability, measured.Count, string.Join(" · ", parts))
        {
            Suggestions = suggestions,
        };
    }

    /// <summary>
    /// Regras simples a partir das últimas partidas: FPS base, geração de quadros usada, resolução
    /// e nitidez. A geração da AMD quase não age com o jogo abaixo de ~40 FPS (visto no Days Gone em
    /// 12/12: 28 FPS no jogo, 26 no driver); abaixo disso o Lossless é que dobra.
    /// </summary>
    private static List<(string Text, string Action)> Suggest(IReadOnlyList<SessionRecord> measured, int? bestTarget)
    {
        var recent = measured.OrderBy(s => s.StartedUtc).TakeLast(5).Where(s => s.AvgFps is > 0).ToList();
        var list = new List<(string, string)>();
        if (recent.Count == 0) return list;
        var fps = recent.Average(s => s.AvgFps!.Value);
        var fg = recent.Where(s => s.FrameGen is not null).GroupBy(s => s.FrameGen).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key ?? "off";
        var last = recent.Last();
        var wantsMore = bestTarget is null or < 60;

        if (fg == "amd" && fps < 40)
            list.Add(("Lossless 2x (a geração AMD quase não age abaixo de 40 FPS)", "lossless"));
        else if (fg == "off" && wantsMore && fps >= 40 && fps < 75)
            list.Add(($"geração AMD 2x (~{Math.Round(fps * 2):0} FPS na tela)", "amd"));
        else if (fg == "off" && wantsMore && fps >= 24 && fps < 40)
            list.Add(($"Lossless 2x (~{Math.Round(fps * 2):0} FPS na tela)", "lossless"));

        var res = Parse(last.Resolution);
        var native = Parse(last.NativeResolution);
        if (res is { } r && native is { } n)
        {
            if (r.H >= n.H && n.H > 1080 && fps < 40 && last.Rsr != true)
                list.Add(("1080p com RSR (ampliação da AMD)", "rsr1080"));
            else if (r.H < n.H && last.Rsr != true && last.Sharpening != true)
                list.Add(("ligar a Nitidez (a imagem está abaixo da resolução da tela)", "sharpen"));
        }
        return list;
    }

    private static (int W, int H)? Parse(string? wxh)
    {
        var p = (wxh ?? "").Split('x');
        return p.Length == 2 && int.TryParse(p[0], out var w) && int.TryParse(p[1], out var h) ? (Math.Max(w, h), Math.Min(w, h)) : null;
    }
}
