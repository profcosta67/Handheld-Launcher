using HandheldLauncher.App.Diagnostics;

namespace HandheldLauncher.App.Platform;

/// <summary>0.31: apps da Microsoft Store instalados para o usuário (ex.: Claude).</summary>
internal static class StoreApps
{
    /// <summary>Família do pacote (ex.: "Claude_pzs8sxrjxfjjc") → AppUserModelId do primeiro app, ou null se não estiver instalado.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string? Aumid, long At)> Cache = new();

    public static string? ResolveAumid(string packageFamilyName)
    {
        // 0.32: a biblioteca se refaz várias vezes; consulta o Windows no máximo a cada 10 min por pacote
        if (Cache.TryGetValue(packageFamilyName, out var c) && Environment.TickCount64 - c.At < 600_000) return c.Aumid;
        var found = ResolveCore(packageFamilyName);
        Cache[packageFamilyName] = (found, Environment.TickCount64);
        return found;
    }

    private static string? ResolveCore(string packageFamilyName)
    {
#if WINDOWS
        try
        {
            var manager = new Windows.Management.Deployment.PackageManager();
            foreach (var package in manager.FindPackagesForUser(string.Empty, packageFamilyName))
            {
                var entries = package.GetAppListEntriesAsync().AsTask().ConfigureAwait(false).GetAwaiter().GetResult();
                var aumid = entries.Count > 0 ? entries[0].AppUserModelId : null;
                if (!string.IsNullOrWhiteSpace(aumid))
                {
                    DebugLog.Write($"[PROGRAMA] App da Store encontrado: {packageFamilyName} → {aumid}.");
                    return aumid;
                }
            }
        }
        catch (Exception ex) { DebugLog.Write($"[PROGRAMA] Não consegui consultar o pacote {packageFamilyName}: {ex.GetType().Name}: {ex.Message}"); }
#endif
        return null;
    }
}
