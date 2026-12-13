using HandheldLauncher.Core.Services.SessionDiary;
using Xunit;

namespace HandheldLauncher.Core.Tests;

public class GameInsightTests
{
    private static SessionRecord S(int day, params (int W, double Fps, int Sec)[] buckets) => new()
    {
        GameId = "dg", Title = "Days Gone", StartedUtc = new DateTime(2026, 12, day, 12, 0, 0, DateTimeKind.Utc),
        AvgFps = 32, LowFps = 27,
        FpsByTdp = buckets.Select(b => new TdpFpsBucket { Watts = b.W, AvgFps = b.Fps, Seconds = b.Sec }).ToList(),
    };

    [Fact]
    public void NeedsTwoSessions()
    {
        Assert.Null(GameInsight.Build(new[] { S(1, (20, 31, 600)) }, 35));
    }

    [Fact]
    public void FindsBestTargetPlateauAndStability()
    {
        var sessions = new[]
        {
            S(1, (15, 24, 600), (18, 31, 900), (22, 34, 900), (28, 35, 900)),
            S(2, (18, 31, 600), (25, 34.5, 600), (35, 35, 900)),
        };
        var i = GameInsight.Build(sessions, 35)!;
        Assert.Equal(30, i.TargetFps);
        Assert.Equal(18, i.Watts);
        Assert.NotNull(i.PlateauWatts);
        Assert.Equal("estável", i.Stability);
        Assert.StartsWith("30 FPS com ~18 W", i.Text);
        Assert.Contains("quase não ganha FPS", i.Text);
    }

    [Fact]
    public void SuggestsLosslessWhenAmdCannotHelpAndRsrOnHighResolution()
    {
        var a = S(1, (35, 28, 900), (30, 27, 900));
        var b = S(2, (35, 28, 900));
        foreach (var x in new[] { a, b }) { x.AvgFps = 28; x.LowFps = 20; x.FrameGen = "amd"; x.Resolution = "2560x1440"; x.NativeResolution = "2560x1440"; }
        var i = GameInsight.Build(new[] { a, b }, 35)!;
        Assert.Equal("lossless", i.SuggestedAction);
        Assert.Contains(i.Suggestions, s => s.Action == "rsr1080");
        Assert.Contains("experimente:", i.Text);
    }

    private static SessionRecord[] LowFpsOff()
    {
        var a = S(1, (35, 30, 900), (30, 29, 900));
        var b = S(2, (35, 30, 900));
        foreach (var x in new[] { a, b }) { x.AvgFps = 30; x.LowFps = 26; x.FrameGen = "off"; }
        return new[] { a, b };
    }

    [Fact]
    public void PrefersGameFrameGen_ThenNative_ThenLosslessOnlyIfInstalled()
    {
        var low = LowFpsOff();
        Assert.Equal("game", GameInsight.Build(low, 35, new FrameGenOptions("amd", true, "fsr3"))!.SuggestedAction);
        Assert.Equal("lossless", GameInsight.Build(low, 35, new FrameGenOptions("amd", true, null))!.SuggestedAction);
        Assert.Null(GameInsight.Build(low, 35, new FrameGenOptions("amd", false, null))!.SuggestedAction);
        // DLSS do jogo não serve numa AMD
        Assert.Equal("lossless", GameInsight.Build(low, 35, new FrameGenOptions("amd", true, "dlss"))!.SuggestedAction);

        var mid = LowFpsOff();
        foreach (var x in mid) x.AvgFps = 50;
        Assert.Equal("amd", GameInsight.Build(mid, 35, new FrameGenOptions("amd", true, null))!.SuggestedAction);
        Assert.Equal("nvidia", GameInsight.Build(mid, 35, new FrameGenOptions("nvidia", true, null))!.SuggestedAction);
        Assert.Equal("game", GameInsight.Build(mid, 35, new FrameGenOptions("nvidia", false, "dlss"))!.SuggestedAction);
    }

    [Fact]
    public void DetectsInGameFrameGenFromFiles()
    {
        Assert.Equal("fsr3", FrameGenOptions.InGameFromFileNames(new[] { @"x\nvngx_dlssg.dll", @"y\amd_fidelityfx_dx12.dll" }));
        Assert.Equal("dlss", FrameGenOptions.InGameFromFileNames(new[] { "bin/nvngx_dlssg.dll" }));
        Assert.Null(FrameGenOptions.InGameFromFileNames(new[] { "game.exe", "nvngx_dlss.dll" }));
    }

    [Fact]
    public void InGameFrameGen_UsesOnlyThoseSessions_AndSuggestsNoOtherGenerator()
    {
        var off1 = S(1, (35, 30, 900)); var off2 = S(2, (35, 30, 900));
        var g1 = S(3, (28, 60, 900)); var g2 = S(4, (28, 60, 900));
        foreach (var x in new[] { off1, off2 }) { x.AvgFps = 30; x.LowFps = 26; x.FrameGen = "off"; }
        foreach (var x in new[] { g1, g2 }) { x.AvgFps = 60; x.LowFps = 52; x.FrameGen = "game"; }
        var i = GameInsight.Build(new[] { off1, off2, g1, g2 }, 35)!;
        Assert.Equal(2, i.Sessions);   // só as partidas com a geração do jogo
        Assert.Contains("geração de quadros do jogo", i.Text);
        Assert.DoesNotContain(i.Suggestions, s => s.Action is "amd" or "lossless" or "game");
    }
}
