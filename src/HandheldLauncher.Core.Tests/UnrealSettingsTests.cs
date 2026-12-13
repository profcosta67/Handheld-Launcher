using HandheldLauncher.Core.Services.Graphics;
using Xunit;

namespace HandheldLauncher.Core.Tests;

public class UnrealSettingsTests
{
    [Fact]
    public void ReadsFrameGenerationKeys()
    {
        Assert.True(UnrealSettings.FrameGenFromIni("[x]\nDLSSFrameGenerationMode=Off\nFSRFrameGenerationMode=On\n"));
        Assert.False(UnrealSettings.FrameGenFromIni("DLSSFrameGenerationMode=Off\r\nFSRFrameGenerationMode=Off\r\n"));
        Assert.Null(UnrealSettings.FrameGenFromIni("FSRMode=Quality\n"));
        Assert.Equal("PioneerGame", UnrealSettings.ProjectFromExecutable("PioneerGame-Win64-Shipping.exe"));
        Assert.Equal("PioneerGame", UnrealSettings.ProjectFromExecutable("PioneerGame.exe"));
    }
}
