namespace HandheldLauncher.Core.Services.SessionDiary;

/// <summary>
/// Junta as leituras de uma sessão (uma a cada poucos segundos) e devolve o resumo.
/// Sem acesso a hardware: quem lê os sensores é o launcher; aqui é só conta.
/// </summary>
public sealed class SessionAccumulator
{
    private const double MinDischargeWatts = 0.5; // abaixo disso é ruído ou bateria cheia na tomada
    private const int MaxFpsSamples = 20000;

    private readonly string _gameId;
    private readonly string _title;
    private readonly DateTime _startedUtc;

    private double _batterySeconds;
    private double _wattSeconds;
    private double _peakWatts;
    private int? _firstPercent;
    private int? _lastPercent;
    private readonly List<double> _fps = new();
    private double _tdpSeconds;
    private double _tdpWattSeconds;
    private bool _smartTdp;
    private int? _targetFps;
    private readonly SortedDictionary<int, (double Seconds, double Frames, List<double> Samples)> _fpsByTdp = new();
    private const int MaxSamplesPerTdp = 5000;
    private double _activeSeconds;

    public SessionAccumulator(string gameId, string title, DateTime startedUtc)
    {
        _gameId = gameId;
        _title = title;
        _startedUtc = startedUtc;
    }

    /// <param name="seconds">Tempo coberto por esta leitura.</param>
    /// <param name="dischargeWatts">Consumo do aparelho na bateria (positivo = descarregando).</param>
    /// <param name="tdpWatts">Limite de potência do processador em vigor, se conhecido.</param>
    public void Add(double seconds, bool onAc, double? dischargeWatts, int? batteryPercent, double? fps, int? tdpWatts,
        bool smartTdp = false, int? targetFps = null)
    {
        if (seconds <= 0 || seconds > 120) return; // relógio pulou (suspensão): não conta
        _activeSeconds += seconds;

        if (batteryPercent is >= 0 and <= 100)
        {
            _firstPercent ??= batteryPercent;
            _lastPercent = batteryPercent;
        }

        if (!onAc && dischargeWatts is { } watts && watts >= MinDischargeWatts && watts < 200)
        {
            _batterySeconds += seconds;
            _wattSeconds += watts * seconds;
            _peakWatts = Math.Max(_peakWatts, watts);
        }

        if (fps is { } f && f >= 1 && f < 1000 && !double.IsNaN(f) && _fps.Count < MaxFpsSamples) _fps.Add(f);

        if (tdpWatts is > 0 and < 200)
        {
            _tdpSeconds += seconds;
            _tdpWattSeconds += tdpWatts.Value * seconds;
        }

        if (fps is { } rate && rate >= 1 && rate < 1000 && !double.IsNaN(rate) && tdpWatts is > 0 and < 200)
        {
            if (!_fpsByTdp.TryGetValue(tdpWatts.Value, out var bucket)) bucket = (0, 0, new List<double>());
            if (bucket.Samples.Count < MaxSamplesPerTdp) bucket.Samples.Add(rate);
            _fpsByTdp[tdpWatts.Value] = (bucket.Seconds + seconds, bucket.Frames + rate * seconds, bucket.Samples);
        }

        if (smartTdp)
        {
            _smartTdp = true;
            if (targetFps is > 0) _targetFps = targetFps;
        }
    }

    private readonly Dictionary<string, double> _fgSeconds = new(), _resSeconds = new();
    private double _rsrSeconds, _sharpSeconds, _gfxSeconds;
    private string? _native;

    /// <summary>0.31: estado dos gráficos neste trecho (geração de quadros, RSR, nitidez, resolução).</summary>
    public void NoteGraphics(double seconds, string? frameGen, bool rsr, bool sharpening, string? resolution, string? nativeResolution)
    {
        if (seconds <= 0 || seconds > 600) return;
        _gfxSeconds += seconds;
        if (!string.IsNullOrEmpty(frameGen)) _fgSeconds[frameGen] = _fgSeconds.GetValueOrDefault(frameGen) + seconds;
        if (rsr) _rsrSeconds += seconds;
        if (sharpening) _sharpSeconds += seconds;
        if (!string.IsNullOrEmpty(resolution)) _resSeconds[resolution] = _resSeconds.GetValueOrDefault(resolution) + seconds;
        if (!string.IsNullOrEmpty(nativeResolution)) _native = nativeResolution;
    }

    private double _tempSeconds, _tempSum, _tempPeak;

    /// <summary>0.31: temperatura da CPU neste trecho (0 = sem leitura).</summary>
    public void NoteTemperature(double seconds, double celsius)
    {
        if (seconds <= 0 || seconds > 600 || celsius is <= 20 or > 120) return;
        _tempSeconds += seconds;
        _tempSum += celsius * seconds;
        if (celsius > _tempPeak) _tempPeak = celsius;
    }

    public SessionRecord Build(DateTime endedUtc)
    {
        double? avgFps = null, lowFps = null;
        if (_fps.Count > 0)
        {
            avgFps = Math.Round(_fps.Average(), 1);
            var sorted = _fps.OrderBy(v => v).ToList();
            var take = Math.Max(1, (int)Math.Ceiling(sorted.Count * 0.05));
            lowFps = Math.Round(sorted.Take(take).Average(), 1);
        }

        return new SessionRecord
        {
            GameId = _gameId,
            Title = _title,
            StartedUtc = _startedUtc,
            // Soma do tempo com leitura: horas de suspensão no meio não contam como jogo.
            DurationSeconds = (int)Math.Round(Math.Min(_activeSeconds, Math.Max(0, (endedUtc - _startedUtc).TotalSeconds))),
            BatterySeconds = (int)Math.Round(_batterySeconds),
            AvgBatteryWatts = _batterySeconds > 0 ? Math.Round(_wattSeconds / _batterySeconds, 1) : null,
            PeakBatteryWatts = _batterySeconds > 0 ? Math.Round(_peakWatts, 1) : null,
            BatteryStartPercent = _firstPercent,
            BatteryEndPercent = _lastPercent,
            AvgFps = avgFps,
            LowFps = lowFps,
            AvgTdpWatts = _tdpSeconds > 0 ? Math.Round(_tdpWattSeconds / _tdpSeconds, 1) : null,
            SmartTdp = _smartTdp,
            TargetFps = _targetFps,
            FrameGen = _fgSeconds.Count == 0 ? null : _fgSeconds.MaxBy(p => p.Value).Key,
            Rsr = _gfxSeconds > 0 ? _rsrSeconds >= _gfxSeconds / 2 : null,
            Sharpening = _gfxSeconds > 0 ? _sharpSeconds >= _gfxSeconds / 2 : null,
            Resolution = _resSeconds.Count == 0 ? null : _resSeconds.MaxBy(p => p.Value).Key,
            NativeResolution = _native,
            AvgCpuTempC = _tempSeconds > 0 ? Math.Round(_tempSum / _tempSeconds, 0) : null,
            PeakCpuTempC = _tempSeconds > 0 ? Math.Round(_tempPeak, 0) : null,
            FpsByTdp = _fpsByTdp.Count == 0 ? null : _fpsByTdp
                .Select(p => new TdpFpsBucket
                {
                    Watts = p.Key,
                    Seconds = (int)Math.Round(p.Value.Seconds),
                    AvgFps = Math.Round(p.Value.Frames / p.Value.Seconds, 1),
                    MedianFps = Median(p.Value.Samples),
                })
                .Where(b => b.Seconds > 0)
                .ToList(),
        };
    }

    private static double? Median(List<double> samples)
    {
        if (samples.Count == 0) return null;
        var sorted = samples.OrderBy(v => v).ToList();
        var mid = sorted.Count / 2;
        var median = sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
        return Math.Round(median, 1);
    }
}
