using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HandheldLauncher.App.Diagnostics;
using HandheldLauncher.Core.Services.SessionDiary;

namespace HandheldLauncher.App.Platform;

/// <summary>O que a barra do jogo selecionado mostra sobre energia (v0.31).</summary>
public sealed record GameEnergyInfo(string? GuideText, string? LastSessionText, EnergyGuide? Guide, GameInsight? Insight = null);

/// <summary>
/// Resumo do diário por jogo, guardado em memória para a tela não ler o disco a cada troca
/// de jogo. Carrega em segundo plano; quem mostra reage ao <see cref="Changed"/>.
/// </summary>
public static class GameEnergyCache
{
    private static readonly object Gate = new();
    private static Dictionary<string, GameEnergyInfo>? _byGame;
    private static int _loading;
    private static int _dirty;

    /// <summary>Disparado (fora da thread da tela) quando o resumo foi carregado ou refeito.</summary>
    public static event Action? Changed;

    // ---- 0.31: geração de quadros disponível (aparelho, Lossless, próprio jogo) ----
    private static Dictionary<string, string> _gameFolders = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> InGameFgByFolder = new(StringComparer.OrdinalIgnoreCase);
    private static string? _nativeVendor;
    private static bool _nativeVendorKnown;

    /// <summary>Pastas dos jogos (para achar a geração de quadros do próprio jogo). Recalcula as dicas se mudou.</summary>
    public static void SetGameFolders(IEnumerable<HandheldLauncher.Core.Models.GameEntry> games)
    {
        var map = new Dictionary<string, string>();
        foreach (var g in games)
        {
            if (g.IsApplication) continue;
            var dir = !string.IsNullOrWhiteSpace(g.InstallDirectory) ? g.InstallDirectory
                : !string.IsNullOrWhiteSpace(g.ExecutablePath) ? System.IO.Path.GetDirectoryName(g.ExecutablePath) : null;
            if (!string.IsNullOrWhiteSpace(dir)) map[g.Id] = dir!;
        }
        bool changed;
        lock (Gate)
        {
            changed = map.Count != _gameFolders.Count || map.Any(kv => !_gameFolders.TryGetValue(kv.Key, out var v) || v != kv.Value);
            if (changed) _gameFolders = map;
        }
        if (changed) Reload();
    }

    private static FrameGenOptions OptionsFor(string gameId)
    {
        string? folder;
        lock (Gate) _gameFolders.TryGetValue(gameId, out folder);
        var inGame = folder is null ? null : InGameFgByFolder.GetOrAdd(folder, ScanFolder);
        bool lossless;
        try { lossless = OperatingSystem.IsWindows() && !string.IsNullOrEmpty(LosslessScalingService.GetExecutablePath()); }
        catch { lossless = false; }
        return new FrameGenOptions(NativeVendor(), lossless, inGame);
    }

    /// <summary>Procura as DLLs de geração de quadros na pasta do jogo (até 4 níveis; uma vez por pasta).</summary>
    private static string? ScanFolder(string folder)
    {
        try
        {
            if (!System.IO.Directory.Exists(folder)) return null;
            var opts = new System.IO.EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true };
            var found = FrameGenOptions.InGameFromFileNames(System.IO.Directory.EnumerateFiles(folder, "*.dll", opts).Take(20000));
            if (found is not null) DebugLog.Write($"[DICA] Geração de quadros do próprio jogo em '{folder}': {found}.");
            return found;
        }
        catch (Exception ex) { DebugLog.Swallowed(ex); return null; }
    }

    /// <summary>Fabricante da placa: AMD pelo ADLX; senão o nome do adaptador de vídeo.</summary>
    private static string? NativeVendor()
    {
        if (_nativeVendorKnown) return _nativeVendor;
        string? vendor = null;
        try
        {
#if WINDOWS
            if (AmdGraphics.Available) vendor = "amd";
            else
            {
                using var searcher = new System.Management.ManagementObjectSearcher("SELECT Name FROM Win32_VideoController");
                foreach (var o in searcher.Get())
                {
                    var name = (o["Name"] as string ?? "").ToLowerInvariant();
                    if (name.Contains("nvidia") || name.Contains("geforce")) { vendor = "nvidia"; break; }
                    if (name.Contains("radeon") || name.Contains("amd")) vendor ??= "amd";
                    else if (name.Contains("intel") || name.Contains("arc")) vendor ??= "intel";
                }
            }
#endif
        }
        catch (Exception ex) { DebugLog.Swallowed(ex); }
        _nativeVendor = vendor;
        _nativeVendorKnown = true;
        return vendor;
    }

    /// <summary>null = sem dados deste jogo, ou o resumo ainda está carregando.</summary>
    public static GameEnergyInfo? Get(string gameId)
    {
        lock (Gate)
        {
            if (_byGame is not null) return _byGame.GetValueOrDefault(gameId);
        }
        if (Volatile.Read(ref _loading) == 0) Reload();
        return null;
    }

    /// <summary>Refaz o resumo (ex.: uma sessão acabou de ser gravada).</summary>
    public static void Reload()
    {
        Interlocked.Exchange(ref _dirty, 1);
        if (Interlocked.Exchange(ref _loading, 1) == 1) return; // a carga em curso refaz no fim
        Interlocked.Exchange(ref _dirty, 0);
        _ = Task.Run(() =>
        {
            try
            {
                var built = Build(SessionDiaryStore.Shared.Load(), MaxDeviceWatts());
                lock (Gate) _byGame = built;
            }
            catch (Exception ex)
            {
                DebugLog.Swallowed(ex);
                lock (Gate) _byGame ??= new Dictionary<string, GameEnergyInfo>();
            }
            finally
            {
                Interlocked.Exchange(ref _loading, 0);
            }
            try { Changed?.Invoke(); }
            catch (Exception ex) { DebugLog.Swallowed(ex); }
            // Pediram de novo enquanto carregava (ex.: uma sessão acabou de ser gravada): refaz.
            if (Interlocked.CompareExchange(ref _dirty, 0, 0) == 1) Reload();
        });
    }

    /// <summary>Teto de TDP do aparelho (na tomada, que é o mais alto). 0 = desconhecido.</summary>
    public static int MaxDeviceWatts()
    {
        try { return OperatingSystem.IsWindows() ? DeviceTdpLimits.For(true).SplMax : 0; }
        catch (Exception ex) { DebugLog.Swallowed(ex); return 0; }
    }

    private static Dictionary<string, GameEnergyInfo> Build(IReadOnlyList<SessionRecord> sessions, int maxWatts)
    {
        var culture = System.Globalization.CultureInfo.GetCultureInfo("pt-BR");
        var result = new Dictionary<string, GameEnergyInfo>();
        foreach (var group in sessions.GroupBy(s => s.GameId))
        {
            var list = group.OrderBy(s => s.StartedUtc).ToList();
            var guide = EnergyGuide.Build(list, maxWatts);

            // Última sessão que mediu alguma coisa: consumo na bateria e/ou FPS.
            string? lastText = null;
            var last = list.LastOrDefault(s =>
                s.AvgFps is > 0 || (s.AvgBatteryWatts is > 0 && s.BatterySeconds >= SessionDiaryStore.MinBatterySecondsForEnergy));
            if (last is not null)
            {
                var parts = new List<string>();
                if (last.AvgBatteryWatts is > 0 && last.BatterySeconds >= SessionDiaryStore.MinBatterySecondsForEnergy)
                    parts.Add(last.AvgBatteryWatts.Value.ToString("0.0", culture) + " W");
                if (last.AvgFps is > 0) parts.Add(last.AvgFps.Value.ToString("0", culture) + " FPS");
                lastText = string.Join(" · ", parts);
            }

            if (guide is null && lastText is null) continue;
            var guideText = guide is { HasAnyMeasurement: true } ? guide.ShortText() : null;
            if (guideText is null && lastText is null) continue;
            GameInsight? insight = null;
            try { insight = GameInsight.Build(list, maxWatts, OptionsFor(group.Key)); } catch (Exception ex) { DebugLog.Swallowed(ex); }
            result[group.Key] = new GameEnergyInfo(guideText, lastText, guide, insight);
        }
        return result;
    }
}
