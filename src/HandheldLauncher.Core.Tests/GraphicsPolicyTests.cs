using HandheldLauncher.Core.Services.Graphics;
using Xunit;

namespace HandheldLauncher.Core.Tests;

public class GraphicsPolicyTests
{
    private static readonly GraphicsState Empty = new();

    [Fact]
    public void OnlyOneFrameGenerator()
    {
        var s = Empty with { FrameGen = FrameGenSource.Lossless };
        var d = GraphicsPolicy.Request(s, GraphicsFeature.FrameGen, true, FrameGenSource.Amd);
        Assert.True(d.Allowed);
        Assert.Equal(FrameGenSource.Amd, d.State.FrameGen);
        Assert.Single(d.Notes);
    }

    [Fact]
    public void GameOwnFrameGenBlocksBoth()
    {
        var s = Empty with { GameFrameGen = true };
        Assert.False(GraphicsPolicy.Request(s, GraphicsFeature.FrameGen, true, FrameGenSource.Amd).Allowed);
        Assert.False(GraphicsPolicy.Request(s, GraphicsFeature.FrameGen, true, FrameGenSource.Lossless).Allowed);
        Assert.True(GraphicsPolicy.Request(s, GraphicsFeature.FrameGen, false).Allowed);
    }

    [Fact]
    public void OneUpscalerOnly()
    {
        var withRsr = Empty with { Rsr = true };
        var d = GraphicsPolicy.Request(withRsr, GraphicsFeature.FrameGen, true, FrameGenSource.Lossless);
        Assert.False(d.State.Rsr);
        Assert.False(GraphicsPolicy.Request(Empty with { FrameGen = FrameGenSource.Lossless }, GraphicsFeature.Rsr, true).Allowed);
        Assert.True(GraphicsPolicy.Request(Empty with { FrameGen = FrameGenSource.Amd }, GraphicsFeature.Rsr, true).Allowed);
    }

    [Fact]
    public void RsrAndFsr4AreExclusive()
    {
        Assert.False(GraphicsPolicy.Request(Empty with { Rsr = true }, GraphicsFeature.Fsr4, true).State.Rsr);
        var d = GraphicsPolicy.Request(Empty with { Fsr4 = true }, GraphicsFeature.Rsr, true);
        Assert.True(d.State.Rsr);
        Assert.False(d.State.Fsr4);
    }

    [Fact]
    public void SharpeningAndRsrDoNotStack()
    {
        var d = GraphicsPolicy.Request(Empty with { Sharpening = true }, GraphicsFeature.Rsr, true);
        Assert.True(d.State.Rsr);
        Assert.False(d.State.Sharpening);
        Assert.False(GraphicsPolicy.Request(Empty with { Rsr = true }, GraphicsFeature.Sharpening, true).Allowed);
    }

    [Fact]
    public void OneFpsLimiterOnly()
    {
        Assert.False(GraphicsPolicy.Request(Empty with { SmartFpsLimit = true }, GraphicsFeature.Chill, true).State.SmartFpsLimit);
        Assert.False(GraphicsPolicy.Request(Empty with { Chill = true }, GraphicsFeature.SmartFpsLimit, true).State.Chill);
    }

    [Fact]
    public void AntiLagNeverConflicts()
    {
        var d = GraphicsPolicy.Request(Empty with { FrameGen = FrameGenSource.Amd, Chill = true }, GraphicsFeature.AntiLag, true);
        Assert.True(d.Allowed);
        Assert.Empty(d.Notes);
    }
}

public class GameFrameGenDetectorTests
{
    [Fact]
    public void ReadsPortIni()
    {
        Assert.True(GameFrameGenDetector.FromText("[graphics]\nfps60 = 0\nframegen = 1\n"));
        Assert.False(GameFrameGenDetector.FromText("framegen=0\r\nvsync=fifo\r\n"));
        Assert.Null(GameFrameGenDetector.FromText("vsync=fifo\n; framegen=1\n"));
        Assert.True(GameFrameGenDetector.FromText("Frame_Generation = \"true\" # comentário"));
    }

    [Fact]
    public void ScansFolder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "hl-fg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Assert.Null(GameFrameGenDetector.Scan(dir));
            File.WriteAllText(Path.Combine(dir, "larecomp.ini"), "framegen=0\n");
            Assert.False(GameFrameGenDetector.Scan(dir));
            File.WriteAllText(Path.Combine(dir, "extra.cfg"), "framegen=1\n");
            Assert.True(GameFrameGenDetector.Scan(dir));
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class FrameGenHudTests
{
    [Fact]
    public void OffShowsNothing() => Assert.Null(FrameGenHud.Describe(FrameGenSource.Off, 30, 60));

    [Fact]
    public void GameFrameGenEstimatesBaseFromMeasuredOutput()
    {
        Assert.Equal("Jogo ~22→43", FrameGenHud.DescribeGame(43.4).Text);
        Assert.Equal("Jogo ON", FrameGenHud.DescribeGame(null).Text);
        Assert.False(FrameGenHud.DescribeGame(43.4).Warning);
    }

    [Fact]
    public void LosslessMeasured()
    {
        Assert.Equal("LS 30→60", FrameGenHud.Describe(FrameGenSource.Lossless, 30.2, 59.8)!.Text);
        var notGenerating = FrameGenHud.Describe(FrameGenSource.Lossless, 30, 31)!;
        Assert.True(notGenerating.Warning);
        Assert.Contains("sem gerar", notGenerating.Text);
        Assert.Equal("LS ON 30→?", FrameGenHud.Describe(FrameGenSource.Lossless, 30, null)!.Text);
    }

    [Fact]
    public void AmdMeasuredOrEstimated()
    {
        Assert.Equal("AMD 30→58", FrameGenHud.Describe(FrameGenSource.Amd, 30, 58)!.Text);
        Assert.Equal("AMD 30→~60", FrameGenHud.Describe(FrameGenSource.Amd, 30, 30)!.Text);
        Assert.Equal("AMD 30→~60", FrameGenHud.Describe(FrameGenSource.Amd, 30, null)!.Text);
        Assert.Equal("AMD ON", FrameGenHud.Describe(FrameGenSource.Amd, null, null)!.Text);
    }

    [Fact]
    public void AmdMeasuredByDriverEvents()
    {
        Assert.Equal("AMD 25→50", FrameGenHud.Describe(FrameGenSource.Amd, 25, 50, outputMeasured: true)!.Text);
        var none = FrameGenHud.Describe(FrameGenSource.Amd, 25, 25, outputMeasured: true)!;
        Assert.True(none.Warning);
        Assert.Contains("sem gerar", none.Text);
    }
}
