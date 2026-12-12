using System.Text.Json;

namespace HandheldLauncher.Core.Services.Recipes;

/// <summary>Resultado de um ajuste ao aplicar ou restaurar.</summary>
public enum RecipeStepStatus
{
    /// <summary>Aplicado e conferido.</summary>
    Applied,
    /// <summary>Já estava no valor pedido.</summary>
    AlreadySet,
    /// <summary>Mudou, mas a leitura depois não bateu (fica como aviso).</summary>
    Unverified,
    /// <summary>Não aplicou.</summary>
    Failed,
    /// <summary>O launcher não sabe mexer nisso neste aparelho.</summary>
    Unsupported,
}

public sealed record RecipeStep(string Knob, string Wanted, string? Before, RecipeStepStatus Status, string? Error = null)
{
    public bool Ok => Status is RecipeStepStatus.Applied or RecipeStepStatus.AlreadySet;
}

/// <summary>O que foi feito numa aplicação ou restauração (para mostrar e para o log).</summary>
public sealed record RecipeReport(string GameId, string Title, IReadOnlyList<RecipeStep> Steps)
{
    public bool AllOk => Steps.All(s => s.Ok);
    public int Changed => Steps.Count(s => s.Status is RecipeStepStatus.Applied or RecipeStepStatus.Unverified);

    /// <summary>Uma linha para o log e para o aviso na tela.</summary>
    public string Summary()
    {
        if (Steps.Count == 0) return "nada a mudar";
        return string.Join(", ", Steps.Select(s => s.Status switch
        {
            RecipeStepStatus.Applied => $"{RecipeKnobs.Label(s.Knob)} {RecipeKnobs.ValueText(s.Wanted)}",
            RecipeStepStatus.AlreadySet => $"{RecipeKnobs.Label(s.Knob)} {RecipeKnobs.ValueText(s.Wanted)} (já estava)",
            RecipeStepStatus.Unverified => $"{RecipeKnobs.Label(s.Knob)} {RecipeKnobs.ValueText(s.Wanted)} (não conferido)",
            RecipeStepStatus.Unsupported => $"{RecipeKnobs.Label(s.Knob)}: não disponível",
            _ => $"{RecipeKnobs.Label(s.Knob)}: FALHOU{(s.Error is null ? "" : $" ({s.Error})")}",
        }));
    }
}

/// <summary>
/// Diário de restauração: o que estava antes de a receita mudar. Vai para o disco ANTES de cada
/// mudança, então um fechamento inesperado do launcher, do jogo ou uma suspensão não deixam o
/// aparelho diferente: na próxima abertura o launcher encontra o diário e desfaz.
/// </summary>
public sealed class RecipeJournal
{
    public string GameId { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTime StartedUtc { get; set; }
    /// <summary>Valores anteriores, na ordem em que foram mudados.</summary>
    public List<JournalEntry> Previous { get; set; } = new();

    public sealed class JournalEntry
    {
        public string Knob { get; set; } = "";
        public string Value { get; set; } = "";
    }
}

/// <summary>
/// Aplica e restaura receitas por cima de <see cref="IRecipeKnob"/>s. Só aqui as regras:
/// <list type="bullet">
/// <item>o valor anterior é gravado no diário antes de cada mudança;</item>
/// <item>cada mudança é conferida lendo de novo;</item>
/// <item>restaurar desfaz na ordem inversa e apaga o diário só se tudo voltou;</item>
/// <item>aplicar com um diário pendente primeiro restaura (nunca empilha receitas).</item>
/// </list>
/// </summary>
public sealed class RecipeApplier
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly Dictionary<string, IRecipeKnob> _knobs;
    private readonly string _journalPath;
    private readonly object _gate = new();

    public RecipeApplier(IEnumerable<IRecipeKnob> knobs, string? journalPath = null)
    {
        _knobs = knobs.ToDictionary(k => k.Name, StringComparer.OrdinalIgnoreCase);
        _journalPath = journalPath ?? Path.Combine(
            Path.GetDirectoryName(AppSettingsStore.DefaultPath) ?? ".", "recipe-restore.json");
    }

    /// <summary>Há algo para desfazer (de agora ou de uma sessão que terminou mal)?</summary>
    public RecipeJournal? Pending()
    {
        lock (_gate) return ReadJournal();
    }

    /// <summary>Aplica a receita. Se houver diário pendente de outra sessão, restaura antes.</summary>
    public (RecipeReport Applied, RecipeReport? RestoredFirst) Apply(GameRecipe recipe)
    {
        lock (_gate)
        {
            RecipeReport? restored = null;
            if (ReadJournal() is not null) restored = RestoreLocked();

            var journal = new RecipeJournal { GameId = recipe.GameId, Title = recipe.Title, StartedUtc = DateTime.UtcNow };
            var steps = new List<RecipeStep>();
            if (!recipe.Enabled) return (new RecipeReport(recipe.GameId, recipe.Title, steps), restored);

            foreach (var (name, wanted) in recipe.Settings())
            {
                if (!_knobs.TryGetValue(name, out var knob))
                {
                    steps.Add(new RecipeStep(name, wanted, null, RecipeStepStatus.Unsupported));
                    continue;
                }
                string? before;
                try { before = knob.Read(); }
                catch (Exception ex) { steps.Add(new RecipeStep(name, wanted, null, RecipeStepStatus.Failed, "leitura: " + ex.Message)); continue; }

                if (Same(before, wanted))
                {
                    steps.Add(new RecipeStep(name, wanted, before, RecipeStepStatus.AlreadySet));
                    continue;
                }
                if (before is null)
                {
                    // Sem saber o valor de antes não dá para desfazer: não mexe.
                    steps.Add(new RecipeStep(name, wanted, null, RecipeStepStatus.Failed, "não deu para ler o valor atual"));
                    continue;
                }

                journal.Previous.Add(new RecipeJournal.JournalEntry { Knob = name, Value = before });
                WriteJournal(journal);   // antes de mudar: se cair agora, a próxima abertura desfaz

                bool wrote;
                string? error = null;
                try { wrote = knob.Write(wanted); }
                catch (Exception ex) { wrote = false; error = ex.Message; }

                if (!wrote)
                {
                    journal.Previous.RemoveAt(journal.Previous.Count - 1);
                    WriteJournal(journal);
                    steps.Add(new RecipeStep(name, wanted, before, RecipeStepStatus.Failed, error));
                    continue;
                }
                string? after = null;
                try { after = knob.Read(); } catch { }
                steps.Add(new RecipeStep(name, wanted, before, Same(after, wanted) ? RecipeStepStatus.Applied : RecipeStepStatus.Unverified));
            }

            if (journal.Previous.Count == 0) DeleteJournal();
            return (new RecipeReport(recipe.GameId, recipe.Title, steps), restored);
        }
    }

    /// <summary>Desfaz o que o diário guarda. Null se não havia nada.</summary>
    public RecipeReport? Restore()
    {
        lock (_gate) return ReadJournal() is null ? null : RestoreLocked();
    }

    private RecipeReport RestoreLocked()
    {
        var journal = ReadJournal()!;
        var steps = new List<RecipeStep>();
        var left = new List<RecipeJournal.JournalEntry>();
        for (var i = journal.Previous.Count - 1; i >= 0; i--)
        {
            var e = journal.Previous[i];
            if (!_knobs.TryGetValue(e.Knob, out var knob))
            {
                steps.Add(new RecipeStep(e.Knob, e.Value, null, RecipeStepStatus.Unsupported));
                continue; // aparelho sem esse ajuste agora: não há como desfazer, não fica pendente para sempre
            }
            string? now = null;
            try { now = knob.Read(); } catch { }
            if (Same(now, e.Value)) { steps.Add(new RecipeStep(e.Knob, e.Value, now, RecipeStepStatus.AlreadySet)); continue; }

            bool wrote;
            string? error = null;
            try { wrote = knob.Write(e.Value); }
            catch (Exception ex) { wrote = false; error = ex.Message; }
            if (!wrote)
            {
                left.Insert(0, e);
                steps.Add(new RecipeStep(e.Knob, e.Value, now, RecipeStepStatus.Failed, error));
                continue;
            }
            string? after = null;
            try { after = knob.Read(); } catch { }
            steps.Add(new RecipeStep(e.Knob, e.Value, now, Same(after, e.Value) ? RecipeStepStatus.Applied : RecipeStepStatus.Unverified));
        }

        if (left.Count == 0) DeleteJournal();
        else { journal.Previous = left; WriteJournal(journal); }   // tenta de novo na próxima
        return new RecipeReport(journal.GameId, journal.Title, steps);
    }

    private static bool Same(string? a, string? b) =>
        a is not null && b is not null && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Cópia em memória do diário: vale mesmo se o disco falhar.</summary>
    private RecipeJournal? _current;

    private RecipeJournal? ReadJournal()
    {
        if (_current is { Previous.Count: > 0 }) return _current;
        try
        {
            if (!File.Exists(_journalPath)) return null;
            var j = JsonSerializer.Deserialize<RecipeJournal>(File.ReadAllText(_journalPath));
            return j is { Previous.Count: > 0 } ? j : null;
        }
        catch { return null; }
    }

    private void WriteJournal(RecipeJournal journal)
    {
        _current = journal.Previous.Count > 0 ? journal : null;
        try
        {
            var dir = Path.GetDirectoryName(_journalPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = _journalPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(journal, Json));
            File.Move(tmp, _journalPath, overwrite: true);
        }
        catch { /* sem disco: a restauração ao fechar ainda funciona pela cópia em memória */ }
    }

    private void DeleteJournal()
    {
        _current = null;
        try { File.Delete(_journalPath); } catch { }
    }
}
