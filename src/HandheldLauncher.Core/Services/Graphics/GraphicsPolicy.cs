namespace HandheldLauncher.Core.Services.Graphics;

/// <summary>0.30: de onde vem a geração de quadros.</summary>
public enum FrameGenSource { Off, Amd, Lossless }

/// <summary>0.30: os recursos gráficos que o launcher liga/desliga e o que pode brigar com eles.</summary>
public sealed record GraphicsState
{
    public FrameGenSource FrameGen { get; init; }
    public bool AntiLag { get; init; }
    public bool Sharpening { get; init; }
    /// <summary>Radeon Super Resolution (ampliação de imagem do driver).</summary>
    public bool Rsr { get; init; }
    /// <summary>FSR 4.1 pelo driver (troca o FSR 3.1 dos jogos DirectX 12).</summary>
    public bool Fsr4 { get; init; }
    public bool Chill { get; init; }
    /// <summary>Limite de FPS do TDP inteligente.</summary>
    public bool SmartFpsLimit { get; init; }
    /// <summary>O jogo tem geração de quadros própria ligada (lida do arquivo de configuração), se souber.</summary>
    public bool? GameFrameGen { get; init; }
}

public enum GraphicsFeature { FrameGen, AntiLag, Sharpening, Rsr, Fsr4, Chill, SmartFpsLimit }

/// <summary>
/// 0.30 — Regras para nunca ligar duas coisas que brigam (pedido do usuário em 11/12):
/// <list type="bullet">
/// <item>uma geração de quadros só: AMD (AFMF) ou Lossless, e nenhuma se o jogo já tem a dele ligada;</item>
/// <item>um ampliador de imagem só: RSR não junto com o Lossless nem com o FSR 4.1 do driver;</item>
/// <item>nitidez do driver não junto com o RSR (ele já aplica nitidez);</item>
/// <item>um limitador de FPS só: Chill não junto com o limite do TDP inteligente.</item>
/// </list>
/// Ligar algo que conflita com outra coisa que o launcher controla desliga a outra (e avisa);
/// conflito com o que o launcher não controla (a geração de quadros do jogo) recusa.
/// </summary>
public static class GraphicsPolicy
{
    public sealed record Decision(bool Allowed, GraphicsState State, IReadOnlyList<string> Notes);

    public static Decision Request(GraphicsState current, GraphicsFeature feature, bool on, FrameGenSource frameGen = FrameGenSource.Off)
    {
        var notes = new List<string>();
        var s = current;

        if (!on)
        {
            s = feature switch
            {
                GraphicsFeature.FrameGen => s with { FrameGen = FrameGenSource.Off },
                GraphicsFeature.AntiLag => s with { AntiLag = false },
                GraphicsFeature.Sharpening => s with { Sharpening = false },
                GraphicsFeature.Rsr => s with { Rsr = false },
                GraphicsFeature.Fsr4 => s with { Fsr4 = false },
                GraphicsFeature.Chill => s with { Chill = false },
                GraphicsFeature.SmartFpsLimit => s with { SmartFpsLimit = false },
                _ => s,
            };
            return new Decision(true, s, notes);
        }

        switch (feature)
        {
            case GraphicsFeature.FrameGen:
                if (frameGen == FrameGenSource.Off) return new Decision(true, s with { FrameGen = FrameGenSource.Off }, notes);
                if (s.GameFrameGen == true)
                    return Refuse(current, "O jogo já está com a geração de quadros dele ligada. Desligue no jogo para usar esta.");
                if (s.FrameGen != FrameGenSource.Off && s.FrameGen != frameGen)
                    notes.Add($"{Name(s.FrameGen)} desligada: só uma geração de quadros por vez.");
                if (frameGen == FrameGenSource.Lossless && s.Rsr)
                {
                    notes.Add("Radeon Super Resolution desligado: com o Lossless, um ampliador de imagem só.");
                    s = s with { Rsr = false };
                }
                return new Decision(true, s with { FrameGen = frameGen }, notes);

            case GraphicsFeature.Rsr:
                if (s.FrameGen == FrameGenSource.Lossless)
                    return Refuse(current, "Com o Lossless ligado, o Radeon Super Resolution fica desligado (um ampliador de imagem só).");
                if (s.Sharpening)
                {
                    notes.Add("Nitidez desligada: o Radeon Super Resolution já aplica nitidez.");
                    s = s with { Sharpening = false };
                }
                if (s.Fsr4)
                {
                    notes.Add("FSR 4.1 desligado: uma ampliação de imagem só.");
                    s = s with { Fsr4 = false };
                }
                return new Decision(true, s with { Rsr = true }, notes);

            case GraphicsFeature.Fsr4:
                if (s.Rsr)
                {
                    notes.Add("Radeon Super Resolution desligado: uma ampliação de imagem só.");
                    s = s with { Rsr = false };
                }
                return new Decision(true, s with { Fsr4 = true }, notes);

            case GraphicsFeature.Sharpening:
                if (s.Rsr)
                    return Refuse(current, "Com o Radeon Super Resolution ligado a nitidez já está aplicada.");
                return new Decision(true, s with { Sharpening = true }, notes);

            case GraphicsFeature.Chill:
                if (s.SmartFpsLimit)
                {
                    notes.Add("Limite de FPS do TDP inteligente desligado: um limitador de FPS só.");
                    s = s with { SmartFpsLimit = false };
                }
                return new Decision(true, s with { Chill = true }, notes);

            case GraphicsFeature.SmartFpsLimit:
                if (s.Chill)
                {
                    notes.Add("Radeon Chill desligado: um limitador de FPS só.");
                    s = s with { Chill = false };
                }
                return new Decision(true, s with { SmartFpsLimit = true }, notes);

            case GraphicsFeature.AntiLag:
                return new Decision(true, s with { AntiLag = true }, notes);
        }
        return new Decision(true, s, notes);
    }

    public static string Name(FrameGenSource source) => source switch
    {
        FrameGenSource.Amd => "Geração de quadros da AMD",
        FrameGenSource.Lossless => "Geração de quadros do Lossless",
        _ => "Geração de quadros",
    };

    private static Decision Refuse(GraphicsState current, string why) => new(false, current, new[] { why });
}
