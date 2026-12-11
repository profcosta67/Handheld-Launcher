using HandheldLauncher.Core.Services.Recipes;
using Xunit;

namespace HandheldLauncher.Core.Tests;

public class RecipeSkipOnceTests
{
    private static readonly DateTime T0 = new(2026, 12, 11, 15, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void MarkedGameSkipsOnlyOnce()
    {
        var s = new RecipeSkipOnce();
        s.Mark("steam_1", T0);
        Assert.True(s.Consume("STEAM_1", T0.AddMinutes(1)));
        Assert.False(s.Consume("steam_1", T0.AddMinutes(2)));
    }

    [Fact]
    public void MarkExpires()
    {
        var s = new RecipeSkipOnce();
        s.Mark("steam_1", T0);
        Assert.False(s.Consume("steam_1", T0 + RecipeSkipOnce.Validity));
    }

    [Fact]
    public void OtherGamesAndEmptyIdsAreNotSkipped()
    {
        var s = new RecipeSkipOnce();
        s.Mark("steam_1", T0);
        Assert.False(s.Consume("steam_2", T0));
        Assert.False(s.Consume(null, T0));
        Assert.False(s.Consume("", T0));
        Assert.True(s.Consume("steam_1", T0));
    }
}
