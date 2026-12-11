using HandheldLauncher.Core.Services.Recipes;
using Xunit;

namespace HandheldLauncher.Core.Tests;

public class RecipeDisplayTests
{
    private static GameRecipe R(string? res, int? hz, string? key) =>
        new() { GameId = "g", TdpProfile = "Auto", Resolution = res, RefreshHz = hz, DisplayKey = key };

    [Fact]
    public void SameScreenApplies() => Assert.False(RecipeDisplay.ShouldSkip(R("1920x1200", 60, "1920x1200"), "1920x1200"));

    [Fact]
    public void OtherScreenSkips() => Assert.True(RecipeDisplay.ShouldSkip(R("1920x1200", 60, "1920x1200"), "2560x1440"));

    [Fact]
    public void OldRecipeOnDockMonitorWithOtherAspectSkips() =>
        Assert.True(RecipeDisplay.ShouldSkip(R("1920x1200", 60, null), "2560x1440"));

    [Fact]
    public void OldRecipeThatFitsSameAspectApplies() =>
        Assert.False(RecipeDisplay.ShouldSkip(R("1440x900", 60, null), "1920x1200"));

    [Fact]
    public void OldRecipeBiggerThanScreenSkips() =>
        Assert.True(RecipeDisplay.ShouldSkip(R("2560x1600", null, null), "1920x1200"));

    [Fact]
    public void UnknownScreenOrNoDisplaySettingsNeverSkips()
    {
        Assert.False(RecipeDisplay.ShouldSkip(R("1920x1200", 60, "1920x1200"), null));
        Assert.False(RecipeDisplay.ShouldSkip(R(null, null, "1920x1200"), "2560x1440"));
    }

    [Fact]
    public void PortraitReportedScreenCountsAsTheSame()
    {
        Assert.False(RecipeDisplay.ShouldSkip(R("1920x1200", 60, null), "1200x1920"));
        Assert.False(RecipeDisplay.ShouldSkip(R("1920x1200", 60, "1200x1920"), "1920x1200"));
    }

    [Fact]
    public void WithoutDisplayKeepsTheRest()
    {
        var r = RecipeDisplay.WithoutDisplay(R("1920x1200", 60, "1920x1200"));
        Assert.Null(r.Resolution);
        Assert.Null(r.RefreshHz);
        Assert.Equal("Auto", r.TdpProfile);
    }
}
