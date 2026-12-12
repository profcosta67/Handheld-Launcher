namespace HandheldLauncher.Core.Services.Graphics;

/// <summary>
/// 0.30 — Texto do indicador de geração de quadros no HUD ("FG AMD 30→60").
/// O FPS base é sempre o do jogo (RTSS/ETW contam só os quadros do próprio jogo).
/// O FPS de saída:
/// <list type="bullet">
/// <item>Lossless: medido — quadros que o processo do Lossless entrega (ETW). Se ele não está
/// gerando (saída ≈ base), o HUD diz isso em vez de fingir que está ligado.</item>
/// <item>AMD: o driver só informa o FPS em tela cheia exclusiva; quando não informa (ou informa
/// só o base), mostra a estimativa "~2x" marcada com "~" — o AFMF gera um quadro por quadro real.</item>
/// </list>
/// </summary>
public static class FrameGenHud
{
    /// <summary>Saída acima disto (× base) conta como "gerando quadros".</summary>
    public const double GeneratingRatio = 1.25;

    public sealed record Line(string Text, bool Warning);

    public static Line? Describe(FrameGenSource source, double? baseFps, double? outputFps) =>
        Describe(source, baseFps, outputFps, outputMeasured: source == FrameGenSource.Lossless && outputFps is not null);

    /// <param name="outputMeasured">A saída foi contada de verdade (Lossless pelo ETW; AMD pelos quadros
    /// que o driver marca como gerados). Só assim "sem gerar" vira aviso.</param>
    public static Line? Describe(FrameGenSource source, double? baseFps, double? outputFps, bool outputMeasured)
    {
        if (source == FrameGenSource.Off) return null;
        var name = source == FrameGenSource.Amd ? "AMD" : "LS";
        if (baseFps is not { } b || b < 1) return new Line($"{name} ON", false);

        var bs = Math.Round(b).ToString("0", System.Globalization.CultureInfo.InvariantCulture);
        if (outputFps is { } o && o >= b * GeneratingRatio)
            return new Line($"{name} {bs}→{Math.Round(o).ToString("0", System.Globalization.CultureInfo.InvariantCulture)}", false);

        if (outputMeasured) return new Line($"{name} sem gerar ({bs})", true);
        if (source == FrameGenSource.Lossless) return new Line($"{name} ON {bs}→?", false);

        return new Line($"{name} {bs}→~{Math.Round(b * 2).ToString("0", System.Globalization.CultureInfo.InvariantCulture)}", false);
    }
}
