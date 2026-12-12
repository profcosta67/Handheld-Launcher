using HandheldLauncher.Core.Models;

namespace HandheldLauncher.Core.Services;

/// <summary>
/// 0.30 — Ao abrir com um jogo já rodando (reinício por atualização, travamento ou à mão), o
/// launcher "adota" o jogo: descobre qual entrada da biblioteca corresponde a um programa aberto
/// com janela. Na dúvida (dois jogos possíveis, pasta genérica, emulador) não adota nada.
/// </summary>
public static class RunningGameMatcher
{
    private static readonly string[] HelperNames =
        { "unins", "crash", "report", "installer", "setup", "launcher", "prereq", "vcredist", "directx", "dxsetup", "dotnet", "helper", "updater" };

    /// <summary>Programas que ficam abertos junto com jogos e não são jogos (mesmo na Steam).</summary>
    private static readonly string[] ToolExes =
        { "losslessscaling.exe", "wallpaper32.exe", "wallpaper64.exe", "ui32.exe", "steam.exe", "steamwebhelper.exe", "soundpad.exe", "rtss.exe", "msiafterburner.exe" };

    public static GameEntry? Match(IReadOnlyList<GameEntry> games, IEnumerable<string> processPaths)
        => Match(games, processPaths.Select(p => (p, 0)))?.Game;

    /// <summary>O jogo e o processo dele (pid) entre os programas abertos com janela.</summary>
    public static (GameEntry Game, int Pid)? Match(IReadOnlyList<GameEntry> games, IEnumerable<(string Path, int Pid)> processes)
    {
        var candidates = games.Where(g => !g.IsApplication && !g.IsOwnedNotInstalled).ToList();
        var procs = processes.Where(p => !string.IsNullOrWhiteSpace(p.Path))
            .Select(p => (Path: Norm(p.Path), p.Pid))
            .Where(p => !ToolExes.Contains(FileName(p.Path)))
            .ToList();
        var pidOf = procs.GroupBy(p => p.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Pid, StringComparer.OrdinalIgnoreCase);
        var paths = pidOf.Keys.ToList();
        if (paths.Count == 0 || candidates.Count == 0) return null;

        // 1) O próprio .exe do jogo (ports, atalhos). Emulador não: ele roda vários jogos.
        var exeOwners = candidates
            .Where(g => !string.IsNullOrWhiteSpace(g.ExecutablePath) && !ManualLaunchTarget.IsSwitchEmulator(g.ExecutablePath)
                        && string.IsNullOrWhiteSpace(g.LaunchArguments))   // mesmo .exe com argumentos (emulador) não prova o jogo
            .GroupBy(g => Norm(g.ExecutablePath!), StringComparer.OrdinalIgnoreCase)
            .Where(grp => grp.Count() == 1)
            .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);
        var byExe = paths.Where(exeOwners.ContainsKey).Select(p => (Game: exeOwners[p], Pid: pidOf[p])).DistinctBy(x => x.Game.Id).ToList();
        if (byExe.Count == 1) return byExe[0];
        if (byExe.Count > 1) return null;

        // 2) Um programa dentro da pasta de instalação do jogo (Steam e lojas).
        var dirOwners = candidates
            .Where(g => !string.IsNullOrWhiteSpace(g.InstallDirectory) && !ManualLaunchTarget.IsSwitchEmulator(g.ExecutablePath)
                        && string.IsNullOrWhiteSpace(g.LaunchArguments))
            .Select(g => (Game: g, Dir: Norm(g.InstallDirectory!).TrimEnd('\\', '/')))
            .Where(x => Depth(x.Dir) >= 3)   // "C:\\Games" é genérico demais
            .GroupBy(x => x.Dir, StringComparer.OrdinalIgnoreCase)
            .Where(grp => grp.Count() == 1)
            .Select(grp => grp.First())
            .ToList();
        var byDir = new List<(GameEntry Game, int Pid)>();
        foreach (var p in paths)
        {
            var name = FileName(p);
            if (HelperNames.Any(name.Contains)) continue;
            foreach (var (game, dir) in dirOwners)
                if (p.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase) || p.StartsWith(dir + "/", StringComparison.OrdinalIgnoreCase))
                    byDir.Add((game, pidOf[p]));
        }
        // Pasta dentro de pasta (um jogo instalado dentro da pasta de outro): fica o mais específico.
        var distinct = byDir.DistinctBy(x => x.Game.Id).ToList();
        if (distinct.Count > 1)
        {
            var deepest = distinct.OrderByDescending(x => Norm(x.Game.InstallDirectory!).Length).ToList();
            var top = Norm(deepest[0].Game.InstallDirectory!);
            if (deepest.Skip(1).All(x => top.StartsWith(Norm(x.Game.InstallDirectory!).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)))
                return deepest[0];
            return null;
        }
        return distinct.Count == 1 ? distinct[0] : null;
    }

    private static string FileName(string p) => p[(p.LastIndexOf('\\') + 1)..].ToLowerInvariant();

    private static string Norm(string p) => p.Replace('/', '\\').Trim().Trim('"');

    private static int Depth(string dir) => dir.Split('\\', StringSplitOptions.RemoveEmptyEntries).Length;
}
