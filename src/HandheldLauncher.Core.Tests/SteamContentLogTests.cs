using HandheldLauncher.Core.Services;
using Xunit;

namespace HandheldLauncher.Core.Tests;

public class SteamContentLogTests
{
    [Fact]
    public void ReadsPhasesFromLog()
    {
        var text = string.Join("\n",
            "[2026-12-12 15:05:01] AppID 243470 update started : download 0/173711616, store 0/0, reuse 0/0, delta 0/0, stage 0/344573952",
            "[2026-12-12 15:05:02] AppID 243470 update changed : Running Update,Downloading,",
            "[2026-12-12 15:06:40] AppID 243470 update changed : Running Update,Staging,",
            "[2026-12-12 15:00:00] AppID 1808500 update changed : None",
            "[2026-12-12 14:00:00] AppID 228980 update changed : Running Update,Downloading,",
            "[2026-12-12 14:10:00] AppID 228980 state changed : Fully Installed,");
        var d = SteamContentLog.Parse(text);
        Assert.Equal(SteamContentLog.Phase.Updating, d["243470"].Phase);
        Assert.Equal(173711616, d["243470"].DownloadTotal);
        Assert.Equal(344573952, d["243470"].StageTotal);
        Assert.Equal(SteamContentLog.Phase.None, d["1808500"].Phase);
        Assert.Equal(SteamContentLog.Phase.Finished, d["228980"].Phase);
    }
}
