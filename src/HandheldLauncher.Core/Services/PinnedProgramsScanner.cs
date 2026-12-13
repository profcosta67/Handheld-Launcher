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
        ("claude", "Claude", [@"%LocalAppData%\AnthropicClaude\claude.exe", @"%LocalAppData%\Programs\Claude\Claude.exe", @"%ProgramFiles%\Claude\Claude.exe",
            @"%AppData%\Microsoft\Windows\Start Menu\Programs\Anthropic\Claude.lnk", @"%AppData%\Microsoft\Windows\Start Menu\Programs\Claude.lnk", @"%ProgramData%\Microsoft\Windows\Start Menu\Programs\Claude.lnk"], "https://claude.ai/download"),
        ("explorer", "Explorador de Arquivos", [@"%WinDir%\explorer.exe"], null),
    ];

    private readonly Func<string, bool> _fileExists;
    private readonly Func<string, string> _expand;

    public PinnedProgramsScanner() : this(File.Exists, Environment.ExpandEnvironmentVariables) { }

    /// <summary>Para testes: existência de arquivo e expansão de variáveis controladas.</summary>
    public PinnedProgramsScanner(Func<string, bool> fileExists, Func<string, string> expand)
    {
        _fileExists = fileExists;
        _expand = expand;
    }

    public IReadOnlyList<GameEntry> ScanInstalledGames()
    {
        if (!OperatingSystem.IsWindows() && _fileExists == File.Exists) return Array.Empty<GameEntry>();
        var list = new List<GameEntry>();
        foreach (var (key, title, paths, downloadUrl) in Candidates)
        {
            var found = paths.Select(_expand).FirstOrDefault(p => !p.Contains('%') && _fileExists(p));
            if (found is null)
            {
                // 0.31 (pedido de 13/12): aparece mesmo sem instalar; abrir leva à página oficial de download
                if (downloadUrl is null) continue;
                list.Add(new GameEntry
                {
                    Id = IdPrefix + key,
                    Title = title,
                    Source = GameSource.Manual,
                    LaunchUri = downloadUrl,
                    IsApplication = true,
                    IsOwnedNotInstalled = true,
                });
                continue;
            }
            var isShortcut = found.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);
            list.Add(new GameEntry
            {
                Id = IdPrefix + key,
                Title = title,
                Source = GameSource.Manual,
                ExecutablePath = isShortcut ? null : found,
                LaunchUri = isShortcut ? found : null,
                WorkingDirectory = isShortcut ? null : Path.GetDirectoryName(found),
                IsApplication = true,
            });
        }
        return list;
    }
}
