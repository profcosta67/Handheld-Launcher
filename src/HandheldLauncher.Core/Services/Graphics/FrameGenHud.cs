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

    /// <summary>
    /// 0.32 (ARC Raiders, 15/12): geração de quadros do próprio jogo (FSR/DLSS/XeSS FG). Aqui é o
    /// contrário do AMD/Lossless: o jogo apresenta os quadros gerados pela própria cadeia de troca,
    /// então o FPS medido já é o de SAÍDA. O base é estimado (metade — essas técnicas geram um
    /// quadro por quadro real) e vem marcado com "~".
    /// </summary>
    public static Line DescribeGame(double? measuredFps)
    {
        if (measuredFps is not { } o || o < 2) return new Line("Jogo ON", false);
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        return new Line($"Jogo ~{Math.Round(o / 2).ToString("0", inv)}→{Math.Round(o).ToString("0", inv)}", false);
    }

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
