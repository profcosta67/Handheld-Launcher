using HandheldLauncher.Core.Services;
using Xunit;

namespace HandheldLauncher.Core.Tests;

/// <summary>
/// QS 2.0 (F1): as três resoluções por aparelho, sem listar modos que o painel
/// não tem. Pedido do dono (09/11): Legion 900p/1080p/1200p, ROG 720p/900p/1080p.
/// </summary>
public class ScreenPresetsTests
{
    [Theory]
    [InlineData("legion-go")]
    [InlineData("legion-go-2")]
    public void Legion_Offers900p1080pAnd1200p(string deviceId)
    {
        var presets = ScreenPresets.ForDevice(deviceId);

        Assert.Equal(["900p", "1080p", "1200p"], presets.Select(p => p.Label));
        Assert.Equal(2560, presets[^1].Width);
        Assert.Equal(1600, presets[^1].Height);
    }

    [Theory]
    [InlineData("rog-ally")]
    [InlineData("rog-ally-x")]
    public void RogAlly_Offers720p900pAnd1080p(string deviceId)
    {
        var presets = ScreenPresets.ForDevice(deviceId);

        Assert.Equal(["720p", "900p", "1080p"], presets.Select(p => p.Label));
        Assert.Equal(1280, presets[0].Width);
    }

    [Fact]
    public void UnknownDevice_StartsWithTheNativePanelAndGoesDown()
    {
        var presets = ScreenPresets.ForDevice("outro-aparelho", nativeWidth: 1920, nativeHeight: 1080);

        Assert.Equal(["1080p", "900p", "720p"], presets.Select(p => p.Label));
    }

    [Fact]
    public void SmallPanel_DoesNotOfferResolutionsAboveIt()
    {
        var presets = ScreenPresets.ForDevice("outro-aparelho", nativeWidth: 1280, nativeHeight: 800);

        Assert.Equal(["720p"], presets.Select(p => p.Label));
        Assert.Equal(1280, presets[0].Width);
    }

    [Fact]
    public void NullOrEmptyDevice_FallsBackToNativeWithoutThrowing()
    {
        Assert.NotEmpty(ScreenPresets.ForDevice(null));
        Assert.NotEmpty(ScreenPresets.ForDevice(""));
        Assert.NotEmpty(ScreenPresets.ForDevice("   "));
    }

    [Fact]
    public void InvalidNativeSize_FallsBackTo1080p()
    {
        var presets = ScreenPresets.ForDevice("outro", nativeWidth: 0, nativeHeight: 0);

        Assert.Equal(1920, presets[0].Width);
        Assert.Equal(1080, presets[0].Height);
    }
}

/// <summary>
/// QS 2.0 (F1): Eco 8 W / Normal 15 W / Desempenho 20 W / Custom até ao máximo do
/// aparelho — sempre dentro dos limites do firmware.
/// </summary>
public class QsPowerPresetsTests
{
    // Legion Go 2 em bateria: SPL 5–35 W (log de 09/11).
    private const int LegionMin = 5;
    private const int LegionMax = 35;

    [Fact]
    public void HasExactlyFourPresets()
    {
        Assert.Equal(
            [PowerPreset.Eco, PowerPreset.Normal, PowerPreset.Desempenho, PowerPreset.Custom],
            QsPowerPresets.All);
    }

    [Theory]
    [InlineData(PowerPreset.Eco, 8)]
    [InlineData(PowerPreset.Normal, 15)]
    [InlineData(PowerPreset.Desempenho, 20)]
    public void ResolvesEachPresetInsideTheDeviceLimits(PowerPreset preset, int expected)
    {
        Assert.Equal(expected, QsPowerPresets.Resolve(preset, LegionMin, LegionMax));
    }

    [Fact]
    public void Custom_UsesTheSliderValue()
    {
        Assert.Equal(25, QsPowerPresets.Resolve(PowerPreset.Custom, LegionMin, LegionMax, customWatts: 25));
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(99, 35)]
    public void Custom_IsClampedToTheDeviceLimits(int requested, int expected)
    {
        Assert.Equal(expected, QsPowerPresets.Resolve(PowerPreset.Custom, LegionMin, LegionMax, requested));
    }

    [Fact]
    public void Eco_IsRaisedToTheDeviceMinimum()
    {
        // Um aparelho cujo mínimo é 10 W não pode receber 8 W.
        Assert.Equal(10, QsPowerPresets.Resolve(PowerPreset.Eco, 10, 35));
    }

    [Fact]
    public void Desempenho_IsClampedWhenTheDeviceCapsBelow20W()
    {
        Assert.Equal(15, QsPowerPresets.Resolve(PowerPreset.Desempenho, 5, 15));
    }

    [Fact]
    public void SwappedLimits_AreNormalized()
    {
        Assert.Equal(35, QsPowerPresets.Resolve(PowerPreset.Custom, maxWatts: 5, minWatts: 35, customWatts: 99));
    }
}

public class ScreenPresetsFromModesTests
{
    [Fact]
    public void DockMonitorShowsItsOwnResolutions()
    {
        var modes = new[] { (2560, 1440), (1920, 1080), (1600, 900), (1280, 720), (1920, 1200), (1280, 1024), (800, 600), (2560, 1440) };
        var p = ScreenPresets.FromModes(modes)!;
        Assert.Equal(new[] { "720p", "900p", "1080p", "1200p", "1440p" }, p.Select(x => x.Label));
        Assert.Equal(2560, p[^1].Width);
        Assert.Equal(1920, p.Single(x => x.Label == "1200p").Width);   // 16:10 num monitor 16:9
    }

    [Fact]
    public void LegionPanelInPortraitIsReadAsLandscape()
    {
        var modes = new[] { (1200, 1920), (1080, 1728), (900, 1440), (800, 1280) };
        var p = ScreenPresets.FromModes(modes)!;
        Assert.Equal("1200p", p[^1].Label);
        Assert.Equal(1920, p[^1].Width);
        Assert.Contains(p, x => x.Label == "800p");
    }

    [Fact]
    public void UselessListFallsBack()
    {
        Assert.Null(ScreenPresets.FromModes(null));
        Assert.Null(ScreenPresets.FromModes(new[] { (1920, 1080) }));
    }
}
