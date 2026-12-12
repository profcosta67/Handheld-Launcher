using HandheldLauncher.App.Diagnostics;
using HandheldLauncher.Core.Services;

namespace HandheldLauncher.App.Platform;

/// <summary>
/// 0.30 — Limite de FPS separado do TDP inteligente: trava o jogo aberto no limite escolhido
/// (do jogo, senão o padrão) com qualquer TDP. Usa o perfil do executável no RTSS e guarda o
/// valor de antes para devolver quando o jogo fecha, o limite muda para "Livre" ou o launcher sai
/// (o que não for devolvido fica anotado e volta na próxima abertura).
/// </summary>
internal sealed class FpsCapService : IDisposable
{
    public static FpsCapService? Shared { get; private set; }

    private readonly Timer _timer;
    private readonly object _gate = new();
    private int _pid;
    private string? _exe;
    private int _applied, _previous;
    private bool _created, _restoreFailed;
    private DateTime? _written;
    private string? _failedExe;
    private bool _noRtssLogged, _leftoversDone;
    private volatile bool _disposed;
    private string? _gameId, _lastGameId;
    private int _lastPid, _lastPidForGame;

    public FpsCapService()
    {
        Shared = this;
        _timer = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(2));
    }

    /// <summary>Aplica já (o usuário mudou o limite no painel).</summary>
    public void Poke() { _failedExe = null; ThreadPool.QueueUserWorkItem(_ => Tick()); }

    private void Tick()
    {
        if (!OperatingSystem.IsWindows() || !Monitor.TryEnter(_gate)) return;
        try
        {
            if (_disposed) return;
            // Limites que ficaram de uma sessão que terminou mal: devolve antes de aplicar qualquer novo.
            if (!_leftoversDone)
            {
                _leftoversDone = true;
                try { SmartTdpService.PendingLimits.RestoreLeftovers(); } catch (Exception ex) { DebugLog.Swallowed(ex); }
            }
            var pid = GameSessionInfo.DetectedGamePid;
            var gameId = GameSessionInfo.RunningGameId;
            var wanted = gameId is not null && pid != 0 ? FpsLimitStore.Shared.Effective(gameId) : 0;

            // Outro jogo (ou o mesmo reaberto): devolve o limite do anterior antes de tudo.
            if (_applied > 0 && (pid != _pid || gameId != _gameId)) Restore("jogo fechou ou trocou");
            if (_applied > 0 && _restoreFailed) { Restore("nova tentativa"); if (_restoreFailed) return; }
            // Troca direta de jogo: o pid ainda é o do anterior até o vigia achar o novo.
            if (_applied == 0 && pid != 0 && pid == _lastPid && gameId != _lastGameId) wanted = 0;
            if (pid != _lastPid) _failedExe = null;
            _lastPid = pid; if (pid != 0 && gameId is not null && _lastGameId != gameId && pid != _lastPidForGame) { _lastGameId = gameId; _lastPidForGame = pid; }
            GameSessionInfo.FpsLimitApplied = _applied;
            if (wanted == _applied) return;

            var rtssDir = SystemComponents.RtssDirectory();
            if (rtssDir is null)
            {
                GameSessionInfo.FpsLimitNote = wanted > 0 ? "O limite de FPS precisa do RTSS (Configurações → Componentes)." : null;
                if (wanted > 0 && !_noRtssLogged) { _noRtssLogged = true; DebugLog.Write("[FPS-LIMITE] Limite pedido, mas o RTSS não está instalado — sem limite."); }
                return;
            }
            GameSessionInfo.FpsLimitNote = null;

            if (wanted == 0) { Restore("limite livre"); return; }

            if (_applied == 0)
            {
                try
                {
                    using var p = System.Diagnostics.Process.GetProcessById(pid);
                    _exe = p.ProcessName + ".exe";
                }
                catch (Exception ex) { DebugLog.Write($"[FPS-LIMITE] Não achei o executável do jogo ({ex.Message})."); return; }
                if (string.Equals(_exe, _failedExe, StringComparison.OrdinalIgnoreCase)) return;
                _pid = pid;
                _gameId = gameId;
            }

            if (RtssProfileConfig.TryApplyFramerateLimit(rtssDir, _exe!, wanted, out var previous, out var created, out var written))
            {
                if (_applied == 0)
                {
                    // O "de antes" que vale é o anotado de uma vez não devolvida (senão leríamos o nosso).
                    if (SmartTdpService.PendingLimits.TryGet(_exe!) is { } pending) { _previous = pending.Previous; _created = pending.Created; }
                    else { _previous = previous; _created = created; }
                }
                _written = written;
                _applied = wanted;
                GameSessionInfo.FpsLimitApplied = wanted;
                SmartTdpService.PendingLimits.Save(_exe!, _previous, _created, _written);
                DebugLog.Write($"[FPS-LIMITE] {_exe} travado em {wanted} FPS (antes: {(_previous == 0 ? "sem limite" : _previous + " FPS")}).");
            }
            else
            {
                _failedExe = _exe;
                GameSessionInfo.FpsLimitNote = "O RTSS não aceitou o limite de FPS neste jogo.";
                DebugLog.Write("[FPS-LIMITE] O RTSS não aceitou o limite — sem limite neste jogo.");
            }
        }
        catch (Exception ex) { DebugLog.Swallowed(ex); }
        finally { Monitor.Exit(_gate); }
    }

    private void Restore(string why)
    {
        if (_applied == 0 || _exe is null) return;
        var dir = SystemComponents.RtssDirectory();
        var ok = dir is not null && RtssProfileConfig.TryRestoreFramerateLimit(dir, _exe, _previous, _created, _written);
        DebugLog.Write($"[FPS-LIMITE] Limite de {_exe} devolvido ({why}): {(_created ? "perfil próprio apagado" : _previous == 0 ? "sem limite" : _previous + " FPS")}{(ok ? "" : " — FALHOU; tento de novo na próxima abertura")}.");
        if (!ok) { _restoreFailed = true; return; }
        SmartTdpService.PendingLimits.Remove(_exe);
        _applied = 0;
        _restoreFailed = false;
        _pid = 0;
        _gameId = null;
        GameSessionInfo.FpsLimitApplied = 0;
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Dispose();
        lock (_gate) { try { Restore("launcher fechando"); } catch (Exception ex) { DebugLog.Swallowed(ex); } }
    }
}
