namespace HandheldLauncher.Core.Services.Recipes;

/// <summary>
/// Um ajuste do aparelho que a receita sabe ler, mudar e conferir. As implementações reais
/// (TDP, ventoinha, tela, Lossless, HUD) ficam no app; aqui só o contrato.
/// </summary>
public interface IRecipeKnob
{
    /// <summary>Nome estável (ver <see cref="RecipeKnobs"/>).</summary>
    string Name { get; }

    /// <summary>Valor atual, no mesmo formato da receita; null se não deu para ler.</summary>
    string? Read();

    /// <summary>Aplica o valor. Falso (ou exceção) = não aplicou.</summary>
    bool Write(string value);
}
