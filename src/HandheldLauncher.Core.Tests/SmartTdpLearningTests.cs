using HandheldLauncher.Core.Services.SmartTdp;
using Xunit;

namespace HandheldLauncher.Core.Tests;

public class SmartTdpLearningTests
{
    private static void Note(SmartTdpLearning l, int watts, double fps, int samples)
    {
        for (var i = 0; i < samples; i++) l.Note(watts, fps);
    }

    [Fact]
    public void LightSceneIsNotLearnedAfterHeavyScenesFailedWithMorePower()
    {
        var l = new SmartTdpLearning(30, null);
        Note(l, 35, 23, 200);              // Lumiose: 23 FPS no teto
        Note(l, 9, 30, 40);                // cena leve
        Assert.Null(l.ValueToStore(9));
    }

    [Fact]
    public void LightGameIsStillLearned()
    {
        var l = new SmartTdpLearning(60, null);
        Note(l, 20, 60, 200);
        Note(l, 11, 52, 5);                // o teste que falhou logo abaixo
        Assert.Equal(12, l.ValueToStore(12));
    }

    [Fact]
    public void PausesAndReplaysLockedAtHalfTheTargetDoNotBlock()
    {
        var l = new SmartTdpLearning(60, null);
        Note(l, 32, 30, 300);              // EA FC: replay travado em 30
        Assert.Equal(18, l.ValueToStore(18));
    }

    [Fact]
    public void FailuresAtOrNearTheCandidateDoNotBlock()
    {
        var l = new SmartTdpLearning(30, null);
        Note(l, 20, 25, 100);
        Assert.Equal(20, l.ValueToStore(20));
    }

    [Fact]
    public void LightSceneSavedFirstIsUndoneByTheHeavyOne()
    {
        var l = new SmartTdpLearning(30, null);
        Note(l, 9, 30, 60);
        Assert.Equal(9, l.ValueToStore(9));
        Assert.False(l.ShouldUndo(9, out _));
        Note(l, 35, 23, 200);
        Assert.True(l.ShouldUndo(9, out var restore));
        Assert.Null(restore);
    }

    [Fact]
    public void UndoRestoresTheOldValueWhenItStillHolds()
    {
        var l = new SmartTdpLearning(30, 33);
        Note(l, 35, 23, 200);
        Assert.True(l.ShouldUndo(30, out var restore));
        Assert.Equal(33, restore);
        Assert.False(l.ShouldUndo(33, out _));
    }

    [Fact]
    public void HeavyGameFarBelowTheTargetCountsAsProof()
    {
        var l = new SmartTdpLearning(60, null);
        Note(l, 35, 36, 200);
        Assert.Null(l.ValueToStore(9));
    }

    [Fact]
    public void ScatteredDropsInALongSessionDoNotBlock()
    {
        var l = new SmartTdpLearning(60, null);
        Note(l, 20, 48, 40);
        Note(l, 12, 60, 3000);
        Assert.Equal(12, l.ValueToStore(12));
    }

    [Fact]
    public void AWholeLightSessionLowersTheOldValueOnlyALittle()
    {
        var l = new SmartTdpLearning(30, 24);
        Assert.Equal(21, l.ValueToStore(9));
        Assert.Equal(26, l.ValueToStore(26));
    }
}
