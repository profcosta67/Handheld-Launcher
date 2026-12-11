using System.Runtime.InteropServices;

namespace HandheldLauncher.App.Platform;

/// <summary>
/// 0.29: "qual tela é esta" para as receitas — o maior modo da tela principal
/// (Legion Go 2 = 1920x1200; um monitor no dock = 2560x1440, 3840x2160...).
/// </summary>
internal static class DisplayIdentity
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public int dmDisplayOrientation;
        public int dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsW(string? deviceName, int modeNum, ref DEVMODE devMode);

    /// <summary>"LxA" do maior modo da tela principal, ou null fora do Windows / se falhar.</summary>
    public static string? CurrentKey()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            int bestW = 0, bestH = 0;
            var dm = new DEVMODE { dmDeviceName = "", dmFormName = "" };
            dm.dmSize = (short)Marshal.SizeOf<DEVMODE>();
            for (var i = 0; i < 2000 && EnumDisplaySettingsW(null, i, ref dm); i++)
            {
                if ((long)dm.dmPelsWidth * dm.dmPelsHeight > (long)bestW * bestH) { bestW = dm.dmPelsWidth; bestH = dm.dmPelsHeight; }
                dm.dmSize = (short)Marshal.SizeOf<DEVMODE>();
                dm.dmDriverExtra = 0;
            }
            // Sempre "maior x menor": a tela do Legion é retrato de fábrica e pode vir 1200x1920.
            return bestW > 0 && bestH > 0 ? $"{Math.Max(bestW, bestH)}x{Math.Min(bestW, bestH)}" : null;
        }
        catch (Exception ex)
        {
            HandheldLauncher.App.Diagnostics.DebugLog.Swallowed(ex);
            return null;
        }
    }
}
