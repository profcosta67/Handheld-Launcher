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

    public static GameEntry? Match(IReadOnlyList<GameEntry> games, IEnumerable<string> processPaths)
    {
        var candidates = games.Where(g => !g.IsApplication && !g.IsOwnedNotInstalled).ToList();
        var paths = processPaths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(Norm).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (paths.Count == 0 || candidates.Count == 0) return null;

        // 1) O próprio .exe do jogo (ports, atalhos). Emulador não: ele roda vários jogos.
        var exeOwners = candidates
            .Where(g => !string.IsNullOrWhiteSpace(g.ExecutablePath) && !ManualLaunchTarget.IsSwitchEmulator(g.ExecutablePath))
            .GroupBy(g => Norm(g.ExecutablePath!), StringComparer.OrdinalIgnoreCase)
            .Where(grp => grp.Count() == 1)
            .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);
        var byExe = paths.Where(exeOwners.ContainsKey).Select(p => exeOwners[p]).DistinctBy(g => g.Id).ToList();
        if (byExe.Count == 1) return byExe[0];
        if (byExe.Count > 1) return null;

        // 2) Um programa dentro da pasta de instalação do jogo (Steam e lojas).
        var dirOwners = candidates
            .Where(g => !string.IsNullOrWhiteSpace(g.InstallDirectory) && !ManualLaunchTarget.IsSwitchEmulator(g.ExecutablePath))
            .Select(g => (Game: g, Dir: Norm(g.InstallDirectory!).TrimEnd('\\', '/')))
            .Where(x => Depth(x.Dir) >= 3)   // "C:\\Games" é genérico demais
            .GroupBy(x => x.Dir, StringComparer.OrdinalIgnoreCase)
            .Where(grp => grp.Count() == 1)
            .Select(grp => grp.First())
            .ToList();
        var byDir = new List<GameEntry>();
        foreach (var p in paths)
        {
            var name = p[(p.LastIndexOf('\\') + 1)..].ToLowerInvariant();
            if (HelperNames.Any(name.Contains)) continue;
            foreach (var (game, dir) in dirOwners)
                if (p.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase) || p.StartsWith(dir + "/", StringComparison.OrdinalIgnoreCase))
                    byDir.Add(game);
        }
        // Pasta dentro de pasta (um jogo instalado dentro da pasta de outro): fica o mais específico.
        var distinct = byDir.DistinctBy(g => g.Id).ToList();
        if (distinct.Count > 1)
        {
            var deepest = distinct.OrderByDescending(g => Norm(g.InstallDirectory!).Length).ToList();
            if (Norm(deepest[0].InstallDirectory!).StartsWith(Norm(deepest[1].InstallDirectory!).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)
                && deepest.Skip(1).All(g => Norm(deepest[0].InstallDirectory!).StartsWith(Norm(g.InstallDirectory!).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)))
                return deepest[0];
            return null;
        }
        return distinct.Count == 1 ? distinct[0] : null;
    }

    private static string Norm(string p) => p.Replace('/', '\\').Trim().Trim('"');

    private static int Depth(string dir) => dir.Split('\\', StringSplitOptions.RemoveEmptyEntries).Length;
}
