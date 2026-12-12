using HandheldLauncher.Core.Models;
using HandheldLauncher.Core.Services;
using Xunit;

namespace HandheldLauncher.Core.Tests;

public class RunningGameMatcherTests
{
    private static GameEntry G(string id, string? exe = null, string? dir = null, GameSource src = GameSource.Manual, bool app = false) =>
        new() { Id = id, Title = id, ExecutablePath = exe, InstallDirectory = dir, Source = src, IsApplication = app };

    [Fact]
    public void MatchesPortByOwnExe()
    {
        var za = G("za", exe: @"C:\Ports\Pokemon Legends Z-A\ZA Recomp\lasrecomp.exe");
        var m = RunningGameMatcher.Match(new[] { za, G("other", exe: @"C:\Games\x.exe") },
            new[] { @"C:\Windows\explorer.exe", @"c:\ports\pokemon legends z-a\za recomp\LASRECOMP.EXE" });
        Assert.Equal("za", m?.Id);
    }

    [Fact]
    public void MatchesSteamGameByInstallDirectory()
    {
        var dg = G("dg", dir: @"D:\SteamLibrary\steamapps\common\Days Gone", src: GameSource.Steam);
        var m = RunningGameMatcher.Match(new[] { dg }, new[] { @"D:\SteamLibrary\steamapps\common\Days Gone\BendGame\Binaries\Win64\DaysGone.exe" });
        Assert.Equal("dg", m?.Id);
    }

    [Fact]
    public void IgnoresHelpersApplicationsAndEmulators()
    {
        var dg = G("dg", dir: @"D:\Games\Days Gone", src: GameSource.Steam);
        var chrome = G("chrome", exe: @"C:\Program Files\Google\Chrome\Application\chrome.exe", app: true);
        Assert.Null(RunningGameMatcher.Match(new[] { dg, chrome },
            new[] { @"D:\Games\Days Gone\CrashReportClient.exe", @"C:\Program Files\Google\Chrome\Application\chrome.exe" }));
    }

    [Fact]
    public void AmbiguousOrGenericIsNotAdopted()
    {
        var a = G("a", exe: @"C:\Games\A\a.exe");
        var b = G("b", exe: @"C:\Games\B\b.exe");
        Assert.Null(RunningGameMatcher.Match(new[] { a, b }, new[] { @"C:\Games\A\a.exe", @"C:\Games\B\b.exe" }));
        var generic = G("g", dir: @"C:\Games", src: GameSource.Steam);
        Assert.Null(RunningGameMatcher.Match(new[] { generic }, new[] { @"C:\Games\Something\game.exe" }));
    }

    [Fact]
    public void NestedInstallDirPrefersMostSpecific()
    {
        var outer = G("outer", dir: @"D:\Lib\Pack", src: GameSource.Steam);
        var inner = G("inner", dir: @"D:\Lib\Pack\Inner", src: GameSource.Steam);
        Assert.Equal("inner", RunningGameMatcher.Match(new[] { outer, inner }, new[] { @"D:\Lib\Pack\Inner\bin\game.exe" })?.Id);
    }
    [Fact]
    public void EmulatorEntryWithArgumentsAndToolsAreNotAdopted()
    {
        var retro = new GameEntry { Id = "ps2", Title = "ps2", ExecutablePath = @"C:\Emu\PCSX2\pcsx2-qt.exe", LaunchArguments = "game.iso" };
        Assert.Null(RunningGameMatcher.Match(new[] { retro }, new[] { @"C:\Emu\PCSX2\pcsx2-qt.exe" }));
        var ls = G("ls", dir: @"D:\SteamLibrary\steamapps\common\Lossless Scaling", src: GameSource.Steam);
        var dg = G("dg", dir: @"D:\SteamLibrary\steamapps\common\Days Gone", src: GameSource.Steam);
        var m = RunningGameMatcher.Match(new[] { ls, dg }, new[] { (@"D:\SteamLibrary\steamapps\common\Lossless Scaling\LosslessScaling.exe", 10), (@"D:\SteamLibrary\steamapps\common\Days Gone\DaysGone.exe", 20) });
        Assert.Equal("dg", m?.Game.Id);
        Assert.Equal(20, m?.Pid);
    }
}
