using HandheldLauncher.Core.Services;
using Xunit;

namespace HandheldLauncher.Core.Tests;

public class FpsLimitStoreTests
{
    [Fact]
    public void GameLimitOverridesDefaultAndPersists()
    {
        var path = Path.Combine(Path.GetTempPath(), $"fps-limits-{Guid.NewGuid():N}.json");
        try
        {
            var s = new FpsLimitStore(path);
            Assert.Equal(0, s.Effective("g"));
            s.SetDefault(60);
            Assert.Equal(60, s.Effective("g"));
            s.Set("g", "Game", 30);
            Assert.Equal(30, s.Effective("g"));
            s.Set("h", "Other", 0);          // livre de propósito, mesmo com padrão 60
            Assert.Equal(0, s.Effective("h"));

            var again = new FpsLimitStore(path);
            Assert.Equal(30, again.Effective("g"));
            Assert.Equal(60, again.Effective("x"));
            again.Set("g", "Game", null);
            Assert.Equal(60, again.Effective("g"));
            Assert.Equal(15, FpsLimitStore.Normalize(5));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
}

public class SmartTdpTargetStoreClearAllTests
{
    [Fact]
    public void ClearAllRemovesEveryGameTarget()
    {
        var path = Path.Combine(Path.GetTempPath(), $"targets-{Guid.NewGuid():N}.json");
        try
        {
            var s = new HandheldLauncher.Core.Services.SmartTdp.SmartTdpTargetStore(path);
            s.Set("a", "A", 30); s.Set("b", "B", 60);
            Assert.Equal(2, s.ClearAll());
            Assert.Null(s.Get("a"));
            Assert.Null(new HandheldLauncher.Core.Services.SmartTdp.SmartTdpTargetStore(path).Get("b"));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
}
