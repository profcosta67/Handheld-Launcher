using HandheldLauncher.App.Diagnostics;

namespace HandheldLauncher.App.Platform;

/// <summary>0.31: apps da Microsoft Store instalados para o usuário (ex.: Claude).</summary>
internal static class StoreApps
{
    /// <summary>
    /// 0.32 (15/12): "Família!App" → o mesmo se o pacote estiver instalado para o usuário, senão null.
    /// Antes perguntava ao PackageManager do Windows — num launcher elevado isso levou 19 s numa abertura
    /// e travou a seguinte (o launcher não abriu depois da atualização). Agora só confere se a pasta de
    /// dados do pacote existe (%LOCALAPPDATA%\Packages\Família): instantâneo.
    /// </summary>
    public static string? ResolveAumid(string aumid)
    {
        var bang = aumid.IndexOf('!');
        if (bang <= 0) return null;
        var family = aumid[..bang];
        try
        {
            var dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", family);
            return System.IO.Directory.Exists(dir) ? aumid : null;
        }
        catch (Exception ex) { DebugLog.Swallowed(ex); return null; }
    }
}
