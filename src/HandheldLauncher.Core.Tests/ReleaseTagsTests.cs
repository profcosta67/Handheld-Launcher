using HandheldLauncher.Core.Services.Updates;
using Xunit;

namespace HandheldLauncher.Core.Tests;

public class ReleaseTagsTests
{
    private const string Atom = """
        <feed xmlns="http://www.w3.org/2005/Atom">
          <entry><id>tag:github.com,2008:Repository/1/v0.29.0-beta.88</id>
            <link rel="alternate" type="text/html" href="https://github.com/profcosta67/Handheld-Launcher/releases/tag/v0.29.0-beta.88"/>
            <title>v0.29.0-beta.88</title></entry>
          <entry><link rel="alternate" type="text/html" href="https://github.com/profcosta67/Handheld-Launcher/releases/tag/v0.28.0"/></entry>
          <entry><link rel="alternate" type="text/html" href="https://github.com/profcosta67/Handheld-Launcher/releases/tag/v0.29.0-beta.9"/></entry>
          <entry><link rel="alternate" type="text/html" href="https://github.com/profcosta67/Handheld-Launcher/releases/tag/v0.28.0-beta.84"/></entry>
        </feed>
        """;

    [Fact]
    public void ReadsTagsFromAtom()
    {
        var tags = ReleaseTags.FromAtom(Atom);
        Assert.Equal(new[] { "v0.29.0-beta.88", "v0.28.0", "v0.29.0-beta.9", "v0.28.0-beta.84" }, tags);
    }

    [Fact]
    public void PicksNewestBetaNumericallyAndNewestStable()
    {
        var tags = ReleaseTags.FromAtom(Atom);
        Assert.Equal("v0.29.0-beta.88", ReleaseTags.Newest(tags, beta: true));
        Assert.Equal("v0.28.0", ReleaseTags.Newest(tags, beta: false));
    }

    [Fact]
    public void EmptyOrBrokenAtomGivesNothing()
    {
        Assert.Empty(ReleaseTags.FromAtom(null));
        Assert.Empty(ReleaseTags.FromAtom("<html>erro</html>"));
        Assert.Null(ReleaseTags.Newest(new[] { "nightly", "v1.0", "v1.0.0-rc.1" }, beta: false));
    }

    [Theory]
    [InlineData("v0.29.0", "v0.29.0-beta.88", 1)]
    [InlineData("0.29.0-beta.10", "0.29.0-beta.9", 1)]
    [InlineData("v0.30.0-beta.1", "v0.29.0", 1)]
    [InlineData("v0.28.0", "v0.28.0", 0)]
    public void ComparesLikeSemVer(string a, string b, int sign)
    {
        Assert.Equal(sign, Math.Sign(ReleaseVersion.TryParse(a)!.CompareTo(ReleaseVersion.TryParse(b))));
    }

    [Fact]
    public void BackoffWaitsAnHour()
    {
        var t0 = new DateTime(2026, 12, 11, 15, 0, 0, DateTimeKind.Utc);
        var b = new RateLimitBackoff();
        Assert.Null(b.BlockedUntil(t0));
        b.Hit(t0);
        Assert.Equal(t0 + RateLimitBackoff.Wait, b.BlockedUntil(t0.AddMinutes(59)));
        Assert.Null(b.BlockedUntil(t0.AddMinutes(60)));
        Assert.True(RateLimitBackoff.IsRateLimit(new HttpRequestException("Response status code does not indicate success: 403 (rate limit exceeded).")));
        Assert.False(RateLimitBackoff.IsRateLimit(new HttpRequestException("No such host is known.")));
    }
}
