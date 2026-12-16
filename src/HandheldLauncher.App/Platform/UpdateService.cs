using HandheldLauncher.App.Diagnostics;
using Velopack;
using Velopack.Sources;

namespace HandheldLauncher.App.Platform;

/// <summary>
/// Atualização automática via Velopack + GitHub Releases. Fluxo inteiro:
/// <list type="number">
/// <item>A cada tag "vX.Y.Z" enviada pro GitHub, o workflow release.yml
/// compila, empacota com o `vpk` e publica uma Release com os arquivos
/// que o Velopack entende.</item>
/// <item>O launcher (instalado pelo Setup.exe da Release) pergunta ao
/// GitHub "tem versão mais nova?", baixa em segundo plano (só o que mudou,
/// quando possível) e avisa "Atualização pronta".</item>
/// <item>A troca só acontece quando o usuário manda — nunca no meio de
/// um jogo.</item>
/// </list>
/// Fora de uma instalação Velopack de verdade (rodando via `dotnet run`,
/// ou instalado pelo Install-Launcher.ps1 antigo) <see cref="IsInstalled"/>
/// é false e todo o resto vira no-op silencioso: nunca quebra a abertura
/// do launcher.
/// </summary>
public sealed class UpdateService
{
    public const string RepoUrl = "https://github.com/profcosta67/Handheld-Launcher";

    private readonly UpdateManager? _manager;
    // v0.16.5: no canal beta, segundo gerenciador olhando o canal oficial — o
    // canal beta só enxergava releases.beta.json e deixava quem estava nele
    // preso numa beta mesmo com a estável (mais nova) já publicada.
    private readonly UpdateManager? _stableManager;
    private UpdateManager? _pendingManager;
    private UpdateInfo? _pending;

    /// <summary>
    /// v0.16: <paramref name="betaChannelOptIn"/> vem de
    /// AppSettings.BetaChannelOptIn (default false — ver comentário lá).
    /// Canal estável (default): mesmo comportamento de sempre, byte a byte
    /// — GithubSource com prerelease=false, sem UpdateOptions, então o
    /// GitHub nem entrega um Release "beta" marcado como pré-lançamento
    /// pra essa instância, e o Velopack só olha releases.win.json.
    /// Canal beta (opt-in explícito): prerelease=true no GithubSource (só
    /// assim o pré-lançamento aparece pra essa instância) +
    /// ExplicitChannel="beta" (só assim ele procura releases.beta.json em
    /// vez do canal padrão do build atual) + AllowVersionDowngrade=true
    /// (recomendação oficial da Velopack pra quando o usuário desativar o
    /// beta depois e precisar "descer" pra uma estável mais antiga que a
    /// beta que tinha instalado — ver docs.velopack.io/integrating/switching-channels).
    /// </summary>
    public UpdateService(bool betaChannelOptIn = false)
    {
        IsBetaChannel = betaChannelOptIn;
        try
        {
            if (betaChannelOptIn)
            {
                var options = new UpdateOptions { ExplicitChannel = "beta", AllowVersionDowngrade = true };
                _manager = new UpdateManager(new GithubSource(RepoUrl, null, prerelease: true), options);
                try
                {
                    // Canal "win" = o oficial (releases.win.json). Sem downgrade:
                    // só oferece a estável se ela for MAIS NOVA que a instalada.
                    _stableManager = new UpdateManager(
                        new GithubSource(RepoUrl, null, prerelease: false),
                        new UpdateOptions { ExplicitChannel = "win" });
                }
                catch (Exception ex)
                {
                    DebugLog.Swallowed(ex);
                }
            }
            else
            {
                // Repositório público: sem token. 3º parâmetro = não considerar
                // pré-lançamentos.
                _manager = new UpdateManager(new GithubSource(RepoUrl, null, false));
            }
        }
        catch
        {
            _manager = null;
        }
    }

    /// <summary>True só se este processo foi instalado pelo Setup.exe do Velopack.</summary>
    public bool IsInstalled
    {
        get
        {
            try { return _manager?.IsInstalled ?? false; }
            catch { return false; }
        }
    }

    /// <summary>Versão atual ("1.2.3") ou "dev" fora de uma instalação Velopack.</summary>
    public string CurrentVersionText
    {
        get
        {
            try { return _manager?.CurrentVersion?.ToString() ?? "dev"; }
            catch { return "dev"; }
        }
    }

    /// <summary>Já baixou uma versão nova e só falta reiniciar.</summary>
    public bool IsUpdateReady => _pending is not null;

    /// <summary>0.29: achou uma versão nova (baixada ou não).</summary>
    public bool IsUpdateAvailable => _found is not null || _pending is not null;

    /// <summary>Versão baixada e pronta pra aplicar (ex: "1.2.4"), ou null.</summary>
    public string? PendingVersionText
    {
        get
        {
            try { return _pending?.TargetFullRelease.Version.ToString(); }
            catch { return null; }
        }
    }

    /// <summary>0.29: versão nova encontrada (ainda não baixada) ou já baixada.</summary>
    public string? AvailableVersionText
    {
        get
        {
            try { return (_pending ?? _found)?.TargetFullRelease.Version.ToString(); }
            catch { return null; }
        }
    }

    /// <summary>
    /// "O que há de novo" da versão encontrada, em markdown simples — vem do
    /// release-notes/X.Y.Z.md embutido no feed do Velopack (releases.*.json
    /// traz as notas, então dá pra mostrar ANTES de baixar).
    /// </summary>
    public string? PendingReleaseNotesMarkdown
    {
        get
        {
            try { return (_pending ?? _found)?.TargetFullRelease.NotesMarkdown; }
            catch { return null; }
        }
    }

    private UpdateInfo? _found;
    private UpdateManager? _foundManager;
    private readonly HandheldLauncher.Core.Services.Updates.RateLimitBackoff _apiBackoff = new();
    private static readonly HttpClient AtomHttp = CreateAtomHttp();

    private static HttpClient CreateAtomHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("HandheldLauncher-Updater");   // o GitHub pode recusar sem User-Agent
        return http;
    }

    /// <summary>0.29: resultado de uma verificação, para a tela dizer a verdade.</summary>
    public sealed record CheckResult(string? Version, bool Failed, DateTime? RateLimitedUntilLocal, string Message);

    /// <summary>
    /// 0.29 — Só PERGUNTA se tem versão nova (não baixa mais sozinho): quem decide baixar é
    /// a pessoa, na janela de atualização. Primeiro pelo Atom das releases + arquivos em
    /// github.com/.../releases/download/&lt;tag&gt;/ (fora do limite de ~60 consultas/hora da API);
    /// se isso falhar, pela API (GithubSource), respeitando uma espera de 1 h depois de "rate limit".
    /// </summary>
    public async Task<CheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        if (_manager is null || !IsInstalled)
        {
            RecordCheck("não verificado — launcher não está numa instalação com atualização automática", ok: true);
            return new CheckResult(null, false, null, "Atualização automática só funciona no launcher instalado pelo Setup.exe.");
        }
        if (_pending is not null || _found is not null)
            return new CheckResult(AvailableVersionText, false, null, $"v{AvailableVersionText} disponível.");

        (UpdateInfo? Info, UpdateManager? Manager)? result = null;
        try
        {
            result = await CheckViaAtomAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[UPDATE] Busca sem API (releases.atom) falhou: {ex.GetType().Name}: {ex.Message} — tentando pela API.");
        }

        if (result is null)
        {
            if (_apiBackoff.BlockedUntil(DateTime.UtcNow) is { } until)
            {
                var local = until.ToLocalTime();
                RecordCheck($"API do GitHub em espera até {local:HH:mm} (limite de consultas)", ok: false);
                return new CheckResult(null, true, local, $"O GitHub limitou as buscas desta rede. Tente de novo depois das {local:HH:mm}.");
            }
            try
            {
                result = await CheckViaApiAsync();
                _apiBackoff.Clear();
            }
            catch (Exception ex)
            {
                DebugLog.Write($"[UPDATE] Falha ao verificar atualização: {ex.GetType().Name}: {ex.Message}");
                if (HandheldLauncher.Core.Services.Updates.RateLimitBackoff.IsRateLimit(ex))
                {
                    _apiBackoff.Hit(DateTime.UtcNow);
                    var local = _apiBackoff.BlockedUntil(DateTime.UtcNow)!.Value.ToLocalTime();
                    RecordCheck($"falhou: limite de consultas do GitHub (próxima tentativa pela API depois das {local:HH:mm})", ok: false);
                    return new CheckResult(null, true, local, $"O GitHub limitou as buscas desta rede. Tente de novo depois das {local:HH:mm}.");
                }
                RecordCheck($"falhou ({ex.Message})", ok: false);
                return new CheckResult(null, true, null, "Não consegui verificar agora (sem internet ou GitHub fora do ar).");
            }
        }

        var (info, manager) = result.Value;

        // v0.18.2 — só oferece o que for MAIS NOVO que a instalada (evita o vaivém beta ↔ oficial).
        if (info is not null && !IsNewerThanInstalled(info, _manager.CurrentVersion))
        {
            DebugLog.Write($"[UPDATE] Ignorando {info.TargetFullRelease.Version}: não é mais nova que a instalada ({_manager.CurrentVersion}) — evita o vaivém beta ↔ oficial.");
            info = null;
        }

        if (info is null || manager is null)
        {
            RecordCheck("nenhuma versão nova", ok: true);
            return new CheckResult(null, false, null, "Você já está na versão mais recente.");
        }

        _found = info;
        _foundManager = manager;
        RecordCheck($"versão {AvailableVersionText} disponível", ok: true);
        return new CheckResult(AvailableVersionText, false, null, $"v{AvailableVersionText} disponível.");
    }

    /// <summary>Atom das releases → tag mais nova → feed e pacote direto do download da tag.</summary>
    private async Task<(UpdateInfo?, UpdateManager?)?> CheckViaAtomAsync(CancellationToken ct)
    {
        var atom = await AtomHttp.GetStringAsync(RepoUrl + "/releases.atom", ct);
        var tags = HandheldLauncher.Core.Services.Updates.ReleaseTags.FromAtom(atom);
        if (tags.Count == 0) throw new InvalidOperationException("releases.atom sem nenhuma tag");

        UpdateInfo? best = null;
        UpdateManager? bestManager = null;

        async Task Try(string baseUrl, string channel, string label)
        {
            var mgr = new UpdateManager(new SimpleWebSource(baseUrl),
                new UpdateOptions { ExplicitChannel = channel, AllowVersionDowngrade = channel == "beta" });
            var info = await mgr.CheckForUpdatesAsync();
            DebugLog.Write($"[UPDATE] Sem API: {label} (canal {channel}) → {(info is null ? "nada novo" : info.TargetFullRelease.Version.ToString())}");
            if (info is not null && (best is null || IsNewer(info, best))) { best = info; bestManager = mgr; }
        }

        if (IsBetaChannel)
        {
            // Sem nenhuma beta no Atom não dá para saber a mais nova: deixa a API decidir.
            var betaTag = HandheldLauncher.Core.Services.Updates.ReleaseTags.Newest(tags, beta: true)
                          ?? throw new InvalidOperationException("nenhuma beta no releases.atom");
            await Try($"{RepoUrl}/releases/download/{betaTag}/", "beta", $"tag {betaTag}");
        }
        // Canal oficial ("win"): pelo "latest" do GitHub, que nunca é pré-lançamento e não depende
        // de a estável ainda aparecer no Atom (ele só lista as ~10 releases mais novas).
        // No canal beta também é olhado: a oficial mais nova vence a beta.
        await Try($"{RepoUrl}/releases/latest/download/", "win", "última oficial");
        return (best, bestManager);
    }

    /// <summary>Caminho antigo, pela API do GitHub (GithubSource).</summary>
    private async Task<(UpdateInfo?, UpdateManager?)> CheckViaApiAsync()
    {
        var info = await _manager!.CheckForUpdatesAsync();
        var manager = _manager;
        if (_stableManager is not null)
        {
            UpdateInfo? stableInfo = null;
            try { stableInfo = await _stableManager.CheckForUpdatesAsync(); }
            catch (Exception ex) { DebugLog.Write($"[UPDATE] Canal oficial (a partir do beta): {ex.GetType().Name}: {ex.Message}"); }
            if (stableInfo is not null && (info is null || IsNewer(stableInfo, info)))
            {
                DebugLog.Write($"[UPDATE] Canal beta: a versão oficial {stableInfo.TargetFullRelease.Version} é a mais recente"
                    + (info is null ? "." : $" (a beta mais nova é {info.TargetFullRelease.Version})."));
                info = stableInfo;
                manager = _stableManager;
            }
        }
        return (info, manager);
    }

    /// <summary>
    /// 0.29 — Baixa a versão encontrada, avisando o progresso (0–100). True quando terminou e
    /// está pronta para <see cref="ApplyAndRestart"/>.
    /// </summary>
    public async Task<bool> DownloadAsync(Action<int>? progress, CancellationToken cancellationToken = default)
    {
        if (_pending is not null) { progress?.Invoke(100); return true; }
        if (_found is null || _foundManager is null) return false;
        // Download parado (Wi-Fi caiu no meio): sem progresso por 4 min, cancela.
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stall.CancelAfter(TimeSpan.FromSeconds(240));
        stall.Token.ThrowIfCancellationRequested();
        try
        {
            await _foundManager.DownloadUpdatesAsync(_found, p =>
            {
                try { stall.CancelAfter(TimeSpan.FromSeconds(240)); } catch (ObjectDisposedException) { }
                progress?.Invoke(Math.Clamp(p, 0, 100));
            }, stall.Token);
            _pending = _found;
            _pendingManager = _foundManager;
            RecordCheck($"versão {PendingVersionText} baixada, pronta pra instalar", ok: true);
            return true;
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[UPDATE] Falha ao baixar {AvailableVersionText}: {ex.GetType().Name}: {ex.Message}");
            RecordCheck($"falhou ao baixar ({ex.Message})", ok: false);
            // Esquece o que achou: a próxima verificação procura de novo (e pode cair na API).
            _found = null;
            _foundManager = null;
            return false;
        }
    }

    /// <summary>v0.16.2: canal com que o serviço foi montado na abertura.</summary>
    public static bool IsBetaChannel { get; private set; }

    /// <summary>v0.16.2: resultado da última verificação, pra Central de Ajuda.</summary>
    public static LastCheckInfo? LastCheck { get; private set; }

    public sealed record LastCheckInfo(DateTime AtLocal, string Result, bool Ok);

    /// <summary>
    /// v0.18.2: true se a versão oferecida é maior que a instalada. Se não der
    /// pra comparar (não deveria acontecer — os dois são versões do Velopack),
    /// mantém o comportamento antigo (aplica) e deixa rastro no log.
    /// </summary>
    private static bool IsNewerThanInstalled(UpdateInfo candidate, object? installed)
    {
        if (installed is null) return true;
        try
        {
            var a = (IComparable)candidate.TargetFullRelease.Version;
            return a.CompareTo(installed) > 0;
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[UPDATE] Não consegui comparar {candidate.TargetFullRelease.Version} com a instalada {installed}: {ex.Message}");
            return true;
        }
    }

    /// <summary>True se <paramref name="candidate"/> é uma versão maior que <paramref name="current"/>.</summary>
    private static bool IsNewer(UpdateInfo candidate, UpdateInfo current)
    {
        try
        {
            var a = (IComparable)candidate.TargetFullRelease.Version;
            return a.CompareTo(current.TargetFullRelease.Version) > 0;
        }
        catch (Exception ex)
        {
            // Sem como comparar, fica com a oficial (a mais segura).
            DebugLog.Swallowed(ex);
            return true;
        }
    }

    private static void RecordCheck(string result, bool ok)
    {
        LastCheck = new LastCheckInfo(DateTime.Now, result, ok);
        DebugLog.Write($"[UPDATE] Verificação: {result}");
    }

    /// <summary>
    /// Fecha o launcher, troca os arquivos pela versão nova e abre de
    /// novo. Quem chama é responsável por NÃO chamar com jogo rodando.
    ///
    /// v0.9.8: usava <c>ApplyUpdatesAndRestart</c>, que mostra a UI nativa
    /// do próprio Velopack (sem NENHUMA opção documentada de cor/tema)
    /// durante a troca de arquivos — exatamente a "telinha estilo
    /// Windows" que o usuário reportou aparecer DEPOIS da nossa
    /// UpdateWindow (que é temática). Não tem como pintar essa parte, mas
    /// dá pra não mostrar ela: <c>WaitExitThenApplyUpdates</c> tem um
    /// parâmetro <c>silent</c> justamente pra isso (doc oficial: "whether
    /// Velopack should show a progress window / dialogs during the
    /// updates or not"). Diferença importante: esse método NÃO fecha o
    /// launcher por conta própria como o antigo fazia — a doc da Velopack
    /// é explícita ("you should then clean up any state and exit your
    /// app"), por isso o <c>Environment.Exit</c> aqui.
    /// </summary>
    public void ApplyAndRestart()
    {
        var manager = _pendingManager ?? _manager;
        if (manager is null || _pending is null) return;
        UpdateSplash.Show();   // 0.32: algo na tela enquanto a pasta é trocada
        manager.WaitExitThenApplyUpdates(_pending, silent: true, restart: true);
        Environment.Exit(0);
    }
}
