using System.Text.Json;

namespace HandheldLauncher.Core.Services.Recipes;

/// <summary>
/// Receitas por jogo, num arquivo próprio (recipes.json), pelo mesmo motivo da meta do TDP:
/// a janela de Configurações grava o settings.json inteiro que abriu. Gravação atômica
/// (arquivo temporário + troca); arquivo estragado vira ".bad" e recomeça vazio.
/// </summary>
public sealed class GameRecipeStore
{
    private static readonly Lazy<GameRecipeStore> _shared = new(() => new GameRecipeStore());
    public static GameRecipeStore Shared => _shared.Value;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _path;
    private readonly object _gate = new();
    private Dictionary<string, GameRecipe>? _entries;

    public GameRecipeStore(string? pathOverride = null)
    {
        _path = pathOverride ?? Path.Combine(
            Path.GetDirectoryName(AppSettingsStore.DefaultPath) ?? ".", "recipes.json");
    }

    /// <summary>Cópia da receita do jogo (alterar a cópia não muda a guardada), ou null.</summary>
    public GameRecipe? Get(string? gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId)) return null;
        lock (_gate)
        {
            return Load().TryGetValue(gameId, out var r) ? Clone(r) : null;
        }
    }

    public IReadOnlyList<GameRecipe> All()
    {
        lock (_gate) return Load().Values.Select(Clone).ToList();
    }

    /// <summary>Guarda a receita (substitui a anterior do mesmo jogo). Receita vazia e sem notas apaga.</summary>
    public bool Save(GameRecipe recipe)
    {
        if (string.IsNullOrWhiteSpace(recipe.GameId)) return false;
        lock (_gate)
        {
            var all = Load();
            if (recipe.IsEmpty && string.IsNullOrWhiteSpace(recipe.Notes))
                all.Remove(recipe.GameId);
            else
            {
                var copy = Clone(recipe);
                copy.UpdatedUtc = DateTime.UtcNow;
                all[recipe.GameId] = copy;
            }
            return Persist(all);
        }
    }

    public bool Remove(string gameId)
    {
        lock (_gate)
        {
            var all = Load();
            return !all.Remove(gameId) || Persist(all);
        }
    }

    private bool Persist(Dictionary<string, GameRecipe> all)
    {
        try
        {
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(all, Json));
            File.Move(tmp, _path, overwrite: true);
            return true;
        }
        catch
        {
            return false; // fica na memória até fechar
        }
    }

    private Dictionary<string, GameRecipe> Load()
    {
        if (_entries is not null) return _entries;
        try
        {
            if (File.Exists(_path))
                _entries = JsonSerializer.Deserialize<Dictionary<string, GameRecipe>>(File.ReadAllText(_path)) is { } loaded
                    ? new Dictionary<string, GameRecipe>(loaded, StringComparer.OrdinalIgnoreCase)
                    : null;
        }
        catch (JsonException)
        {
            try { File.Move(_path, _path + ".bad", overwrite: true); } catch { }
            _entries = null;
        }
        catch
        {
            return new Dictionary<string, GameRecipe>();
        }
        return _entries ??= new Dictionary<string, GameRecipe>(StringComparer.OrdinalIgnoreCase);
    }

    private static GameRecipe Clone(GameRecipe r) =>
        JsonSerializer.Deserialize<GameRecipe>(JsonSerializer.Serialize(r))!;
}
