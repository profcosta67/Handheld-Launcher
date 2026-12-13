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

        Assert.Equal(new[] { "pinned_steam", "pinned_claude", "pinned_explorer" }, games.Select(g => g.Id));
        Assert.All(games, g => Assert.True(g.IsApplication));
        Assert.All(games, g => Assert.True(PinnedProgramsScanner.IsPinned(g)));
        Assert.Equal("Explorador de Arquivos", games[2].Title);
    }

    [Fact]
    public void UnexpandedVariable_IsIgnored()
    {
        var games = new PinnedProgramsScanner(_ => true, p => p).ScanInstalledGames();
        Assert.Empty(games);
    }
}
