using System.Diagnostics;
using HandheldLauncher.App.Diagnostics;
using HandheldLauncher.Core.Services.Graphics;

namespace HandheldLauncher.App.Platform;

/// <summary>
/// 0.31: a geração de quadros do próprio jogo está ligada? Junta as duas fontes: arquivos de
/// configuração ao lado do executável (0.30, ports) e o GameUserSettings.ini da Unreal em
/// %LOCALAPPDATA%\{Projeto}\Saved\Config (ARC Raiders: FSRFrameGenerationMode=On).
/// Resultado guardado por 30 s — o jogo regrava o .ini quando a pessoa aplica a opção no menu.
/// </summary>
internal static class InGameFrameGen
{
    private static readonly object Gate = new();
    private static int _pid;
    private static long _at;
    private static bool? _value;
    private static string? _lastLogged;

    /// <param name="fresh">
    /// 0.32 (ARC, 16/12): pedido da pessoa no QS — ignora o guardado. Ela desligou a geração do jogo no
    /// menu e, segundos depois, o QS recusou a da AMD com a leitura de antes ("o jogo já está com a dele").
    /// </param>
    public static bool? Probe(string? gameDirectory, int pid, bool fresh = false)
    {
        lock (Gate)
        {
            if (!fresh && pid == _pid && Environment.TickCount64 - _at < 30_000) return _value;
        }
        bool? value = null;
        try
        {
            value = GameFrameGenDetector.Scan(gameDirectory);
            if (value is null && pid > 0 && ExecutableOf(pid) is { } exe)
            {
                value = GameFrameGenDetector.Scan(Path.GetDirectoryName(exe));
                value ??= FromUnreal(exe);
            }
        }
        catch (Exception ex) { DebugLog.Swallowed(ex); }
        lock (Gate) { _pid = pid; _at = Environment.TickCount64; _value = value; }
        return value;
    }

    /// <summary>
    /// 0.31 (log de 13/12): o ARC Raiders troca de processo depois de abrir e o segundo é protegido
    /// pelo antitrapaça — MainModule falha. O caminho vem por QueryFullProcessImageName (acesso limitado).
    /// </summary>
    private static string? ExecutableOf(int pid)
    {
        var path = ProcessNames.TryGetPath((uint)pid);
        if (path is not null) return path;
        try { using var p = Process.GetProcessById(pid); return p.MainModule?.FileName; }
        catch { return null; }
    }

    private static bool? FromUnreal(string exe)
    {
        var project = UnrealSettings.ProjectFromExecutable(Path.GetFileName(exe));
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (var ini in UnrealSettings.CandidateIniPaths(local, project))
        {
            if (!File.Exists(ini)) continue;
            string text;
            try { text = File.ReadAllText(ini); } catch { continue; }
            var on = UnrealSettings.FrameGenFromIni(text);
            if (on is null) continue;
            var note = $"{project}:{on}";
            if (note != _lastLogged)
            {
                _lastLogged = note;
                DebugLog.Write($"[GRAFICOS] Geração de quadros do próprio jogo ({project}, configuração da Unreal): {(on == true ? "ligada" : "desligada")}.");
            }
            return on;
        }
        return null;
    }
}
