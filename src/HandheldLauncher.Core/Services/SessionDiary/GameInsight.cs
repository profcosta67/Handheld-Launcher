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

        return new GameInsight(best?.TargetFps, best?.Watts, plateau, guide.MaxFps, stability, measured.Count, string.Join(" · ", parts));
    }
}
