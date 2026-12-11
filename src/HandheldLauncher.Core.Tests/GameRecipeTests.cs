using HandheldLauncher.Core.Services.Recipes;
using Xunit;

namespace HandheldLauncher.Core.Tests;

public class GameRecipeTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "hl-recipes-" + Guid.NewGuid().ToString("N"));
    private string Journal => Path.Combine(_dir, "recipe-restore.json");

    public GameRecipeTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private sealed class FakeKnob : IRecipeKnob
    {
        public FakeKnob(string name, string value) { Name = name; Value = value; }
        public string Name { get; }
        public string? Value;
        public bool FailWrites;
        public bool IgnoreWrites;
        public bool ThrowOnWrite;
        public bool Unreadable;
        public List<string> Writes = new();
        public string? Read() => Unreadable ? null : Value;
        public bool Write(string value)
        {
            if (ThrowOnWrite) throw new InvalidOperationException("driver");
            if (FailWrites) return false;
            Writes.Add(value);
            if (!IgnoreWrites) Value = value;
            return true;
        }
    }

    private static GameRecipe Za() => new()
    {
        GameId = "port_za", Title = "Pokémon Z-A",
        TdpProfile = "Auto", SmartTargetFps = 30, FanProfile = "Desempenho", RefreshHz = 60,
    };

    [Fact]
    public void AppliesInOrderAndRestoresEverything()
    {
        var tdp = new FakeKnob(RecipeKnobs.Tdp, "Custom:20");
        var target = new FakeKnob(RecipeKnobs.SmartTarget, "60");
        var fan = new FakeKnob(RecipeKnobs.Fan, "Automático");
        var hz = new FakeKnob(RecipeKnobs.RefreshHz, "144");
        var a = new RecipeApplier(new[] { tdp, target, fan, hz }, Journal);

        var (rep, first) = a.Apply(Za());
        Assert.Null(first);
        Assert.True(rep.AllOk);
        Assert.Equal(4, rep.Changed);
        Assert.Equal(("Auto", "30", "Desempenho", "60"), (tdp.Value, target.Value, fan.Value, hz.Value));
        Assert.True(File.Exists(Journal));

        var back = a.Restore()!;
        Assert.True(back.AllOk);
        Assert.Equal(("Custom:20", "60", "Automático", "144"), (tdp.Value, target.Value, fan.Value, hz.Value));
        Assert.False(File.Exists(Journal));
        Assert.Null(a.Restore());
    }

    [Fact]
    public void SurvivesALauncherCrashBetweenApplyAndRestore()
    {
        var tdp = new FakeKnob(RecipeKnobs.Tdp, "Custom:20");
        new RecipeApplier(new[] { tdp }, Journal).Apply(new GameRecipe { GameId = "g", TdpProfile = "Custom:30" });
        Assert.Equal("Custom:30", tdp.Value);

        // "reinício": um aplicador novo acha o diário no disco e desfaz
        var fresh = new RecipeApplier(new[] { tdp }, Journal);
        Assert.NotNull(fresh.Pending());
        Assert.True(fresh.Restore()!.AllOk);
        Assert.Equal("Custom:20", tdp.Value);
    }

    [Fact]
    public void NeverStacksRecipes_PendingIsRestoredFirst()
    {
        var tdp = new FakeKnob(RecipeKnobs.Tdp, "Custom:20");
        var a = new RecipeApplier(new[] { tdp }, Journal);
        a.Apply(new GameRecipe { GameId = "a", TdpProfile = "Custom:30" });
        var (rep, first) = a.Apply(new GameRecipe { GameId = "b", TdpProfile = "Custom:12" });
        Assert.NotNull(first);
        Assert.Equal("Custom:12", tdp.Value);
        a.Restore();
        Assert.Equal("Custom:20", tdp.Value);   // volta ao original, não ao do jogo A
    }

    [Fact]
    public void FailuresAreReportedAndNotJournaled()
    {
        var tdp = new FakeKnob(RecipeKnobs.Tdp, "Custom:20") { FailWrites = true };
        var fan = new FakeKnob(RecipeKnobs.Fan, "Normal") { ThrowOnWrite = true };
        var a = new RecipeApplier(new[] { tdp, fan }, Journal);
        var (rep, _) = a.Apply(new GameRecipe { GameId = "g", TdpProfile = "Custom:30", FanProfile = "Boost", HudPreset = "Mínimo" });

        Assert.False(rep.AllOk);
        Assert.Equal(RecipeStepStatus.Failed, rep.Steps.Single(s => s.Knob == RecipeKnobs.Tdp).Status);
        Assert.Equal("driver", rep.Steps.Single(s => s.Knob == RecipeKnobs.Fan).Error);
        Assert.Equal(RecipeStepStatus.Unsupported, rep.Steps.Single(s => s.Knob == RecipeKnobs.Hud).Status);
        Assert.Contains("FALHOU", rep.Summary());
        Assert.Null(a.Pending());   // nada mudou: nada a desfazer
    }

    [Fact]
    public void UnverifiedWriteIsStillUndone()
    {
        var hz = new FakeKnob(RecipeKnobs.RefreshHz, "144") { IgnoreWrites = true };
        var a = new RecipeApplier(new[] { hz }, Journal);
        var (rep, _) = a.Apply(new GameRecipe { GameId = "g", RefreshHz = 60 });
        Assert.Equal(RecipeStepStatus.Unverified, rep.Steps[0].Status);
        Assert.NotNull(a.Pending());
    }

    [Fact]
    public void DoesNotTouchWhatItCannotRead()
    {
        var fan = new FakeKnob(RecipeKnobs.Fan, "Normal") { Unreadable = true };
        var a = new RecipeApplier(new[] { fan }, Journal);
        var (rep, _) = a.Apply(new GameRecipe { GameId = "g", FanProfile = "Boost" });
        Assert.Empty(fan.Writes);
        Assert.Equal(RecipeStepStatus.Failed, rep.Steps[0].Status);
    }

    [Fact]
    public void AlreadySetIsNotChangedNorJournaled()
    {
        var tdp = new FakeKnob(RecipeKnobs.Tdp, "Custom:20");
        var a = new RecipeApplier(new[] { tdp }, Journal);
        var (rep, _) = a.Apply(new GameRecipe { GameId = "g", TdpProfile = "custom:20" });
        Assert.Equal(RecipeStepStatus.AlreadySet, rep.Steps[0].Status);
        Assert.Empty(tdp.Writes);
        Assert.Null(a.Pending());
    }

    [Fact]
    public void FailedRestoreStaysPendingForNextTime()
    {
        var tdp = new FakeKnob(RecipeKnobs.Tdp, "Custom:20");
        var a = new RecipeApplier(new[] { tdp }, Journal);
        a.Apply(new GameRecipe { GameId = "g", TdpProfile = "Custom:30" });
        tdp.FailWrites = true;
        Assert.False(a.Restore()!.AllOk);
        Assert.NotNull(a.Pending());
        tdp.FailWrites = false;
        Assert.True(a.Restore()!.AllOk);
        Assert.Equal("Custom:20", tdp.Value);
    }

    [Fact]
    public void DisabledRecipeChangesNothing()
    {
        var tdp = new FakeKnob(RecipeKnobs.Tdp, "Custom:20");
        var r = Za(); r.Enabled = false;
        var (rep, _) = new RecipeApplier(new[] { tdp }, Journal).Apply(r);
        Assert.Empty(rep.Steps);
        Assert.Equal("Custom:20", tdp.Value);
    }

    [Fact]
    public void SmartTargetOnlyWithAuto_MultiplierOnlyWithLosslessOn()
    {
        var r = new GameRecipe { TdpProfile = "Custom:15", SmartTargetFps = 40, LosslessEnabled = false, LosslessMultiplier = 2 };
        var knobs = r.Settings().Select(s => s.Knob).ToList();
        Assert.DoesNotContain(RecipeKnobs.SmartTarget, knobs);
        Assert.DoesNotContain(RecipeKnobs.LosslessMultiplier, knobs);
        Assert.Contains(RecipeKnobs.Lossless, knobs);
    }

    [Fact]
    public void StoreKeepsRecipesPerGameAcrossRestarts()
    {
        var path = Path.Combine(_dir, "recipes.json");
        var s = new GameRecipeStore(path);
        Assert.True(s.Save(Za()));
        Assert.True(s.Save(new GameRecipe { GameId = "steam_fc27", Title = "FC 27", TdpProfile = "Custom:18" }));

        var again = new GameRecipeStore(path);
        Assert.Equal("Desempenho", again.Get("PORT_ZA")!.FanProfile);   // id sem diferença de maiúsculas
        Assert.Equal("Custom:18", again.Get("steam_fc27")!.TdpProfile);
        Assert.Null(again.Get("steam_fc27")!.FanProfile);

        var copy = again.Get("port_za")!; copy.FanProfile = "Boost";
        Assert.Equal("Desempenho", again.Get("port_za")!.FanProfile);   // cópia não muda a guardada

        Assert.True(again.Save(new GameRecipe { GameId = "steam_fc27" }));  // vazia e sem notas apaga
        Assert.Null(new GameRecipeStore(path).Get("steam_fc27"));
    }

    [Fact]
    public void CorruptStoreStartsEmptyAndKeepsABackup()
    {
        var path = Path.Combine(_dir, "recipes.json");
        File.WriteAllText(path, "{ estragado");
        var s = new GameRecipeStore(path);
        Assert.Null(s.Get("x"));
        Assert.True(File.Exists(path + ".bad"));
    }
}
