namespace HandheldLauncher.Core.Services.Graphics;

/// <summary>
/// 0.30 — Descobre se o jogo está com a geração de quadros dele ligada, lendo os arquivos de
/// configuração ao lado do .exe (ports como ZA Recomp e Arceus Recomp: "framegen=1" no larecomp.ini).
/// Para jogos que guardam isso em outro lugar não há como saber: devolve null ("não sei").
/// </summary>
public static class GameFrameGenDetector
{
    private static readonly string[] Keys =
    {
        "framegen", "frame_gen", "framegeneration", "frame_generation", "enable_framegen", "enableframegen",
        "fsr3_framegen", "fsr_framegen", "fsr3framegeneration", "dlss_framegen", "dlssg",
    };

    private static readonly string[] Extensions = { ".ini", ".cfg", ".toml" };

    /// <summary>true/false se o texto tem uma das chaves conhecidas; null se não tem nenhuma.</summary>
    public static bool? FromText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        bool? found = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or ';' or '[') continue;
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim().Trim('"').ToLowerInvariant();
            if (Array.IndexOf(Keys, key) < 0) continue;
            var value = line[(eq + 1)..];
            var cut = value.IndexOfAny(new[] { '#', ';' });
            if (cut >= 0) value = value[..cut];
            value = value.Trim().Trim('"').Trim().ToLowerInvariant();
            var on = value is "1" or "true" or "on" or "yes" or "enabled";
            found = (found ?? false) || on;
        }
        return found;
    }

    /// <summary>Lê os .ini/.cfg/.toml (até 256 KB) da pasta do jogo. Null se nenhum fala de geração de quadros.</summary>
    public static bool? Scan(string? gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory)) return null;
        bool? result = null;
        try
        {
            foreach (var file in Directory.EnumerateFiles(gameDirectory))
            {
                if (Array.IndexOf(Extensions, Path.GetExtension(file).ToLowerInvariant()) < 0) continue;
                try
                {
                    if (new FileInfo(file).Length > 256 * 1024) continue;
                    if (FromText(File.ReadAllText(file)) is { } on) result = (result ?? false) || on;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return result;
    }
}
