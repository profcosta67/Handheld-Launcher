using HandheldLauncher.Core.Services.Recipes;
using Xunit;

namespace HandheldLauncher.Core.Tests;

public class RecipeResolverTests
{
    private static GameRecipeStore NewStore(out string path)
    {
        path = Path.Combine(Path.GetTempPath(), $"recipes-{Guid.NewGuid():N}.json");
        return new GameRecipeStore(path);
    }

    [Fact]
    public void ScreenRecipeThenOwnThenDefault()
    {
        var store = NewStore(out var path);
        try
        {
            store.Save(new GameRecipe { GameId = "dg", Title = "Days Gone", TdpProfile = "Custom:20", DisplayKey = "1920x1200" });
            store.Save(new GameRecipe { GameId = RecipeResolver.DefaultId, Title = RecipeResolver.DefaultTitle, TdpProfile = "Auto", SmartTargetFps = 30 });

            // Monitor, sem receita de dock ainda: vale a do jogo.
            var (r1, k1) = RecipeResolver.Resolve(store, "dg", "Days Gone", "2560x1440", false);
            Assert.Equal(RecipeResolver.Kind.Game, k1);
            Assert.Equal("Custom:20", r1!.TdpProfile);

            // Salvar no monitor vira a receita de dock.
            var saveId = RecipeResolver.SaveId(store, "dg", "2560x1440");
            Assert.Equal("dg@2560x1440", saveId);
            store.Save(new GameRecipe { GameId = saveId, Title = "Days Gone (tela 2560x1440)", TdpProfile = "Custom:35", DisplayKey = "2560x1440" });
            var (r2, k2) = RecipeResolver.Resolve(store, "dg", "Days Gone", "2560x1440", false);
            Assert.Equal(RecipeResolver.Kind.Screen, k2);
            Assert.Equal("dg", r2!.GameId);
            Assert.Equal("Custom:35", r2.TdpProfile);
            // No portátil continua a do jogo.
            Assert.Equal("Custom:20", RecipeResolver.Resolve(store, "dg", "Days Gone", "1920x1200", false).Recipe!.TdpProfile);
            Assert.Equal("dg", RecipeResolver.SaveId(store, "dg", "1920x1200"));

            // Jogo sem receita: padrão; programa: nada.
            var (r3, k3) = RecipeResolver.Resolve(store, "fc", "FC", "1920x1200", false);
            Assert.Equal(RecipeResolver.Kind.Default, k3);
            Assert.Equal("fc", r3!.GameId);
            Assert.Equal(RecipeResolver.Kind.None, RecipeResolver.Resolve(store, "chrome", "Chrome", "1920x1200", true).Kind);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
}
