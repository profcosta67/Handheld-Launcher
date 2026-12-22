namespace HandheldLauncher.Core.Services.SmartTdp;

/// <summary>
/// 0.32 (22/12): decide se o valor em que o TDP inteligente se acomodou pode ser gravado como
/// "o que o jogo precisa". Pokémon Z-A: 28 minutos abaixo da meta com 33–35 W e, numa cena leve,
/// o controle desceu até 9 W segurando 30 FPS e gravou 9 W; a sessão seguinte começaria sem
/// potência. O controle em si não muda (na cena leve 9 W está certo): só o que se guarda.
/// </summary>
public sealed class SmartTdpLearning
{
    /// <summary>Leituras (uma a cada ~2 s) abaixo da meta que provam cena mais pesada: ~1 minuto.</summary>
    public const int HeavySamplesToBlock = 30;
    /// <summary>Só conta como prova o que foi medido com pelo menos esta folga sobre o valor candidato.</summary>
    public const int HeavyMarginWatts = 3;
    /// <summary>E pelo menos esta parte de todas as leituras: quedas soltas numa sessão de horas não contam.</summary>
    public const double HeavyShareToBlock = 0.05;
    /// <summary>Até aqui é carregamento, ou pausa/replay travado na metade da meta: não é falta de potência.</summary>
    public const double PauseRatio = 0.56;
    /// <summary>Uma sessão inteira em cena leve só baixa o valor antigo aos poucos.</summary>
    public const int MaxDropPerSessionWatts = 3;

    private readonly int _target;
    private readonly int? _learnedBefore;
    private readonly Dictionary<int, int> _belowByWatts = new();
    private int _samples;

    /// <param name="learnedBefore">Valor que já estava gravado para esta meta quando a sessão começou.</param>
    public SmartTdpLearning(int targetFps, int? learnedBefore)
    {
        _target = targetFps;
        _learnedBefore = learnedBefore is > 0 ? learnedBefore : null;
    }

    /// <summary>Anota uma leitura de FPS e os watts em que ela foi medida.</summary>
    public void Note(int watts, double fps)
    {
        if (double.IsNaN(fps) || fps <= 0) return;
        _samples++;
        if (fps < _target * PauseRatio || fps >= _target * SmartTdpController.BelowRatio) return;
        if (_target > 35 && Math.Abs(fps - 30) <= 1.5) return; // cena travada em 30 pelo próprio jogo
        _belowByWatts[watts] = _belowByWatts.GetValueOrDefault(watts) + 1;
    }

    /// <summary>
    /// A cena leve veio antes da pesada: o que já foi gravado deixou de servir? Devolve true e o valor
    /// a repor (o de antes da sessão, se ele ainda serve; null = apagar).
    /// </summary>
    public bool ShouldUndo(int savedWatts, out int? restore)
    {
        restore = null;
        if (savedWatts <= 0 || ValueToStore(savedWatts) is not null) return false;
        if (_learnedBefore is { } old && old != savedWatts && ValueToStore(old) is not null) restore = old;
        return true;
    }

    /// <summary>Valor a gravar, ou null quando esta sessão já mostrou que o candidato é de cena leve.</summary>
    public int? ValueToStore(int settledWatts)
    {
        var heavy = _belowByWatts.Where(p => p.Key >= settledWatts + HeavyMarginWatts).Sum(p => p.Value);
        if (heavy >= HeavySamplesToBlock && heavy >= _samples * HeavyShareToBlock) return null;
        return _learnedBefore is { } old ? Math.Max(settledWatts, old - MaxDropPerSessionWatts) : settledWatts;
    }
}
