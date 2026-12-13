using HandheldLauncher.Core.Services;
using Xunit;

namespace HandheldLauncher.Core.Tests;

public class PinnedProgramsScannerTests
{
    [Fact]
    public void ListsOnlyInstalledPrograms_AsFixedApplications()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\PF86\Steam\steam.exe",
            @"C:\Users\m\AppData\Local\AnthropicClaude\claude.exe",
            @"C:\Windows\explorer.exe",
        };
        string Expand(string p) => p.Replace("%ProgramFiles(x86)%", @"C:\PF86").Replace("%ProgramFiles%", @"C:\PF")
            .Replace("%LocalAppData%", @"C:\Users\m\AppData\Local").Replace("%WinDir%", @"C:\Windows");

        var games = new PinnedProgramsScanner(existing.Contains, Expand).ScanInstalledGames();

        var installed = games.Where(g => !g.IsOwnedNotInstalled).ToList();
        Assert.Equal(new[] { "pinned_steam", "pinned_claude", "pinned_explorer" }, installed.Select(g => g.Id));
        Assert.All(games, g => Assert.True(g.IsApplication));
        Assert.All(games, g => Assert.True(PinnedProgramsScanner.IsPinned(g)));
        Assert.Equal("Explorador de Arquivos", installed[2].Title);

        // os que faltam aparecem como não instalados, com a página oficial de download
        var epic = games.Single(g => g.Id == "pinned_epic");
        Assert.True(epic.IsOwnedNotInstalled);
        Assert.StartsWith("https://", epic.LaunchUri);
        Assert.Null(epic.ExecutablePath);
        Assert.Equal(10, games.Count);
    }

    [Fact]
    public void UnexpandedVariable_IsNotTreatedAsInstalled()
    {
        var games = new PinnedProgramsScanner(_ => true, p => p).ScanInstalledGames();
        Assert.All(games, g => Assert.True(g.IsOwnedNotInstalled));
    }

    [Fact]
    public void StartMenuShortcut_OpensThroughWindows()
    {
        var lnk = @"C:\Users\m\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Anthropic\Claude.lnk";
        var games = new PinnedProgramsScanner(p => p == lnk, p => p.Replace("%AppData%", @"C:\Users\m\AppData\Roaming")).ScanInstalledGames();
        var claude = games.Single(g => g.Id == "pinned_claude");
        Assert.False(claude.IsOwnedNotInstalled);
        Assert.Equal(lnk, claude.LaunchUri);
        Assert.Null(claude.ExecutablePath);
    }

    [Fact]
    public void StoreApp_AndFixedArt()
    {
        var art = @"C:\HL\Assets\Pinned";
        bool Exists(string p) => p.StartsWith(art) || p == @"C:\Windows\explorer.exe";
        var games = new PinnedProgramsScanner(Exists, p => p.Replace("%WinDir%", @"C:\Windows"), art,
            family => family == "Claude_pzs8sxrjxfjjc" ? "Claude_pzs8sxrjxfjjc!Claude" : null).ScanInstalledGames();

        var claude = games.Single(g => g.Id == "pinned_claude");
        Assert.False(claude.IsOwnedNotInstalled);
        Assert.Equal(@"shell:AppsFolder\Claude_pzs8sxrjxfjjc!Claude", claude.LaunchUri);
        Assert.True(PinnedProgramsScanner.HasFixedArt(claude));
        Assert.EndsWith("claude_grid.png", claude.GridImagePath);
        Assert.EndsWith("claude_widegrid.png", claude.WideGridImagePath);

        var explorer = games.Single(g => g.Id == "pinned_explorer");
        Assert.EndsWith("explorer_hero.png", explorer.HeroImagePath);

        var steam = games.Single(g => g.Id == "pinned_steam");
        Assert.False(PinnedProgramsScanner.HasFixedArt(steam));
        Assert.Null(steam.GridImagePath);
    }
}
