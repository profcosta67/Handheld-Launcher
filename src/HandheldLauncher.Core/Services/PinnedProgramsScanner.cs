using HandheldLauncher.Core.Models;

namespace HandheldLauncher.Core.Services;

/// <summary>
/// 0.31 (pedido de 13/12): atalhos fixos na aba Programas — os aplicativos das lojas (Steam, Epic,
/// GOG Galaxy, EA app, Ubisoft Connect, Battle.net), navegadores (Chrome, Edge), o Claude e o
/// Explorador de Arquivos. Só aparecem os que existem neste PC; não dá para editar nem excluir
/// (o Id começa com <see cref="IdPrefix"/>). Se a pessoa já tiver adicionado o mesmo programa à mão,
/// a entrada dela vence (a biblioteca descarta a fixa repetida).
/// </summary>
public sealed class PinnedProgramsScanner : IStoreLibraryScanner
{
    public const string IdPrefix = "pinned_";

    public static bool IsPinned(GameEntry game) => game.Id.StartsWith(IdPrefix, StringComparison.Ordinal);

    /// <summary>
    /// (chave, título, caminhos possíveis com variáveis de ambiente, página oficial de download).
    /// Caminho terminado em .lnk (atalho do Menu Iniciar) abre pelo Windows — cobre instalações
    /// fora das pastas de sempre.
    /// </summary>
    internal static readonly (string Key, string Title, string[] Paths, string? DownloadUrl)[] Candidates =
    [
        ("steam", "Steam", [@"%ProgramFiles(x86)%\Steam\steam.exe", @"%ProgramFiles%\Steam\steam.exe"], "https://store.steampowered.com/about/"),
        ("epic", "Epic Games Launcher", [@"%ProgramFiles(x86)%\Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe", @"%ProgramFiles%\Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe", @"%ProgramData%\Microsoft\Windows\Start Menu\Programs\Epic Games Launcher.lnk"], "https://store.epicgames.com/download"),
        ("gog", "GOG Galaxy", [@"%ProgramFiles(x86)%\GOG Galaxy\GalaxyClient.exe", @"%ProgramFiles%\GOG Galaxy\GalaxyClient.exe"], "https://www.gog.com/galaxy"),
        ("ea", "EA app", [@"%ProgramFiles%\Electronic Arts\EA Desktop\EA Desktop\EADesktop.exe"], "https://www.ea.com/ea-app"),
        ("ubisoft", "Ubisoft Connect", [@"%ProgramFiles(x86)%\Ubisoft\Ubisoft Game Launcher\UbisoftConnect.exe"], "https://ubisoftconnect.com/"),
        ("battlenet", "Battle.net", [@"%ProgramFiles(x86)%\Battle.net\Battle.net Launcher.exe", @"%ProgramFiles%\Battle.net\Battle.net Launcher.exe"], "https://download.battle.net/"),
        ("chrome", "Google Chrome", [@"%ProgramFiles%\Google\Chrome\Application\chrome.exe", @"%ProgramFiles(x86)%\Google\Chrome\Application\chrome.exe", @"%LocalAppData%\Google\Chrome\Application\chrome.exe"], "https://www.google.com/chrome/"),
        ("edge", "Microsoft Edge", [@"%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe", @"%ProgramFiles%\Microsoft\Edge\Application\msedge.exe"], "https://www.microsoft.com/edge/download"),
        ("claude", "Claude", ["appx:Claude_pzs8sxrjxfjjc!Claude", @"%LocalAppData%\AnthropicClaude\claude.exe", @"%LocalAppData%\Programs\Claude\Claude.exe", @"%ProgramFiles%\Claude\Claude.exe",
            @"%AppData%\Microsoft\Windows\Start Menu\Programs\Anthropic\Claude.lnk", @"%AppData%\Microsoft\Windows\Start Menu\Programs\Claude.lnk", @"%ProgramData%\Microsoft\Windows\Start Menu\Programs\Claude.lnk"], "https://claude.ai/download"),
        ("explorer", "Explorador de Arquivos", [@"%WinDir%\explorer.exe"], null),
    ];

    /// <summary>Programas com arte fixa do próprio launcher (não personalizável): grid, hero, ícone e capa larga (sem logo, para o nome aparecer).</summary>
    public static readonly string[] FixedArtKeys = ["claude", "explorer"];

    public static bool HasFixedArt(GameEntry game) =>
        IsPinned(game) && FixedArtKeys.Contains(game.Id[IdPrefix.Length..], StringComparer.Ordinal);

    private readonly Func<string, bool> _fileExists;
    private readonly Func<string, string> _expand;
    private readonly string? _fixedArtDir;
    private readonly Func<string, string?>? _resolveAppx;

    public PinnedProgramsScanner() : this(File.Exists, Environment.ExpandEnvironmentVariables) { }

    /// <param name="fixedArtDir">Pasta com {chave}_grid/hero/logo/icon/widegrid.png.</param>
    /// <param name="resolveAppx">AppUserModelId da Microsoft Store ("Família!App", ex.: Claude_pzs8sxrjxfjjc!Claude) → o mesmo, se o pacote estiver instalado; senão null.</param>
    public PinnedProgramsScanner(string? fixedArtDir, Func<string, string?>? resolveAppx)
        : this(File.Exists, Environment.ExpandEnvironmentVariables, fixedArtDir, resolveAppx) { }

    /// <summary>Para testes: existência de arquivo e expansão de variáveis controladas.</summary>
    public PinnedProgramsScanner(Func<string, bool> fileExists, Func<string, string> expand,
        string? fixedArtDir = null, Func<string, string?>? resolveAppx = null)
    {
        _fileExists = fileExists;
        _expand = expand;
        _fixedArtDir = fixedArtDir;
        _resolveAppx = resolveAppx;
    }

    /// <summary>"appx:Família" → endereço shell:AppsFolder do app instalado (Microsoft Store), ou null.</summary>
    private string? ResolveAppx(string candidate)
    {
        if (!candidate.StartsWith("appx:", StringComparison.Ordinal) || _resolveAppx is null) return null;
        try
        {
            var aumid = _resolveAppx(candidate[5..]);
            return string.IsNullOrWhiteSpace(aumid) ? null : @"shell:AppsFolder\" + aumid;
        }
        catch { return null; }
    }

    private void ApplyFixedArt(GameEntry entry, string key)
    {
        if (_fixedArtDir is null || !FixedArtKeys.Contains(key, StringComparer.Ordinal)) return;
        string? Art(string kind)
        {
            var path = Path.Combine(_fixedArtDir, $"{key}_{kind}.png");
            return _fileExists(path) ? path : null;
        }
        entry.GridImagePath = Art("grid");
        entry.HeroImagePath = Art("hero");
        // sem logo: o logo do launcher substitui o nome, e esta arte não tem nome (vale o título)
        entry.IconImagePath = Art("icon");
        entry.WideGridImagePath = Art("widegrid");
    }

    public IReadOnlyList<GameEntry> ScanInstalledGames()
    {
        if (!OperatingSystem.IsWindows() && _fileExists == File.Exists) return Array.Empty<GameEntry>();
        var list = new List<GameEntry>();
        foreach (var (key, title, paths, downloadUrl) in Candidates)
        {
            // app da Microsoft Store (ex.: Claude): abre por shell:AppsFolder
            var appx = paths.Select(ResolveAppx).FirstOrDefault(a => a is not null);
            if (appx is not null)
            {
                var storeEntry = new GameEntry
                {
                    Id = IdPrefix + key,
                    Title = title,
                    Source = GameSource.Manual,
                    LaunchUri = appx,
                    IsApplication = true,
                };
                ApplyFixedArt(storeEntry, key);
                list.Add(storeEntry);
                continue;
            }

            var found = paths.Where(p => !p.StartsWith("appx:", StringComparison.Ordinal)).Select(_expand)
                .FirstOrDefault(p => !p.Contains('%') && _fileExists(p));
            if (found is null)
            {
                // 0.31 (pedido de 13/12): aparece mesmo sem instalar; abrir leva à página oficial de download
                if (downloadUrl is null) continue;
                var missing = new GameEntry
                {
                    Id = IdPrefix + key,
                    Title = title,
                    Source = GameSource.Manual,
                    LaunchUri = downloadUrl,
                    IsApplication = true,
                    IsOwnedNotInstalled = true,
                };
                ApplyFixedArt(missing, key);
                list.Add(missing);
                continue;
            }
            var isShortcut = found.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);
            var entry = new GameEntry
            {
                Id = IdPrefix + key,
                Title = title,
                Source = GameSource.Manual,
                ExecutablePath = isShortcut ? null : found,
                LaunchUri = isShortcut ? found : null,
                WorkingDirectory = isShortcut ? null : Path.GetDirectoryName(found),
                IsApplication = true,
            };
            ApplyFixedArt(entry, key);
            list.Add(entry);
        }
        return list;
    }
}
