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

    [Fact]
    public void RealSteamLog_Dec2026_AppPrefix_QueueAndSuspended()
    {
        var text = string.Join("\n", new[]
        {
            "[2026-12-15 23:03:18] AppID 1030830 state changed : Update Required,Update Queued,Update Running,",
            "[2026-12-15 23:03:22] AppID 1030830 App update changed : Running Update,Preallocating,",
            "[2026-12-15 23:03:42] AppID 1030830 update canceled : Priority (Suspended)",
            "[2026-12-15 23:03:43] AppID 1030830 App update changed : Running Update,Stopping,",
            "[2026-12-15 23:04:01] AppID 1030830 App update changed : None",
            "[2026-12-15 23:04:01] AppID 1030830 state changed : Update Required,Update Queued, (Suspended)",
            "[2026-12-15 23:04:02] AppID 1623730 state changed : Update Required,Fully Installed,Update Queued,Update Running,Update Started,",
            "[2026-12-15 23:04:03] AppID 1623730 update started : download 5405861600/5405861600, store 0/0, reuse 20056668423/34438382056, delta 3203489201/4136458971, stage 27070594588/41903560847 ",
            "[2026-12-15 23:04:03] AppID 1623730 App update changed : Running Update,Staging,",
        });
        var log = SteamContentLog.Parse(text);
        Assert.Equal(SteamContentLog.Phase.Updating, log["1623730"].Phase);
        Assert.Equal(41903560847, log["1623730"].StageTotal);
        Assert.Equal(SteamContentLog.Phase.Queued, log["1030830"].Phase);
    }
}
