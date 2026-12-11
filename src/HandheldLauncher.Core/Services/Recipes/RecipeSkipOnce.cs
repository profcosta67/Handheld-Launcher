namespace HandheldLauncher.Core.Services.Recipes;

/// <summary>
/// 0.29 — "Jogar sem a receita (só desta vez)": marca o jogo e a próxima abertura dele não
/// aplica a receita. A marca vale por <see cref="Validity"/> (se o jogo não abrir, ela some
/// sozinha e não pega uma abertura de outro dia) e é consumida na primeira abertura.
/// Fica só na memória: reiniciar o launcher volta ao normal.
/// </summary>
public sealed class RecipeSkipOnce
{
    public static readonly TimeSpan Validity = TimeSpan.FromMinutes(15);
    public static RecipeSkipOnce Shared { get; } = new();

    private readonly object _gate = new();
    private readonly Dictionary<string, DateTime> _marks = new(StringComparer.OrdinalIgnoreCase);

    public void Mark(string gameId, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(gameId)) return;
        lock (_gate) _marks[gameId] = nowUtc;
    }

    /// <summary>True se o jogo foi marcado há menos de <see cref="Validity"/>; a marca é gasta.</summary>
    public bool Consume(string? gameId, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(gameId)) return false;
        lock (_gate)
        {
            if (!_marks.Remove(gameId, out var at)) return false;
            return nowUtc - at < Validity && nowUtc >= at;
        }
    }
}
