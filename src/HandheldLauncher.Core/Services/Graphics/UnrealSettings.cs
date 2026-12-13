using System.Text.RegularExpressions;

namespace HandheldLauncher.Core.Services.Graphics;

/// <summary>
/// 0.31 (ARC Raiders, 13/12): jogos da Unreal guardam a geração de quadros do próprio jogo no
/// GameUserSettings.ini (ex.: <c>FSRFrameGenerationMode=On</c>, <c>DLSSFrameGenerationMode=Off</c>).
/// Com ela ligada, o FPS medido já é o da tela (quadros gerados incluídos) — o diário precisa saber.
/// </summary>
public static class UnrealSettings
{
    private static readonly Regex Key = new(@"^\s*([A-Za-z0-9_]*FrameGeneration[A-Za-z0-9_]*)\s*=\s*([^\s;]+)", RegexOptions.Multiline | RegexOptions.CultureInvariant);

    /// <summary>true = alguma geração de quadros do jogo ligada; false = chaves presentes e todas desligadas; null = o arquivo não fala disso.</summary>
    public static bool? FrameGenFromIni(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        bool any = false;
        foreach (Match m in Key.Matches(text))
        {
            any = true;
            var v = m.Groups[2].Value.Trim().Trim('"').ToLowerInvariant();
            if (v is "on" or "enabled" or "true" or "1" or "2" or "3" or "auto") return true;
        }
        return any ? false : null;
    }

    /// <summary>Projeto da Unreal a partir do executável ("PioneerGame-Win64-Shipping.exe" → "PioneerGame").</summary>
    public static string ProjectFromExecutable(string exeFileName)
    {
        var name = Path.GetFileNameWithoutExtension(exeFileName);
        var dash = name.IndexOf('-');
        return dash > 0 ? name[..dash] : name;
    }

    /// <summary>Onde a Unreal guarda o GameUserSettings.ini do projeto (do mais comum ao menos).</summary>
    public static IEnumerable<string> CandidateIniPaths(string localAppData, string project)
    {
        foreach (var platform in new[] { "WindowsClient", "Windows", "WindowsNoEditor" })
            yield return Path.Combine(localAppData, project, "Saved", "Config", platform, "GameUserSettings.ini");
    }
}
