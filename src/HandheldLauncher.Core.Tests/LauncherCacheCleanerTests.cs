using HandheldLauncher.Core.Services;
using Xunit;

namespace HandheldLauncher.Core.Tests;

public class LauncherCacheCleanerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "hl-cache-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private string Make(string rel, int bytes = 10, DateTime? modifiedUtc = null)
    {
        var p = Path.Combine(_root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, new byte[bytes]);
        if (modifiedUtc is { } m) File.SetLastWriteTimeUtc(p, m);
        return p;
    }

    [Fact]
    public void CleansOnlyCachesAndNeverTouchesUserData()
    {
        var now = DateTime.UtcNow;
        var keep = new[]
        {
            Make("settings.json"), Make("library.json"), Make("recipes.json"), Make("smart-tdp.json"),
            Make("smart-tdp-targets.json"), Make("session-diary.jsonl"), Make("sessions.jsonl"),
            Make(Path.Combine("battery", "amostras.jsonl")), Make("gamma_backup.bin"), Make("debug.log"),
            Make(Path.Combine("artwork", "steam_123_cover.png")),          // capa: pode ter sido escolhida à mão
            Make(Path.Combine("crashes", "crash-recente.txt"), modifiedUtc: now.AddDays(-2)),
            Make("recente.tmp", modifiedUtc: now.AddHours(-1)),            // pode estar sendo gravado agora
            Make(Path.Combine("xcloud", "catalog.json")),
        };
        var go = new[]
        {
            Make(Path.Combine("details-cache", "a.json"), 100), Make(Path.Combine("rawg_cache", "b.json"), 100),
            Make(Path.Combine("artwork", "achievements", "c.img"), 100),
            Make(Path.Combine("artwork", "screenshots", "d.jpg"), 100),
            Make(Path.Combine("xcloud", "images", "e_poster.jpg"), 100),
            Make("debug.old.log", 100),
            Make(Path.Combine("crashes", "crash-velho.txt"), 100, now.AddDays(-30)),
            Make("smart-tdp.json.tmp", 100, now.AddDays(-3)),
            Make("library.json.bad", 100),
        };

        var cats = LauncherCacheCleaner.Scan(_root, now);
        Assert.Equal(go.Length, cats.Sum(c => c.Files.Count));
        Assert.Equal(900, cats.Sum(c => c.Bytes));

        var (freed, skipped) = LauncherCacheCleaner.Clean(_root, cats);
        Assert.Equal(900, freed);
        Assert.Equal(0, skipped);
        Assert.All(go, f => Assert.False(File.Exists(f), f));
        Assert.All(keep, f => Assert.True(File.Exists(f), f));
    }

    [Fact]
    public void RefusesProtectedOrOutsideFilesEvenIfAsked()
    {
        var settings = Make("settings.json");
        var outside = Path.Combine(Path.GetTempPath(), "hl-fora-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(outside, "x");
        try
        {
            var bogus = new LauncherCacheCleaner.Category("x", "x", new[] { settings, outside }, 2);
            var (_, skipped) = LauncherCacheCleaner.Clean(_root, new[] { bogus });
            Assert.Equal(2, skipped);
            Assert.True(File.Exists(settings));
            Assert.True(File.Exists(outside));
        }
        finally { File.Delete(outside); }
    }

    [Fact]
    public void EmptyFolderHasNothingToClean()
    {
        Directory.CreateDirectory(_root);
        Assert.Empty(LauncherCacheCleaner.Scan(_root, DateTime.UtcNow));
        Assert.Empty(LauncherCacheCleaner.Scan(Path.Combine(_root, "nao-existe"), DateTime.UtcNow));
    }
}
