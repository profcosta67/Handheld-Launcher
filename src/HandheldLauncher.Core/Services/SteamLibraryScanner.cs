using HandheldLauncher.Core.Models;

namespace HandheldLauncher.Core.Services;

/// <summary>
/// Finds the local Steam install and reads its library folders + installed
/// app manifests directly from disk (no Steam Web API / no running Steam
/// required). This is the same approach Playnite, LaunchBox, etc. use.
///
/// We deliberately never shell out to Steam here — scanning is pure file
/// reads, launching later will go through "steam://rungameid/{appid}" so
/// Steam's own client handles DRM/overlay/updates correctly.
/// </summary>
public sealed class SteamLibraryScanner : ISteamLibraryScanner
{
    // Apps that show up in appmanifest_*.acf but aren't games a player would
    // want tiled in the library. Matched by name, case-insensitive substring.
    // Heuristic for v1 — revisit with an explicit appid denylist if this
    // over/under-filters on a real library.
    private static readonly string[] NonGameNameHints =
    {
        "steamworks common redistributables",
        "steam linux runtime",
        "proton ",
        "steam controller configs",
    };

    private readonly string? _steamRoot;

    public SteamLibraryScanner(string? steamRootOverride = null)
    {
        _steamRoot = steamRootOverride ?? FindSteamRoot();
    }

    public bool IsSteamInstalled => _steamRoot is not null;

    /// <summary>Pasta da Steam neste PC (ou null) — usada também pelo SteamAccountDetector.</summary>
    public static string? LocateSteamRoot() => FindSteamRoot();

    /// <summary>v0.18: todas as bibliotecas da Steam (raiz + libraryfolders.vdf) — usado pra achar steamapps\shadercache.</summary>
    public static IReadOnlyList<string> LocateLibraryFolders()
    {
        var root = FindSteamRoot();
        if (root is null) return Array.Empty<string>();
        var result = new List<string>();
        try
        {
            foreach (var folder in GetLibraryFolders(root)) result.Add(folder);
        }
        catch (Exception)
        {
            if (result.Count == 0) result.Add(root);
        }
        return result;
    }

    public IReadOnlyList<GameEntry> ScanInstalledGames()
    {
        var results = new List<GameEntry>();
        if (_steamRoot is null) return results;

        foreach (var libraryPath in GetLibraryFolders(_steamRoot))
        {
            var steamappsDir = Path.Combine(libraryPath, "steamapps");
            if (!Directory.Exists(steamappsDir)) continue;

            foreach (var manifestPath in Directory.EnumerateFiles(steamappsDir, "appmanifest_*.acf"))
            {
                var entry = TryParseManifest(manifestPath, libraryPath);
                if (entry is not null && !results.Any(r => r.Id == entry.Id)) results.Add(entry);
            }
        }

        return results;
    }

    /// <summary>
    /// Ver ISteamLibraryScanner.ScanActiveDownloads. Reaproveita o mesmo
    /// GetLibraryFolders/varredura de appmanifest_*.acf de
    /// ScanInstalledGames acima, só muda o que extrai de cada manifesto.
    /// </summary>
    /// <summary>0.32: diagnóstico dos downloads no log do launcher (o App liga no DebugLog).</summary>
    public static Action<string>? Log { get; set; }
    private static string? _lastDownloadsNote;

    public IReadOnlyList<DownloadProgressInfo> ScanActiveDownloads()
    {
        var results = new List<DownloadProgressInfo>();
        if (_steamRoot is null) { Note("Steam não encontrada — sem acompanhamento de downloads."); return results; }
        var log = SteamContentLog.Read(_steamRoot);
        var libraries = 0;
        var manifests = 0;

        foreach (var libraryPath in GetLibraryFolders(_steamRoot))
        {
            var steamappsDir = Path.Combine(libraryPath, "steamapps");
            if (!Directory.Exists(steamappsDir)) continue;
            libraries++;

            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(steamappsDir, "appmanifest_*.acf").ToList(); }
            catch (Exception ex) { Note($"Biblioteca '{libraryPath}' ilegível: {ex.GetType().Name}"); continue; }
            foreach (var manifestPath in files)
            {
                manifests++;
                // 0.32 (15/12, SSD novo): um manifesto sendo escrito pela Steam derrubava a lista inteira.
                try
                {
                    var progress = TryParseDownloadProgress(manifestPath, log, steamappsDir);
                    if (progress is not null) results.Add(progress);
                }
                catch (Exception ex) { Note($"Manifesto ignorado ({Path.GetFileName(manifestPath)}): {ex.GetType().Name}"); }
            }
        }

        var active = log?.Count(kv => kv.Value.Phase is SteamContentLog.Phase.Downloading or SteamContentLog.Phase.Updating or SteamContentLog.Phase.Queued or SteamContentLog.Phase.Paused) ?? 0;
        Note($"Steam em '{_steamRoot}': {libraries} biblioteca(s), {manifests} manifesto(s), log da Steam {(log is null ? "não lido" : $"com {active} app(s) baixando/atualizando/na fila")} → {results.Count} na lista: {string.Join(", ", results.Select(r => $"{r.Title} ({r.Phase})"))}");

        // O que a Steam está mexendo agora vem primeiro; o resto fica "Na fila", na ordem do log.
        return results
            .OrderBy(r => r.Phase is "Baixando" or "Atualizando arquivos" ? 0 : r.Phase == "Pausado" ? 1 : 2)
            .ThenBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// `BytesDownloaded`/`BytesToDownload` são campos que a própria Steam
    /// escreve no manifesto ENQUANTO está baixando/atualizando esse app —
    /// `BytesToDownload` existe e é maior que `BytesDownloaded` só durante
    /// esse período; depois de completo os dois ficam iguais (ou o campo
    /// desaparece). Deliberadamente NÃO interpretamos o bitmask
    /// `StateFlags` (também presente no manifesto) pra decidir isso — os
    /// bits exatos variam entre versões do cliente Steam e não são
    /// documentados oficialmente, enquanto comparar os dois Bytes é um
    /// sinal simples e estável.
    /// </summary>
    /// <summary>Escreve só quando muda (a varredura roda a cada poucos segundos).</summary>
    private static void Note(string text)
    {
        if (text == _lastDownloadsNote) return;
        _lastDownloadsNote = text;
        try { Log?.Invoke("[DOWNLOADS] " + text); } catch { }
    }

    private static DownloadProgressInfo? TryParseDownloadProgress(string manifestPath,
        Dictionary<string, SteamContentLog.AppStatus>? log = null, string? steamappsDir = null)
    {
        VdfNode root;
        try
        {
            root = VdfParser.ParseFile(manifestPath);
        }
        catch (IOException)
        {
            return null;
        }

        var appState = root["AppState"];
        if (appState is null) return null;

        var name = appState.GetString("name");
        if (string.IsNullOrWhiteSpace(name)) return null;
        var appId = appState.GetString("appid");

        long.TryParse(appState.GetString("BytesDownloaded"), out var bytesDownloaded);
        long.TryParse(appState.GetString("BytesToDownload"), out var bytesToDownload);
        long.TryParse(appState.GetString("BytesStaged"), out var bytesStaged);
        long.TryParse(appState.GetString("BytesToStage"), out var bytesToStage);

        SteamContentLog.AppStatus? live = null;
        if (appId is not null) log?.TryGetValue(appId, out live);

        var downloadPending = bytesToDownload > 0 && bytesDownloaded < bytesToDownload;
        var stagePending = bytesToStage > 0 && bytesStaged < bytesToStage;
        var liveRunning = live?.Phase is SteamContentLog.Phase.Downloading or SteamContentLog.Phase.Updating or SteamContentLog.Phase.Paused or SteamContentLog.Phase.Queued;
        // 0.31: a Steam terminou segundo o log → não é mais download, mesmo com o .acf ainda velho.
        if (live?.Phase == SteamContentLog.Phase.Finished) return null;
        if (!downloadPending && !stagePending && !liveRunning) return null;

        // Totais do log quando o .acf ainda não foi regravado.
        if (bytesToDownload <= 0 && live?.DownloadTotal is > 0) bytesToDownload = live.DownloadTotal.Value;
        if (bytesToStage <= 0 && live?.StageTotal is > 0) bytesToStage = live.StageTotal.Value;

        // Ao vivo: a Steam escreve os arquivos novos em steamapps/downloading/<appid> enquanto baixa.
        double? liveDownloadPct = null;
        if (steamappsDir is not null && appId is not null && bytesToStage > 0)
        {
            try
            {
                var dir = Path.Combine(steamappsDir, "downloading", appId);
                if (Directory.Exists(dir))
                {
                    long size = 0;
                    foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                        try { size += new FileInfo(f).Length; } catch { }
                    liveDownloadPct = Math.Clamp((double)size / bytesToStage * 100.0, 0, 100);
                }
            }
            catch { }
        }

        var downloadPct = bytesToDownload > 0 ? Math.Clamp((double)bytesDownloaded / bytesToDownload * 100.0, 0, 100) : 0;
        if (liveDownloadPct is { } lp && lp > downloadPct) downloadPct = lp;
        var stagePct = bytesToStage > 0 ? Math.Clamp((double)bytesStaged / bytesToStage * 100.0, 0, 100) : 0;

        string phase;
        double percent;
        switch (live?.Phase)
        {
            case SteamContentLog.Phase.Updating:
                phase = "Atualizando arquivos"; percent = stagePct; break;
            case SteamContentLog.Phase.Downloading:
                phase = "Baixando"; percent = downloadPct; break;
            case SteamContentLog.Phase.Queued:
                phase = "Na fila"; percent = downloadPending ? downloadPct : stagePct; break;
            case SteamContentLog.Phase.Paused:
                phase = "Pausado"; percent = downloadPending ? downloadPct : stagePct; break;
            default:
                // Sem notícia no log: se já baixou tudo e falta aplicar, está atualizando; se nada andou, está na fila.
                if (!downloadPending && stagePending) { phase = "Atualizando arquivos"; percent = stagePct; }
                else if (bytesDownloaded <= 0 && (liveDownloadPct ?? 0) <= 0) { phase = "Na fila"; percent = 0; }
                else { phase = "Baixando"; percent = downloadPct; }
                break;
        }

        return new DownloadProgressInfo
        {
            Title = name,
            AppId = appId,
            Phase = phase,
            Source = GameSource.Steam,
            PercentComplete = percent,
            BytesDownloaded = bytesDownloaded,
            BytesToDownload = bytesToDownload,
        };
    }

    private static GameEntry? TryParseManifest(string manifestPath, string libraryPath)
    {
        VdfNode root;
        try
        {
            root = VdfParser.ParseFile(manifestPath);
        }
        catch (IOException)
        {
            // Manifest can be mid-write if Steam is updating something; skip and
            // pick it up on the next scan rather than failing the whole pass.
            return null;
        }

        var appState = root["AppState"];
        if (appState is null) return null;

        var appIdText = appState.GetString("appid");
        var name = appState.GetString("name");
        var installDir = appState.GetString("installdir");

        if (string.IsNullOrWhiteSpace(appIdText) ||
            string.IsNullOrWhiteSpace(name) ||
            !uint.TryParse(appIdText, out var appId))
        {
            return null;
        }

        if (NonGameNameHints.Any(hint => name.Contains(hint, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var installPath = string.IsNullOrWhiteSpace(installDir)
            ? null
            : Path.Combine(libraryPath, "steamapps", "common", installDir);

        return new GameEntry
        {
            Id = $"steam_{appId}",
            Title = name,
            Source = GameSource.Steam,
            SteamAppId = appId,
            InstallDirectory = installPath,
        };
    }

    /// <summary>
    /// Reads steamapps/libraryfolders.vdf to get every drive/folder the user
    /// has added as a Steam library, including the default one under the
    /// Steam install itself.
    /// </summary>
    private static string CanonicalPath(string path)
    {
        // No Linux ~/.steam/steam é symlink para ~/.local/share/Steam: sem resolver,
        // a mesma biblioteca era varrida duas vezes (jogos duplicados).
        try
        {
            var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
            var target = Directory.ResolveLinkTarget(full, returnFinalTarget: true);
            return (target?.FullName ?? full).TrimEnd(Path.DirectorySeparatorChar);
        }
        catch { return path; }
    }

    private static IEnumerable<string> GetLibraryFolders(string steamRoot)
    {
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var f in GetLibraryFoldersRaw(steamRoot))
            if (seen.Add(CanonicalPath(f))) yield return f;
    }

    private static IEnumerable<string> GetLibraryFoldersRaw(string steamRoot)
    {
        yield return steamRoot;

        var libraryFoldersVdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(libraryFoldersVdf)) yield break;

        VdfNode root;
        try
        {
            root = VdfParser.ParseFile(libraryFoldersVdf);
        }
        catch (IOException)
        {
            yield break;
        }

        var libraryFolders = root["libraryfolders"];
        if (libraryFolders is null) yield break;

        foreach (var (_, entry) in libraryFolders.Children)
        {
            var path = entry.GetString("path");
            if (!string.IsNullOrWhiteSpace(path) &&
                !string.Equals(path, steamRoot, StringComparison.OrdinalIgnoreCase))
            {
                yield return path;
            }
        }
    }

    /// <summary>
    /// Checks the usual default install locations. We avoid touching the
    /// Windows registry here on purpose (it would need the extra
    /// Microsoft.Win32.Registry package) — if none of these hit, the caller
    /// should fall back to asking the user to point at their Steam folder.
    /// 
    /// v1.0.0 (Linux prep): Adicionado suporte a caminhos Linux e Steam Deck.
    /// </summary>
    private static string? FindSteamRoot()
    {
        var candidates = new List<string>();

        if (OperatingSystem.IsWindows())
        {
            var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            if (!string.IsNullOrEmpty(programFilesX86))
            {
                candidates.Add(Path.Combine(programFilesX86, "Steam"));
            }

            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrEmpty(programFiles))
            {
                candidates.Add(Path.Combine(programFiles, "Steam"));
            }

            // Handhelds are frequently set up with Steam on a second drive to
            // save space on the OS drive — check the common drive letters too.
            foreach (var drive in new[] { "D", "E", "F" })
            {
                candidates.Add($@"{drive}:\SteamLibrary");
                candidates.Add($@"{drive}:\Steam");
            }

            // No Windows, procura pelo steam.exe
            return candidates.FirstOrDefault(c => File.Exists(Path.Combine(c, "steam.exe")));
        }
        else if (OperatingSystem.IsLinux())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            
            // Caminhos padrão do Linux (Desktop e Steam Deck)
            candidates.Add(Path.Combine(home, ".steam", "steam"));
            candidates.Add(Path.Combine(home, ".local", "share", "Steam"));
            
            // Versão Flatpak do Steam (comum em distros como Fedora e Bazzite)
            candidates.Add(Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam"));

            // No Linux, verificamos se a pasta "steamapps" existe. 
            // Se existir, achamos a raiz da Steam!
            return candidates.FirstOrDefault(c => Directory.Exists(Path.Combine(c, "steamapps")));
        }

        return null;
    }
}