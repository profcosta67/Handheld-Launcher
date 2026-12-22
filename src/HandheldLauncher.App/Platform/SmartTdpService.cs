using System.Runtime.InteropServices;
using Avalonia.Threading;
using HandheldLauncher.App.Diagnostics;
using HandheldLauncher.App.ViewModels;
using HandheldLauncher.Core.Models;
using HandheldLauncher.Core.Services;
using HandheldLauncher.Core.Services.SmartTdp;

namespace HandheldLauncher.App.Platform;

/// <summary>
/// v0.27 — TDP inteligente. Com um jogo aberto, lê o FPS medido pelo RTSS e
/// ajusta os watts sozinho para manter a meta sem gastar bateria à toa; o
/// valor em que o jogo estabiliza é lembrado e aplicado na próxima vez.
///
/// Regras de convivência:
/// - Desligado por padrão (Configurações → Geral).
/// - Não grava o TDP nas configurações: ao fechar o jogo, volta o modo que o
///   usuário tinha escolhido.
/// - Se o usuário trocar o TDP à mão durante o jogo, o modo inteligente sai
///   da frente até o jogo fechar.
/// - Só usa leituras do jogo em primeiro plano (com o Quick Settings ou outra
///   janela na frente, espera).
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed class SmartTdpService : IDisposable
{
    private const int TickSeconds = 2;
    private const double WarmupSeconds = 15;
    private const double MidGameWarmupSeconds = 4;
    private const int MinFloorWatts = 8;
    // Sem valor aprendido, o modo inteligente parte de pelo menos isto (ou do perfil do
    // usuário, se for maior) e ajusta a partir daí. Partir de um Eco de 8 W deixava o jogo
    // travado por um bom tempo até a subida começar (testes de 14/11).
    private const int StartFloorWatts = 20;
    // Ao voltar do Quick Settings, dá uma margem curta (desfeita em ~8 s se a meta se
    // mantiver) para o jogo não engasgar enquanto volta a rodar.
    private const int ResumeBoostWatts = 6;
    private const double ResumeBoostNoFramesSeconds = 15;
    private const double ReassertSeconds = 60;
    private const double UserRequestGraceSeconds = 20;
    private const double FanDownAfterSeconds = 60;
    private const double StatusLogSeconds = 10;

    /// <summary>
    /// Ligação com a ventoinha (preenchida pelo Quick Settings, roda na UI thread):
    /// nome da curva a aplicar, ou null para devolver a curva escolhida pelo usuário.
    /// </summary>
    public static Action<string?>? FanApplier { get; set; }

    private readonly MainViewModel _viewModel;
    private readonly RtssSharedMemory _rtss = new();
    private readonly WindowsHardwareService _hardware = new();
    private readonly SmartTdpStore _store = SmartTdpStore.Shared;
    private int _learningResets = GameSessionInfo.LearningResets;
    private readonly Thread _thread;
    private volatile bool _stop;
    private readonly object _gate = new();

    private AppSettings _settings = new();
    // Começa "vencido" para ler as configurações já no 1º ciclo. (Na beta.57 isto era
    // int.MaxValue: o ++ estourava para negativo e as configurações nunca eram lidas —
    // por isso o modo inteligente não fez nada no primeiro teste.)
    private int _settingsAge = 1000;

    private Session? _session;
    private bool? _lastEnabled;

    // Último valor do modo inteligente neste jogo, enquanto ele continuar aberto. Desligar e
    // religar o Auto no meio do jogo retoma daqui em vez de recomeçar do perfil manual
    // (na beta.58 recomeçava dos 8 W do Eco e demorava a subir).
    private (string GameId, int Watts, string UserMode)? _resume;
    private bool _offWithGame;
    // O que esta partida já mostrou, por meta. Fica até o jogo fechar: desligar e religar o Auto ou
    // trocar a meta não apaga a prova de que faltou FPS.
    private readonly Dictionary<int, SmartTdpLearning> _learnings = new();
    private string? _learningsGame;
    private const double LearningWarmupSeconds = 60; // compilação de shaders e carregamento não são prova

    private SmartTdpLearning LearningFor(string gameId, int target, int? learnedBefore)
    {
        if (_learningsGame != gameId) { _learnings.Clear(); _learningsGame = gameId; }
        if (!_learnings.TryGetValue(target, out var learning))
            _learnings[target] = learning = new SmartTdpLearning(target, learnedBefore);
        return learning;
    }

    private sealed class Session
    {
        public required string GameId;
        public required string Title;
        public required string UserMode;
        public string UserModeAtStart = "";
        public bool OffSeen;
        public bool MidGame; // ligado com o jogo já rodando: sem a espera de abertura
        public DateTime ControlStartedUtc = DateTime.UtcNow;
        public ISmartTdpController? Controller;
        public bool Applied;
        public bool Suspended;
        public int SavedWatts;
        public SmartTdpLearning Learning = null!; // o que pode ser gravado (cena leve não vira "o jogo precisa de 9 W")
        public int LearnBlockedWatts;             // já avisado no log
        public int Failures;
        public bool LoggedNoFrames;
        public bool Away;
        public int Min;
        public int Max;
        public int StartWatts;
        public int TargetFps;
        public bool StartLearned;
        public bool StartResumed;
        public string UserFan = "";
        public string? FanMode;      // curva posta pelo modo inteligente (null = ainda não mexeu)
        public int FanTouches;
        public bool FanOff;          // o usuário escolheu uma curva à mão: não mexemos mais
        public DateTime? FanLowerSince;
        public DateTime LastStatusLog = DateTime.MinValue;
        public double LastFps = double.NaN;
        public readonly double[] Recent = new double[3];
        public int RecentCount;
        public DateTime ResumedUtc;
        public int UnreachableNoticedFor; // meta para a qual o aviso já foi mostrado
        public bool UserTookOver; // o usuário escolheu um perfil ao desligar o Auto: nada a repor
        public long LastOnTicks = Environment.TickCount64; // último ciclo em que o Auto estava ligado
        public long? OffSinceTicks;
        public int AltPid;
        public int AltRejectedPid;
        public bool OwnMeasured;
        public DateTime LastAssertUtc = DateTime.UtcNow;
        // 22/11: limite de FPS na meta (RTSS, perfil do executável do jogo)
        public string? LimitExe;
        public int LimitPrevious;
        public bool LimitProfileCreated;
        public DateTime? LimitWrittenUtc;
        public int LimitApplied;
        public bool LimitFailed;
        public bool LimitRestoreFailed;   // devolução falhou: não tenta a cada 2 s (fica para o fim do jogo / próxima abertura)
    }

    public SmartTdpService(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        _thread = new Thread(Run) { IsBackground = true, Name = "SmartTdp" };
        _thread.Start();
    }

    private void Run()
    {
        HandheldLauncher.App.Diagnostics.ThreadNames.RegisterCurrent("TDP inteligente");
        Thread.Sleep(TimeSpan.FromSeconds(8));
        // 0.30: limites que ficaram são devolvidos pelo FpsCapService (dono do limite de FPS agora).
        while (!_stop)
        {
            try { lock (_gate) { if (!_stop) Tick(); } }
            catch (Exception ex) { DebugLog.Write($"[TDP-AUTO] Erro no ciclo: {ex.GetType().Name}: {ex.Message}"); }
            Thread.Sleep(TimeSpan.FromSeconds(TickSeconds));
        }
    }

    private void Tick()
    {
        using var __meter = HandheldLauncher.Core.Services.Power.ActivityMeter.Measure("TDP inteligente");
        var tickStart = Environment.TickCount64; // antes de ler as configurações

        // O pedido de "resetar aprendizado" é consumido aqui, com ou sem sessão: só vale para a
        // sessão que já existia neste ciclo e para o jogo pedido (ou todos).
        var resets = GameSessionInfo.LearningResets;
        var resetPending = resets != _learningResets;
        _learningResets = resets;
        var resetGameId = GameSessionInfo.LearningResetGameId;
        var sessionBeforeTick = _session;
        if (resetPending && (resetGameId is null || resetGameId == _learningsGame)) _learnings.Clear();
        // Com sessão aberta as configurações são relidas a cada ciclo: uma troca de TDP feita
        // no Quick Settings tem de ser vista antes de qualquer gravação nossa (revisão 14/11).
        if (_session is not null || ++_settingsAge >= 3)
        {
            _settings = AppSettingsStore.Load();
            _settingsAge = 0;
        }

        if (_settings.SmartTdpEnabled != _lastEnabled)
        {
            _lastEnabled = _settings.SmartTdpEnabled;
            DebugLog.Write($"[TDP-AUTO] Modo inteligente {(_lastEnabled == true ? "LIGADO" : "desligado")} (meta padrão {DefaultTargetFps} FPS).");
        }

        var game = _viewModel.RunningGame;
        if (!_settings.SmartTdpEnabled || game is null)
        {
            // Desligado pelo Quick Settings ao escolher um perfil: o painel grava o "desligado"
            // antes de aplicar/gravar o perfil novo. Espera um ciclo e devolve o TDP que estiver
            // gravado nessa altura — nunca o do início da sessão por cima da escolha nova.
            if (!_settings.SmartTdpEnabled && game is not null && _session is { Suspended: false } live && (live.Applied || live.FanMode is not null))
            {
                if (!live.OffSeen) { live.OffSeen = true; return; }
                live.UserMode = string.IsNullOrWhiteSpace(_settings.TdpMode) ? live.UserMode : _settings.TdpMode;
                // O usuário acabou de escolher um perfil no painel: esse pedido está sendo aplicado
                // (ou já foi) e é ele que vale. Repor o perfil antigo aqui atropelava a escolha
                // (log de 16/11: pediu 15 W e ficou em 35 W).
                // Só conta um pedido feito depois que o Auto foi desligado (com ele ligado o painel
                // bloqueia os perfis; um pedido anterior não é "assumir").
                live.OffSinceTicks ??= tickStart;
                if (UserAskedSince(live)) live.UserTookOver = true;
            }

            if (game is null) { _resume = null; _learnings.Clear(); }
            _offWithGame = game is not null;
            EndSession(_settings.SmartTdpEnabled ? "jogo fechado" : "modo desligado");
            return;
        }

        if (_session is not null) { _session.OffSeen = false; _session.OffSinceTicks = null; _session.LastOnTicks = tickStart; } // ligado de novo: a próxima saída volta a esperar um ciclo

        if (_session is null || _session.GameId != game.Id)
        {
            EndSession("outro jogo");
            _settings = AppSettingsStore.Load();
            var userMode = string.IsNullOrWhiteSpace(_settings.TdpMode) ? "Normal" : _settings.TdpMode;
            var limits = DeviceTdpLimits.Current();
            var min = Math.Min(Math.Max(limits.SplMin, MinFloorWatts), limits.SplMax);
            var max = limits.SplMax;
            var target = TargetFor(game.Id);
            var learned = _store.Get(game.Id, target);
            int? resumed = learned is null && _resume is { } r && r.GameId == game.Id ? r.Watts : null;
            var userWatts = TdpProfiles.WattsFor(userMode) ?? TdpProfiles.DefaultCustomWatts;
            // Um perfil manual de 20 W ou mais é a informação mais recente que temos (o usuário
            // acabou de ver o jogo rodar com ele): parte dali, não do valor antigo da sessão.
            if (resumed is not null && userWatts >= StartFloorWatts && _resume is { } prev && prev.UserMode != userMode) resumed = null;
            // v0.31: sem valor aprendido para esta meta, o diário de sessões dá o ponto de partida
            // (menor TDP em que o jogo já segurou a taxa). É só o começo: o controle confere e ajusta.
            int? fromDiary = learned is null && resumed is null ? DiaryStartWatts(game.Id, target, max) : null;
            // O diário só sobe o ponto de partida (jogo pesado começa perto do que precisa); nunca
            // fica abaixo dos 20 W de sempre, para o carregamento não travar. Sobrar custa pouco:
            // a descida rápida tira o excesso em menos de um minuto.
            var start = Math.Clamp(learned?.Watts ?? resumed ?? Math.Max(fromDiary ?? 0, Math.Max(userWatts, StartFloorWatts)), min, max);

            _session = new Session
            {
                GameId = game.Id,
                Title = game.Title,
                UserMode = userMode,
                UserModeAtStart = userMode,
                MidGame = _offWithGame, // o Auto foi ligado com este jogo já aberto
                Min = min,
                Max = max,
                StartWatts = start,
                TargetFps = target,
                StartLearned = learned is not null,
                StartResumed = resumed is not null,
                UserFan = _settings.FanMode ?? "",
                FanTouches = GameSessionInfo.FanTouches,
                SavedWatts = learned?.Watts ?? 0,
                Learning = LearningFor(game.Id, target, learned?.Watts),
            };
            var origin = learned is not null ? "aprendido antes" : resumed is not null ? "retomado desta sessão de jogo"
                : fromDiary is { } d && d > Math.Max(userWatts, StartFloorWatts) ? "do diário de sessões, conferindo" : "ponto de partida, aprendendo";
            DebugLog.Write($"[TDP-AUTO] Sessão iniciada: '{game.Title}', meta {target} FPS{(SmartTdpTargetStore.Shared.Get(game.Id) is null ? " (padrão)" : " (deste jogo)")}, janela {min}–{max} W, TDP do usuário = {userMode}, início em {start} W ({origin}), controle {(string.Equals(_settings.SmartTdpEngine, "v1", StringComparison.OrdinalIgnoreCase) ? "v1" : "v2")}.");

            // 22/11: medição própria de FPS (ETW) — vale quando o RTSS não mede o jogo.
            if (_settings.OwnFpsMeter) EtwFrameCounter.Shared.Acquire("tdp");

            // Aplica já, sem esperar o jogo aparecer: o carregamento não fica preso no perfil
            // baixo do usuário e o painel/HUD mostram na hora que o modo inteligente assumiu.
            if (Apply(_session, start, "início")) UpdateFan(_session, start, DateTime.UtcNow);
        }

        var s = _session;

        // "Resetar aprendizado" no Quick Settings: os valores já foram apagados; a sessão em
        // curso recomeça a procurar a partir dos watts atuais, como se nunca tivesse aprendido.
        if (resetPending && ReferenceEquals(s, sessionBeforeTick) && (resetGameId is null || resetGameId == s.GameId))
        {
            var from = s.Controller?.BaselineWatts ?? s.StartWatts;
            s.StartWatts = from;
            s.StartLearned = false;
            s.StartResumed = false;
            s.SavedWatts = 0;
            s.Learning = LearningFor(s.GameId, s.TargetFps, null);
            s.LearnBlockedWatts = 0;
            s.RecentCount = 0;
            if (s.Controller is not null)
            {
                s.Controller = NewController(s.TargetFps, s.Min, s.Max, from, startIsLearned: false, midGame: true);
                GameSessionInfo.SmartTdpPossibleFps = 0;
                s.ControlStartedUtc = DateTime.UtcNow;
                s.MidGame = true; // o jogo já está rodando: espera curta
            }
            if (s.Applied && !s.Suspended) Apply(s, from, "aprendizado resetado");
            DebugLog.Write($"[TDP-AUTO] Aprendizado resetado pelo usuário; {(s.Suspended ? "sessão pausada (TDP manual)" : $"recomeça a procurar a partir de {from} W")}.");
        }

        var sessionTarget = TargetFor(s.GameId);
        if (s.TargetFps != sessionTarget)
        {
            // Meta trocada no Quick Settings com o jogo aberto: recomeça o controle com a meta
            // nova, partindo do valor aprendido para ela (se houver) ou dos watts atuais.
            var previousTarget = s.TargetFps;
            s.TargetFps = sessionTarget;
            var learnedForTarget = _store.Get(s.GameId, sessionTarget);
            var current = s.Controller?.BaselineWatts ?? s.StartWatts;
            // Meta mais alta sem nada aprendido: parte de pelo menos 20 W, como no início do
            // jogo (o valor de uma meta baixa pode estar muito abaixo do que a nova pede).
            var from = learnedForTarget is not null
                ? Math.Clamp(learnedForTarget.Watts, s.Min, s.Max)
                : sessionTarget > previousTarget
                    ? Math.Clamp(Math.Max(current, StartFloorWatts), s.Min, s.Max)
                    : current;
            s.StartWatts = from;
            s.StartLearned = learnedForTarget is not null;
            s.StartResumed = false;
            s.SavedWatts = learnedForTarget?.Watts ?? 0; // o que havia antes valia para a meta antiga
            s.Learning = LearningFor(s.GameId, sessionTarget, learnedForTarget?.Watts);
            s.LearnBlockedWatts = 0;
            s.MidGame = true; // o jogo já está rodando: espera curta
            s.RecentCount = 0;
            if (s.Controller is not null)
            {
                s.Controller = NewController(sessionTarget, s.Min, s.Max, from, startIsLearned: s.StartLearned, midGame: true);
                GameSessionInfo.SmartTdpPossibleFps = 0;
                s.ControlStartedUtc = DateTime.UtcNow;
            }
            DebugLog.Write($"[TDP-AUTO] Meta alterada durante a sessão: {previousTarget} → {sessionTarget} FPS; recomeça em {from} W ({(s.StartLearned ? "aprendido para esta meta" : "watts atuais")}).");
            if (s.Applied && !s.Suspended) Apply(s, from, "meta alterada");
        }
        if (s.Suspended) return;

        var currentUserMode = string.IsNullOrWhiteSpace(_settings.TdpMode) ? "Normal" : _settings.TdpMode;
        if (currentUserMode != s.UserMode)
        {
            s.Suspended = true;
            GameSessionInfo.SmartTdpPossibleFps = 0;
            GameSessionInfo.SmartTdpWatts = 0;
            // Garante que o que está no hardware é a escolha do usuário, não o nosso último valor.
            var ok = !s.Applied || _hardware.SetTdpMode(currentUserMode);
            Dispatcher.UIThread.Post(() => _viewModel.UpdateHudTdpStatus(currentUserMode));
            DebugLog.Write($"[TDP-AUTO] TDP trocado à mão ({s.UserMode} → {currentUserMode}); modo inteligente pausado até o jogo fechar (escolha do usuário {(ok ? "mantida" : "NÃO reaplicada")}).");
            RestoreFpsLimit(s, null, "modo inteligente pausado");   // o limite faz parte do Auto
            return;
        }

        if (!s.FanOff && (GameSessionInfo.FanTouches != s.FanTouches || !string.Equals(_settings.FanMode ?? "", s.UserFan, StringComparison.Ordinal)))
        {
            s.FanOff = true;
            s.FanMode = null; // a curva agora é a que o usuário escolheu; nada a devolver
            DebugLog.Write($"[TDP-AUTO] Ventoinha trocada à mão ({s.UserFan} → {_settings.FanMode}); o modo inteligente deixa a ventoinha com o usuário até o jogo fechar.");
        }

        var gamePid = GameSessionInfo.DetectedGamePid;
        if (gamePid == 0) return; // a janela do jogo ainda não apareceu (lançador da loja, abertura)

        var foregroundPid = GetForegroundProcessId();
        if (foregroundPid != gamePid)
        {
            // Jogos com mais de um processo (lançador próprio, anti-cheat): a janela detectada
            // pode não ser a que desenha. Se o RTSS não mede o processo detectado mas mede o
            // que está na frente (e não é o próprio launcher), é por ele que se controla.
            // Só vale se o processo detectado NUNCA foi medido nesta sessão (senão é só o jogo
            // minimizado com outro programa na frente) e se o da frente é do mesmo jogo (mesma
            // pasta do executável). Um navegador ou a loja na frente nunca comanda o TDP.
            var measured = false;
            if (!s.OwnMeasured && foregroundPid != 0 && foregroundPid != Environment.ProcessId)
            {
                var own = ReadFrames(gamePid);
                var front = ReadFrames(foregroundPid);
                if (own is { } o && o.ProcessId == gamePid) s.OwnMeasured = true;
                else if (front is { } fr && fr.ProcessId == foregroundPid)
                {
                    if (s.AltPid != foregroundPid && s.AltRejectedPid != foregroundPid)
                    {
                        if (SameGameFolder(gamePid, foregroundPid))
                        {
                            s.AltPid = foregroundPid;
                            DebugLog.Write($"[TDP-AUTO] O processo detectado ({gamePid}) não é medido pelo RTSS; controlando pelo processo do jogo em primeiro plano ({foregroundPid}).");
                        }
                        else s.AltRejectedPid = foregroundPid;
                    }
                    measured = s.AltPid == foregroundPid;
                }
            }

            if (!measured)
            {
                if (!s.Away) DebugLog.Write($"[TDP-AUTO] Jogo fora do primeiro plano (pid {foregroundPid} na frente, jogo {gamePid}); controle em espera.");
                s.RecentCount = 0;
                s.Away = true; // Quick Settings, launcher ou outra janela na frente
                return;
            }
        }

        if (s.Away)
        {
            // De volta ao jogo: reafirma o valor do modo inteligente com um reforço curto
            // (o controlador devolve os watts de antes se a meta se mantiver ~8 s). Sem piso
            // fixo: um jogo leve que roda a 12 W não pula para 20 W a cada visita ao QS.
            s.Away = false;
            var resumeTime = (DateTime.UtcNow - s.ControlStartedUtc).TotalSeconds;
            var resumeWatts = s.Controller?.PrepareForResume(resumeTime, ResumeBoostWatts) ?? s.StartWatts;
            s.ResumedUtc = DateTime.UtcNow;
            if (s.Applied) Apply(s, resumeWatts, "de volta ao jogo");
            DebugLog.Write($"[TDP-AUTO] De volta ao jogo: {resumeWatts} W (reforço curto de até +{ResumeBoostWatts} W; volta ao valor anterior se a meta se mantiver).");
        }

        var frames = ReadFrames(foregroundPid);
        if (frames is not { } f || f.ProcessId != foregroundPid)
        {
            s.RecentCount = 0;
            // Sem leituras depois da volta ao jogo, o reforço não seria devolvido nunca.
            if (s.Controller is { ResumeBoostPending: true } ctl && (DateTime.UtcNow - s.ResumedUtc).TotalSeconds >= ResumeBoostNoFramesSeconds)
            {
                var back = ctl.DropResumeBoost((DateTime.UtcNow - s.ControlStartedUtc).TotalSeconds);
                if (back is { } w && s.Applied) Apply(s, w, "reforço devolvido sem leitura de FPS");
            }
            if (!s.LoggedNoFrames)
            {
                s.LoggedNoFrames = true;
                DebugLog.Write($"[TDP-AUTO] Sem leitura de FPS do jogo ({_rtss.LastError ?? "RTSS não está medindo este processo"}; medição própria {(EtwFrameCounter.Shared.IsRunning ? "ligada, sem quadros DirectX deste processo" : "desligada")}); aguardando.");
            }
            return;
        }

        if (foregroundPid == gamePid) s.OwnMeasured = true;

        // 0.30: o limite de FPS saiu do modo inteligente (FpsCapService, vale com qualquer TDP).

        if (s.Controller is null)
        {
            s.Controller = NewController(s.TargetFps, s.Min, s.Max, s.StartWatts, startIsLearned: s.StartLearned, coarseDescent: !s.StartResumed);
            s.ControlStartedUtc = DateTime.UtcNow;
            DebugLog.Write($"[TDP-AUTO] Jogo medindo FPS ({f.Fps:0}); controle começa em {s.Controller.Watts} W.");
            if (s.StartLearned && s.Applied) PerformanceHud.ShowNotice("Modo inteligente aplicado");
            return;
        }

        var elapsed = (DateTime.UtcNow - s.ControlStartedUtc).TotalSeconds; // conta da 1ª leitura do jogo
        if (elapsed < (s.MidGame ? MidGameWarmupSeconds : WarmupSeconds)) return; // abertura/carregamento do jogo

        // Mediana das 3 últimas leituras (~6 s): uma engasgada isolada não mexe no TDP.
        s.Recent[s.RecentCount++ % 3] = f.Fps;
        var fps = f.Fps;
        if (s.RecentCount >= 3)
        {
            double a = s.Recent[0], b = s.Recent[1], c = s.Recent[2];
            fps = Math.Max(Math.Min(a, b), Math.Min(Math.Max(a, b), c));
        }

        var before = s.Controller.Watts;
        if (elapsed >= LearningWarmupSeconds)
        {
            s.Learning.Note(before, fps);
            // Cena leve primeiro, pesada depois: desfaz o que tinha sido gravado.
            if (s.Learning.ShouldUndo(s.SavedWatts, out var restore))
            {
                DebugLog.Write($"[TDP-AUTO] Aprendizado de {s.SavedWatts} W desfeito em '{s.Title}': faltou FPS com mais potência ({(restore is { } r0 ? $"volta a {r0} W" : "apagado")}).");
                if (restore is { } back) _store.Set(s.GameId, s.Title, back, s.TargetFps);
                else _store.Remove(s.GameId, s.TargetFps);
                s.SavedWatts = restore ?? 0;
            }
        }
        var change = s.Controller.OnSample(fps, elapsed);
        if (change != SmartTdpChange.None)
        {
            Apply(s, s.Controller.Watts, $"{(change == SmartTdpChange.Up ? "subiu" : "desceu")} de {before} W, FPS {fps:0}");
            s.LastAssertUtc = DateTime.UtcNow;
        }
        else if (s.Applied && (DateTime.UtcNow - s.LastAssertUtc).TotalSeconds >= ReassertSeconds)
        {
            // Outras partes do launcher reaplicam o perfil do usuário (volta da suspensão, troca
            // tomada/bateria). Reafirma o valor do modo inteligente de tempos em tempos.
            s.LastAssertUtc = DateTime.UtcNow;
            Apply(s, s.Controller.Watts, "reafirmado", quiet: true);
        }

        s.LastFps = f.Fps;
        var now = DateTime.UtcNow;
        UpdateFan(s, s.Controller.Watts - s.Controller.ProbeExtraWatts, now); // o teste curto de +3 W não mexe na ventoinha
        if ((now - s.LastStatusLog).TotalSeconds >= StatusLogSeconds)
        {
            s.LastStatusLog = now;
            var state = s.Controller.TargetUnreachable ? $"meta fora de alcance; segurando ~{s.Controller.EffectiveTargetFps} FPS"
                : s.Controller.IsSettled ? "estável"
                : fps < s.TargetFps * SmartTdpController.BelowRatio ? (s.Controller.Watts >= s.Max ? "abaixo da meta mesmo no teto" : "abaixo da meta, subindo")
                : "na meta, testando para baixo";
            if (EtwFrameCounter.Shared.TryGetFps(f.ProcessId) is { } ownFps)
                DebugLog.Write($"[FPS-PROPRIO] Comparação: usado {f.Fps:0.0} FPS, medição própria {ownFps:0.0} FPS.");
            DebugLog.Write($"[TDP-AUTO] Estado: {s.Controller.Watts} W, FPS {fps:0} (meta {s.TargetFps}), ventoinha {s.FanMode ?? (s.FanOff ? "do usuário" : s.UserFan)} — {state}.");
        }
        if (s.Applied) GameSessionInfo.SmartTdpWatts = s.Controller.Watts;

        // Meta fora de alcance: avisa uma vez por meta (e o Quick Settings mostra enquanto durar).
        // Só depois de 30 s nesse estado: um replay ou carregamento curto não é "fora de alcance".
        var unreachable = s.Controller.TargetUnreachable
                          && elapsed - s.Controller.UnreachableSinceSeconds >= SmartTdpController.UnreachableNoticeSeconds;
        GameSessionInfo.SmartTdpPossibleFps = unreachable ? s.Controller.EffectiveTargetFps : 0;
        if (unreachable && s.Applied && s.UnreachableNoticedFor != s.TargetFps)
        {
            s.UnreachableNoticedFor = s.TargetFps;
            DebugLog.Write($"[TDP-AUTO] Meta de {s.TargetFps} FPS fora de alcance em '{s.Title}': mais potência não aumenta o FPS. Segurando ~{s.Controller.EffectiveTargetFps} FPS em {s.Controller.Watts} W.");
            PerformanceHud.ShowNotice($"Meta de {s.TargetFps} FPS fora de alcance · segurando ~{s.Controller.EffectiveTargetFps} FPS");
        }

        if (s.Controller.IsSettled && s.Controller.MetRealTarget && !s.Controller.TargetUnreachable
            && s.Learning.ValueToStore(s.Controller.Watts) is null && s.LearnBlockedWatts != s.Controller.Watts)
        {
            s.LearnBlockedWatts = s.Controller.Watts;
            DebugLog.Write($"[TDP-AUTO] {s.Controller.Watts} W seguram {s.TargetFps} FPS agora, mas não viram aprendizado: nesta sessão já faltou FPS com mais potência (cena leve).");
        }
        else if (s.Controller.IsSettled && s.Controller.MetRealTarget && !s.Controller.TargetUnreachable
            && s.Learning.ValueToStore(s.Controller.Watts) is { } toStore && s.SavedWatts != toStore)
        {
            s.SavedWatts = toStore;
            _store.Set(s.GameId, s.Title, s.SavedWatts, s.TargetFps);
            DebugLog.Write($"[TDP-AUTO] Aprendido: '{s.Title}' fica bem com {s.SavedWatts} W a {s.TargetFps} FPS{(s.SavedWatts == s.Controller.Watts ? "" : $" (agora em {s.Controller.Watts} W; baixa aos poucos)")}.");
        }
    }

    /// <summary>Meta das Configurações, para jogos sem meta própria.</summary>
    private int DefaultTargetFps => Math.Clamp(_settings.SmartTdpTargetFps <= 0 ? 60 : _settings.SmartTdpTargetFps,
        SmartTdpTargetStore.MinTargetFps, SmartTdpTargetStore.MaxTargetFps);

    /// <summary>Folga sobre o TDP do diário: ele é uma média da sessão, e o começo do jogo costuma pesar mais.</summary>
    private const int DiaryStartMarginWatts = 2;

    /// <summary>
    /// Ponto de partida tirado do diário: o menor TDP em que o jogo segurou a meta, com folga.
    /// Se o diário mostra que a meta não é alcançada, parte do TDP em que o jogo rendeu o
    /// máximo. null = o diário ainda não sabe.
    /// </summary>
    private static int? DiaryStartWatts(string gameId, int targetFps, int maxWatts)
    {
        try
        {
            var sessions = HandheldLauncher.Core.Services.SessionDiary.SessionDiaryStore.Shared.ForGame(gameId);
            // Depois de "Resetar aprendizado", sessões antigas não contam (o reset é justamente contra TDP alto).
            var resetUtc = SmartTdpStore.Shared.LastResetUtc(gameId);
            var guide = HandheldLauncher.Core.Services.SessionDiary.EnergyGuide.Build(sessions, maxWatts, new[] { targetFps }, resetUtc);
            if (guide is null || guide.Targets.Count == 0) return null;
            var advice = guide.Targets[0];
            return advice.Kind switch
            {
                HandheldLauncher.Core.Services.SessionDiary.EnergyAdviceKind.Recommended when advice.Watts is { } watts => watts + DiaryStartMarginWatts,
                HandheldLauncher.Core.Services.SessionDiary.EnergyAdviceKind.NotReached => guide.MaxFpsWatts + DiaryStartMarginWatts,
                _ => null,
            };
        }
        catch (Exception ex)
        {
            DebugLog.Swallowed(ex);
            return null;
        }
    }

    /// <summary>
    /// 22/11: qual "cérebro" decide os watts. Padrão: o v2 (regra única "watt a mais só se
    /// comprar FPS", validado no banco fixo de cenários). "v1" no settings.json
    /// (<c>SmartTdpEngine</c>) volta ao controle das betas 66–73.
    /// </summary>
    private ISmartTdpController NewController(int target, int min, int max, int start, bool startIsLearned,
        bool coarseDescent = true, bool midGame = false)
    {
        var useV1 = string.Equals(_settings.SmartTdpEngine, "v1", StringComparison.OrdinalIgnoreCase);
        if (useV1) return new SmartTdpController(target, min, max, start, startIsLearned, coarseDescent);
        return new SmartTdpControllerV2(target, min, max, start, startIsLearned, coarseDescent,
            warmupSeconds: midGame ? 0 : SmartTdpControllerV2.WarmupSeconds); // meta trocada no meio do jogo: já aqueceu
    }

    /// <summary>Meta escolhida para o jogo no Quick Settings, ou a padrão.</summary>
    /// <summary>Meta do jogo; com limite de FPS abaixo dela, a meta é o limite (acima dele não há o que buscar).</summary>
    private int TargetFor(string gameId)
    {
        var target = SmartTdpTargetStore.Shared.Get(gameId) ?? DefaultTargetFps;
        var cap = FpsLimitStore.Shared.Effective(gameId);
        return cap > 0 ? Math.Min(target, cap) : target;
    }

    /// <summary>Os dois processos são do mesmo jogo (executáveis na mesma pasta ou em subpasta)?</summary>
    private static bool SameGameFolder(int gamePid, int otherPid)
    {
        try
        {
            using var a = System.Diagnostics.Process.GetProcessById(gamePid);
            using var b = System.Diagnostics.Process.GetProcessById(otherPid);
            var da = Path.GetDirectoryName(a.MainModule?.FileName);
            var db = Path.GetDirectoryName(b.MainModule?.FileName);
            if (string.IsNullOrEmpty(da) || string.IsNullOrEmpty(db)) return false;
            da = da.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            db = db.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            return da.StartsWith(db, StringComparison.OrdinalIgnoreCase) || db.StartsWith(da, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false; // processo protegido (anti-cheat) ou já fechado: na dúvida, não usa
        }
    }

    private bool Apply(Session s, int watts, string why, bool quiet = false)
    {
        var mode = TdpProfiles.CustomMode(watts);
        bool ok;
        lock (WindowsHardwareService.TdpApplyLock) ok = _hardware.SetTdpMode(mode);
        if (ok)
        {
            s.Applied = true;
            GameSessionInfo.SmartTdpWatts = watts;
            s.Failures = 0;
            if (!quiet) DebugLog.Write($"[TDP-AUTO] {watts} W aplicado ({why}).");
            Dispatcher.UIThread.Post(() => _viewModel.UpdateHudTdpStatus(mode));
            return true;
        }

        s.Failures++;
        DebugLog.Write($"[TDP-AUTO] Falha ao aplicar {watts} W ({why}) — tentativa {s.Failures}.");
        if (s.Failures >= 3)
        {
            s.Suspended = true;
            GameSessionInfo.SmartTdpPossibleFps = 0;
            GameSessionInfo.SmartTdpWatts = 0;
            DebugLog.Write("[TDP-AUTO] Três falhas seguidas; modo inteligente pausado até o jogo fechar.");
            RestoreFpsLimit(s, null, "modo inteligente pausado");
        }
        return false;
    }

    private static int FanRank(string? mode) => mode switch
    {
        "Silencioso" => 0,
        "Normal" => 1,
        "Desempenho" => 2,
        "Boost" => 3,
        _ => -1,
    };

    /// <summary>
    /// Ventoinha acompanha os watts do modo inteligente, pela mesma tabela dos perfis
    /// manuais. Sobe de curva na hora; só desce depois de 60 s na faixa de baixo (com 1 W de folga), para não
    /// ficar trocando quando o TDP oscila 1 W em volta de um limite.
    /// </summary>
    private void UpdateFan(Session s, int watts, DateTime now)
    {
        if (s.FanOff || s.Suspended || FanApplier is null) return;
        if (FanRank(s.UserFan) < 0 && s.UserFan != "Automático" && s.UserFan != "") return; // curva personalizada do usuário: não mexe

        var wanted = TdpProfiles.LinkedFanMode(TdpProfiles.CustomMode(watts));
        var current = s.FanMode ?? s.UserFan;
        if (wanted == current) { s.FanLowerSince = null; return; }

        var up = FanRank(wanted) > FanRank(current);
        if (!up)
        {
            // Folga de 1 W para baixar: no limite entre dois perfis (20/21 W) a ventoinha trocava
            // de Normal para Desempenho a cada minuto (log de 17/11).
            var wantedWithMargin = TdpProfiles.LinkedFanMode(TdpProfiles.CustomMode(watts + 1));
            if (FanRank(wantedWithMargin) >= FanRank(current)) { s.FanLowerSince = null; return; }
            wanted = wantedWithMargin;
            s.FanLowerSince ??= now;
            if ((now - s.FanLowerSince.Value).TotalSeconds < FanDownAfterSeconds) return;
        }

        s.FanLowerSince = null;
        s.FanMode = wanted;
        DebugLog.Write($"[TDP-AUTO] Ventoinha → {wanted} ({watts} W).");
        var applier = FanApplier;
        Dispatcher.UIThread.Post(() => { try { applier?.Invoke(wanted); } catch (Exception ex) { DebugLog.Write($"[TDP-AUTO] Ventoinha: {ex.Message}"); } });
    }

    /// <summary>O usuário pediu um perfil de TDP depois do último ciclo com o Auto ligado?</summary>
    private static bool UserAskedSince(Session s) => GameSessionInfo.UserTdpRequestTicks > s.LastOnTicks;

    /// <summary>
    /// 22/11: FPS do processo — do RTSS quando ele mede, senão da medição própria (ETW). Deixa
    /// o TDP inteligente funcionar sem o RTSS instalado (jogos DirectX).
    /// </summary>
    private FrameStats? ReadFrames(int pid)
    {
        FrameStats? rtss;
        lock (_rtss) rtss = _rtss.ReadFrameStats(pid);
        if (rtss is { } r && r.ProcessId == pid) return rtss;
        if (EtwFrameCounter.Shared.TryGetFps(pid) is { } own && own >= 1)
            return new FrameStats(own, 1000.0 / own, pid);
        return rtss;
    }

    private static void RestoreFpsLimit(Session s, string? rtssDir, string why)
    {
        if (s.LimitApplied == 0 || s.LimitExe is null) return;
        rtssDir ??= SystemComponents.RtssDirectory();
        var ok = rtssDir is not null && RtssProfileConfig.TryRestoreFramerateLimit(rtssDir, s.LimitExe, s.LimitPrevious, s.LimitProfileCreated, s.LimitWrittenUtc);
        DebugLog.Write($"[TDP-AUTO] Limite de FPS de {s.LimitExe} devolvido ({why}): {(s.LimitProfileCreated ? "perfil próprio apagado, volta ao global" : s.LimitPrevious == 0 ? "sem limite" : s.LimitPrevious + " FPS")}{(ok ? "" : " — FALHOU; tento de novo na próxima abertura")}.");
        if (!ok) { s.LimitRestoreFailed = true; return; }   // fica anotado (pendente) e o estado não é zerado
        PendingLimits.Remove(s.LimitExe);
        s.LimitApplied = 0;
    }

    /// <summary>
    /// Limites aplicados e ainda não devolvidos (launcher fechou de repente, queda de energia):
    /// ficam num arquivo e são devolvidos na próxima abertura — senão o jogo ficaria travado na
    /// meta para sempre, e a próxima sessão leria o NOSSO valor como "o de antes".
    /// </summary>
    internal static class PendingLimits
    {
        public sealed record Entry(int Previous, bool Created, DateTime? WrittenUtc);

        private static readonly object Gate = new();
        private static string FilePath => Path.Combine(
            Path.GetDirectoryName(AppSettingsStore.DefaultPath) ?? ".", "fps-limit-pending.json");

        private static Dictionary<string, Entry> Read()
        {
            try
            {
                return File.Exists(FilePath)
                    ? System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(FilePath)) ?? new()
                    : new();
            }
            catch { return new(); }
        }

        public static Entry? TryGet(string exe)
        {
            lock (Gate) return Read().TryGetValue(exe, out var e) ? e : null;
        }

        private static void Write(Dictionary<string, Entry> map)
        {
            try
            {
                if (map.Count == 0) { if (File.Exists(FilePath)) File.Delete(FilePath); return; }
                File.WriteAllText(FilePath, System.Text.Json.JsonSerializer.Serialize(map));
            }
            catch (Exception ex) { DebugLog.Swallowed(ex); }
        }

        public static void Save(string exe, int previous, bool created, DateTime? writtenUtc)
        {
            lock (Gate)
            {
                var map = Read();
                if (map.TryGetValue(exe, out var old))
                {
                    // o primeiro "antes" é o que vale; só o horário do arquivo acompanha a última gravação
                    map[exe] = old with { WrittenUtc = writtenUtc };
                }
                else map[exe] = new Entry(previous, created, writtenUtc);
                Write(map);
            }
        }

        public static void Remove(string exe)
        {
            lock (Gate)
            {
                var map = Read();
                if (map.Remove(exe)) Write(map);
            }
        }

        /// <summary>Devolve tudo o que ficou pendente (chamado ao abrir o launcher).</summary>
        public static void RestoreLeftovers()
        {
            lock (Gate)
            {
                var map = Read();
                if (map.Count == 0) return;
                var rtssDir = SystemComponents.RtssDirectory();
                if (rtssDir is null) return;
                foreach (var (exe, entry) in map.ToList())
                {
                    var ok = RtssProfileConfig.TryRestoreFramerateLimit(rtssDir, exe, entry.Previous, entry.Created, entry.WrittenUtc);
                    DebugLog.Write($"[TDP-AUTO] Limite de FPS que ficou de outra sessão em {exe}: devolvido ({(entry.Created ? "perfil próprio apagado" : entry.Previous == 0 ? "sem limite" : entry.Previous + " FPS")}){(ok ? "" : " — FALHOU")}.");
                    if (ok) map.Remove(exe);
                }
                Write(map);
            }
        }
    }

    private void EndSession(string why)
    {
        var s = _session;
        if (s is null) return;
        _session = null;
        if (OperatingSystem.IsWindows()) RestoreFpsLimit(s, null, why);
        EtwFrameCounter.Shared.Release("tdp");
        GameSessionInfo.SmartTdpWatts = 0;
        GameSessionInfo.SmartTdpPossibleFps = 0;

        if (s.UserTookOver)
        {
            // O perfil escolhido pelo usuário cuida do TDP e da ventoinha ligada a ele.
            if (why != "modo desligado") _resume = null;
            DebugLog.Write($"[TDP-AUTO] Sessão encerrada ({why}); o usuário escolheu um perfil no painel — nada a repor.");
            return;
        }

        var fanRestored = false;
        if (s.FanMode is not null && !s.FanOff)
        {
            fanRestored = true;
            var applier = FanApplier;
            Dispatcher.UIThread.Post(() => { try { applier?.Invoke(null); } catch (Exception ex) { DebugLog.Write($"[TDP-AUTO] Ventoinha: {ex.Message}"); } });
        }

        if (why != "modo desligado") _resume = null;
        else if (s.Applied && !s.Suspended && s.Controller is not null && _viewModel.RunningGame?.Id == s.GameId)
            _resume = (s.GameId, s.Controller.BaselineWatts, s.UserModeAtStart);

        if (s.Applied && !s.Suspended)
        {
            // A volta da ventoinha ao modo do firmware pode repor os limites de potência; o
            // TDP do usuário é aplicado depois dela, não ao mesmo tempo.
            if (fanRestored && !Dispatcher.UIThread.CheckAccess()) Thread.Sleep(1200);
            bool ok;
            lock (WindowsHardwareService.TdpApplyLock)
            {
                // Dentro da trava: se o usuário pediu um perfil enquanto esperávamos, o pedido
                // dele já está na fila desta mesma trava (ou já foi aplicado) — não repomos.
                if (why == "modo desligado" && UserAskedSince(s))
                {
                    DebugLog.Write($"[TDP-AUTO] Sessão encerrada ({why}); o usuário escolheu um perfil no painel — TDP não reposto.");
                    return;
                }
                ok = _hardware.SetTdpMode(s.UserMode);
            }
            DebugLog.Write($"[TDP-AUTO] Sessão encerrada ({why}); TDP do usuário {(ok ? "restaurado" : "NÃO restaurado")}: {s.UserMode}.");
            var mode = s.UserMode;
            Dispatcher.UIThread.Post(() => _viewModel.UpdateHudTdpStatus(mode));
        }
        else
        {
            DebugLog.Write($"[TDP-AUTO] Sessão encerrada ({why}); nada a restaurar.");
        }
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    private static int GetForegroundProcessId()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return 0;
            GetWindowThreadProcessId(hwnd, out var pid);
            return (int)pid;
        }
        catch { return 0; }
    }

    public void Dispose()
    {
        _stop = true;
        lock (_gate)
        {
            try { EndSession("launcher fechando"); } catch { /* melhor esforço */ }
            _rtss.Dispose();
        }
    }
}
