namespace HandheldLauncher.Core.Services.Recipes;

/// <summary>
/// 0.31 — Qual receita vale ao abrir um jogo:
///  1) a receita do jogo PARA ESTA TELA (receita de dock: salva com o jogo no monitor) — chave "id@LxA";
///  2) a receita do jogo (a primeira salva; em outra tela vale sem resolução/Hz, como na 0.29);
///  3) a receita padrão (jogos sem receita própria; nunca para programas).
/// A receita escolhida volta com o GameId e o título do jogo, para o diário de restauração.
/// </summary>
public static class RecipeResolver
{
    public const string DefaultId = "__padrao__";
    public const string DefaultTitle = "Padrão (jogos sem receita)";

    public enum Kind { None, Game, Screen, Default }

    public static string ScreenId(string gameId, string displayKey) => $"{gameId}@{displayKey}";

    public static (GameRecipe? Recipe, Kind Kind) Resolve(GameRecipeStore store, string gameId, string title, string? displayKey, bool isApplication)
    {
        if (!string.IsNullOrWhiteSpace(displayKey) && Usable(store.Get(ScreenId(gameId, displayKey!))) is { } screen)
            return (AsGame(screen, gameId, title), Kind.Screen);
        if (store.Get(gameId) is { } own)
            return Usable(own) is { } ok ? (ok, Kind.Game) : (null, Kind.None);   // própria desligada: não cai no padrão
        if (!isApplication && Usable(store.Get(DefaultId)) is { } def)
            return (AsGame(def, gameId, title), Kind.Default);
        return (null, Kind.None);
    }

    /// <summary>
    /// Onde gravar "Salvar configurações do jogo": se o jogo já tem receita salva em OUTRA tela, esta
    /// vira a receita desta tela (dock); senão é a receita do jogo.
    /// </summary>
    public static string SaveId(GameRecipeStore store, string gameId, string? displayKey)
    {
        if (string.IsNullOrWhiteSpace(displayKey)) return gameId;
        if (store.Get(ScreenId(gameId, displayKey!)) is not null) return ScreenId(gameId, displayKey!);
        var own = store.Get(gameId);
        return own?.DisplayKey is { Length: > 0 } saved && !string.Equals(saved, displayKey, StringComparison.OrdinalIgnoreCase)
            ? ScreenId(gameId, displayKey!)
            : gameId;
    }

    private static GameRecipe? Usable(GameRecipe? r) => r is { Enabled: true } && !r.IsEmpty ? r : null;

    private static GameRecipe AsGame(GameRecipe r, string gameId, string title)
    {
        var copy = System.Text.Json.JsonSerializer.Deserialize<GameRecipe>(System.Text.Json.JsonSerializer.Serialize(r))!;
        copy.GameId = gameId;
        copy.Title = title;
        return copy;
    }
}
