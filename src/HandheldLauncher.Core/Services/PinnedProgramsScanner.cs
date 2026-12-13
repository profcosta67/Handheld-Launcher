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

    /// <summary>(chave, título, caminhos possíveis com variáveis de ambiente).</summary>
    internal static readonly (string Key, string Title, string[] Paths)[] Candidates =
    [
        ("steam", "Steam", [@"%ProgramFiles(x86)%\Steam\steam.exe", @"%ProgramFiles%\Steam\steam.exe"]),
        ("epic", "Epic Games Launcher", [@"%ProgramFiles(x86)%\Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe", @"%ProgramFiles%\Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe"]),
        ("gog", "GOG Galaxy", [@"%ProgramFiles(x86)%\GOG Galaxy\GalaxyClient.exe", @"%ProgramFiles%\GOG Galaxy\GalaxyClient.exe"]),
        ("ea", "EA app", [@"%ProgramFiles%\Electronic Arts\EA Desktop\EA Desktop\EADesktop.exe"]),
        ("ubisoft", "Ubisoft Connect", [@"%ProgramFiles(x86)%\Ubisoft\Ubisoft Game Launcher\UbisoftConnect.exe"]),
        ("battlenet", "Battle.net", [@"%ProgramFiles(x86)%\Battle.net\Battle.net Launcher.exe", @"%ProgramFiles%\Battle.net\Battle.net Launcher.exe"]),
        ("chrome", "Google Chrome", [@"%ProgramFiles%\Google\Chrome\Application\chrome.exe", @"%ProgramFiles(x86)%\Google\Chrome\Application\chrome.exe", @"%LocalAppData%\Google\Chrome\Application\chrome.exe"]),
        ("edge", "Microsoft Edge", [@"%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe", @"%ProgramFiles%\Microsoft\Edge\Application\msedge.exe"]),
        ("claude", "Claude", [@"%LocalAppData%\AnthropicClaude\claude.exe", @"%LocalAppData%\Programs\Claude\Claude.exe", @"%ProgramFiles%\Claude\Claude.exe"]),
        ("explorer", "Explorador de Arquivos", [@"%WinDir%\explorer.exe"]),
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
        foreach (var (key, title, paths) in Candidates)
        {
            var exe = paths.Select(_expand).FirstOrDefault(p => !p.Contains('%') && _fileExists(p));
            if (exe is null) continue;
            list.Add(new GameEntry
            {
                Id = IdPrefix + key,
                Title = title,
                Source = GameSource.Manual,
                ExecutablePath = exe,
                WorkingDirectory = Path.GetDirectoryName(exe),
                IsApplication = true,
            });
        }
        return list;
    }
}
