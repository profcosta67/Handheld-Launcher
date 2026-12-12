namespace HandheldLauncher.App.Platform;

/// <summary>v0.27: o que o vigia do jogo sabe e outros serviços precisam ler (fora da UI thread).</summary>
internal static class GameSessionInfo
{
    private static volatile int _detectedGamePid;

    /// <summary>PID do jogo com janela reconhecida; 0 enquanto o jogo ainda não apareceu.</summary>
    public static int DetectedGamePid
    {
        get => _detectedGamePid;
        set => _detectedGamePid = value;
    }

    private static int _fanTouches;

    /// <summary>Conta cada vez que a ventoinha é aplicada pelo caminho do usuário (botões, perfil de TDP).</summary>
    public static int FanTouches => Volatile.Read(ref _fanTouches);
    public static void NoteFanTouch() => Interlocked.Increment(ref _fanTouches);

    private static long _userTdpRequestTicks;

    /// <summary>Marca um pedido de TDP feito pelo usuário (perfil ou watts no Quick Settings).</summary>
    public static void NoteUserTdpRequest() => Interlocked.Exchange(ref _userTdpRequestTicks, Environment.TickCount64);

    /// <summary>Instante (TickCount64) do último pedido de TDP do usuário; 0 se nunca pediu.</summary>
    public static long UserTdpRequestTicks => Interlocked.Read(ref _userTdpRequestTicks);

    /// <summary>Há quantos segundos o usuário pediu um TDP à mão (muito grande se nunca pediu).</summary>
    public static double SecondsSinceUserTdpRequest
    {
        get
        {
            var at = Interlocked.Read(ref _userTdpRequestTicks);
            return at == 0 ? double.MaxValue : (Environment.TickCount64 - at) / 1000.0;
        }
    }

    private static int _learningResets;

    /// <summary>Conta cada "resetar aprendizado" pedido no Quick Settings.</summary>
    public static int LearningResets => Volatile.Read(ref _learningResets);
    public static void NoteLearningReset(string? gameId)
    {
        _learningResetGameId = gameId;
        Interlocked.Increment(ref _learningResets);
    }

    private static volatile string? _learningResetGameId;

    /// <summary>Jogo do último reset (null = todos os jogos).</summary>
    public static string? LearningResetGameId => _learningResetGameId;

    private static volatile int _smartTdpPossibleFps;

    /// <summary>Meta fora de alcance: FPS que o jogo consegue e que o modo inteligente está segurando; 0 se a meta vale.</summary>
    public static int SmartTdpPossibleFps
    {
        get => _smartTdpPossibleFps;
        set => _smartTdpPossibleFps = value;
    }

    private static volatile int _smartTdpWatts;

    /// <summary>Watts que o TDP inteligente está aplicando agora; 0 quando não está no comando.</summary>
    public static int SmartTdpWatts
    {
        get => _smartTdpWatts;
        set => _smartTdpWatts = value;
    }

    /// <summary>0.31: estado dos gráficos (atualizado pelo QS) para o diário.</summary>
    public sealed record GraphicsSnapshot(string FrameGen, bool Rsr, bool Sharpening, string? Resolution, string? NativeResolution);
    private static volatile GraphicsSnapshot? _graphics;
    public static GraphicsSnapshot? Graphics { get => _graphics; set => _graphics = value; }

    private static double _cpuTemp;
    /// <summary>0.31: última temperatura da CPU lida (°C; 0 = sem leitura).</summary>
    public static double CpuTemperatureC { get => Volatile.Read(ref _cpuTemp); set => Volatile.Write(ref _cpuTemp, value); }

    private static volatile string? _runningGameId;

    /// <summary>0.30: id do jogo aberto (biblioteca); null sem jogo.</summary>
    public static string? RunningGameId { get => _runningGameId; set => _runningGameId = value; }

    private static volatile int _fpsLimitApplied;

    /// <summary>0.30: limite de FPS aplicado agora no jogo (0 = livre).</summary>
    public static int FpsLimitApplied { get => _fpsLimitApplied; set => _fpsLimitApplied = value; }

    private static volatile string? _fpsLimitNote;

    /// <summary>0.30: aviso do limite de FPS para o painel (ex.: falta o RTSS); null se nada.</summary>
    public static string? FpsLimitNote { get => _fpsLimitNote; set => _fpsLimitNote = value; }
}
