using HandheldLauncher.Core.Services.Graphics;

namespace HandheldLauncher.App.Platform;

/// <summary>
/// 0.30 — Qual geração de quadros está ligada agora (o Quick Settings atualiza a cada troca e
/// a cada leitura do driver). O HUD lê daqui para o indicador "FG".
/// </summary>
internal static class FrameGenStatus
{
    private static volatile int _source;

    public static FrameGenSource Source
    {
        get => (FrameGenSource)_source;
        set => _source = (int)value;
    }
}
