using System.Text.Json;

namespace HandheldLauncher.Core.Services;

/// <summary>
/// 0.30 — Limite de FPS separado do TDP inteligente: vale com qualquer TDP (Normal, Desempenho,
/// fixo ou inteligente). Um limite padrão (0 = livre) e, por cima, o limite de cada jogo.
/// Arquivo próprio (não o settings.json) pelo mesmo motivo das metas do TDP inteligente: a
/// janela de Configurações grava o settings inteiro que abriu e desfaria a escolha do painel.
/// </summary>
public sealed class FpsLimitStore
{
    public const int Min = 15, Max = 240;
    /// <summary>Opções do painel (0 = livre).</summary>
    public static readonly int[] Presets = { 0, 30, 40, 60, 120 };

    private static readonly Lazy<FpsLimitStore> _shared = new(() => new FpsLimitStore());
    public static FpsLimitStore Shared => _shared.Value;

    public sealed class Data
    {
        public int Default { get; set; }
        public Dictionary<string, Entry> Games { get; set; } = new();
    }

    public sealed class Entry
    {
        public int Fps { get; set; }
        public string Title { get; set; } = "";
        public DateTime UpdatedUtc { get; set; }
    }

    private readonly string _path;
    private readonly object _gate = new();
    private Data? _data;

    public FpsLimitStore(string? pathOverride = null)
    {
        _path = pathOverride ?? Path.Combine(Path.GetDirectoryName(AppSettingsStore.DefaultPath) ?? ".", "fps-limits.json");
    }

    /// <summary>Normaliza: 0 = livre; senão entre <see cref="Min"/> e <see cref="Max"/>.</summary>
    public static int Normalize(int fps) => fps <= 0 ? 0 : Math.Clamp(fps, Min, Max);

    public int Default { get { lock (_gate) return Normalize(Load().Default); } }

    /// <summary>Limite próprio do jogo (0 = livre de propósito), ou null se segue o padrão.</summary>
    public int? Get(string? gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId)) return null;
        lock (_gate) return Load().Games.TryGetValue(gameId, out var e) ? Normalize(e.Fps) : null;
    }

    /// <summary>O que vale para o jogo: o dele, senão o padrão. 0 = livre.</summary>
    public int Effective(string? gameId) => Get(gameId) ?? Default;

    public bool SetDefault(int fps)
    {
        lock (_gate) { Load().Default = Normalize(fps); return Save(); }
    }

    /// <summary>Define o limite do jogo; null volta a seguir o padrão.</summary>
    public bool Set(string gameId, string title, int? fps)
    {
        if (string.IsNullOrWhiteSpace(gameId)) return false;
        lock (_gate)
        {
            var d = Load();
            if (fps is { } v) d.Games[gameId] = new Entry { Fps = Normalize(v), Title = title, UpdatedUtc = DateTime.UtcNow };
            else if (!d.Games.Remove(gameId)) return true;
            return Save();
        }
    }

    private Data Load()
    {
        if (_data is not null) return _data;
        try
        {
            _data = File.Exists(_path) ? JsonSerializer.Deserialize<Data>(File.ReadAllText(_path)) ?? new Data() : new Data();
        }
        catch { _data = new Data(); }
        _data.Games ??= new();
        return _data;
    }

    private bool Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_data, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, _path, overwrite: true);
            return true;
        }
        catch { return false; }   // vale até o launcher fechar (já está na memória)
    }
}
