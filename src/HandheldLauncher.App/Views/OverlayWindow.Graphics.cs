using HandheldLauncher.App.Diagnostics;
using HandheldLauncher.App.Platform;
using HandheldLauncher.Core.Services;
using HandheldLauncher.Core.Services.Graphics;

namespace HandheldLauncher.App.Views;

/// <summary>
/// 0.30 — Geração de quadros (AMD no driver ou Lossless) e recursos do driver AMD no Quick
/// Settings, sempre passando pelo <see cref="GraphicsPolicy"/> para nunca ligar duas coisas que
/// brigam. O estado mostrado é lido do driver a cada abertura do QS (não de memória).
/// As chamadas ao driver rodam fora da thread da interface.
/// </summary>
public partial class OverlayWindow
{
    private GraphicsState _gfx = new();
    private bool _amdAvailable;
    private bool _afmfAvailable;
    private bool _fsr4Available;
    private bool _gfxWired;
    private bool _gfxBusy;
    /// <summary>AFMF ligado no driver de verdade (pode estar ligado junto com o Lossless, vindo do Adrenalin).</summary>
    private bool _afmfReal;

    private void WireGraphics()
    {
        if (_gfxWired || NewQsPanel is null) return;
        _gfxWired = true;
        NewQsPanel.FrameGenRequested += (_, source) => _ = RequestFrameGenAsync(source);
        NewQsPanel.AmdFeatureRequested += (_, tag) => _ = RequestAmdFeatureAsync(tag);
        NewQsPanel.SmartFpsLimitChanged += (_, on) => _ = OnSmartFpsLimitChangedAsync(on);
    }

    /// <summary>Lê o estado real (driver AMD, Lossless, limite do TDP, configuração do jogo) e mostra no QS.</summary>
    /// <summary>Abertura do QS: só lê se nenhuma troca estiver em andamento.</summary>
    private Task RefreshGraphicsIfIdleAsync() => _gfxBusy ? Task.CompletedTask : RefreshGraphicsAsync();

    private async Task RefreshGraphicsAsync(string status = "", bool freshGameProbe = false)
    {
        WireGraphics();
        var gameDir = _viewModel.RunningGame?.ExecutablePath is { Length: > 0 } exe ? Path.GetDirectoryName(exe) : null;
        // Botão disponível = o driver suporta agora OU está ligado (para sempre dar para desligar).
        var supported = new Dictionary<AmdGraphics.Feature, bool>();
        var (available, afmf, antiLag, sharpen, rsr, chill, fsr4, gameFg) = await Task.Run(() =>
        {
            var ok = AmdGraphics.Available;
            if (ok)
                foreach (var f in new[] { AmdGraphics.Feature.FluidMotionFrames, AmdGraphics.Feature.AntiLag, AmdGraphics.Feature.Sharpening,
                                          AmdGraphics.Feature.SuperResolution, AmdGraphics.Feature.Chill, AmdGraphics.Feature.FsrUpgrade })
                    supported[f] = AmdGraphics.IsSupported(f) == true;
            bool? a = ok ? AmdGraphics.IsEnabled(AmdGraphics.Feature.FluidMotionFrames) : null;
            return (ok, a,
                ok ? AmdGraphics.IsEnabled(AmdGraphics.Feature.AntiLag) : null,
                ok ? AmdGraphics.IsEnabled(AmdGraphics.Feature.Sharpening) : null,
                ok ? AmdGraphics.IsEnabled(AmdGraphics.Feature.SuperResolution) : null,
                ok ? AmdGraphics.IsEnabled(AmdGraphics.Feature.Chill) : null,
                ok ? AmdGraphics.IsEnabled(AmdGraphics.Feature.FsrUpgrade) : null,
                InGameFrameGen.Probe(gameDir, GameSessionInfo.DetectedGamePid, freshGameProbe));   // 0.31: também a configuração da Unreal
        });

        bool limit;
        try { limit = FpsLimitStore.Shared.Effective(GameSessionInfo.RunningGameId) > 0; } catch { limit = false; }

        _amdAvailable = available;
        bool Usable(AmdGraphics.Feature f, bool? enabled) => enabled is not null && (enabled.Value || (supported.TryGetValue(f, out var sup) && sup));
        _afmfAvailable = Usable(AmdGraphics.Feature.FluidMotionFrames, afmf);
        _afmfReal = afmf == true;
        _fsr4Available = Usable(AmdGraphics.Feature.FsrUpgrade, fsr4);
        _gfx = new GraphicsState
        {
            FrameGen = _lsfgIsActive ? FrameGenSource.Lossless : afmf == true ? FrameGenSource.Amd : FrameGenSource.Off,
            AntiLag = antiLag == true,
            Sharpening = sharpen == true,
            Rsr = rsr == true,
            Fsr4 = fsr4 == true,
            Chill = chill == true,
            SmartFpsLimit = limit,
            GameFrameGen = gameFg,
        };
        PublishGraphicsSnapshot();

        FrameGenStatus.Source = _gfx.FrameGen;   // indicador "FG" do HUD

        if (status.Length == 0)
        {
            if (!available) status = $"Recursos AMD indisponíveis: {AmdGraphics.Status}.";
            else if (gameFg == true) status = "O jogo está com a geração de quadros dele ligada.";
            else if (_afmfReal && _lsfgIsActive) status = "AMD e Lossless estão ligados juntos: escolha um.";
        }
        NewQsPanel?.SetGraphics(_gfx, available, _afmfAvailable, status, _fsr4Available,
            Usable(AmdGraphics.Feature.AntiLag, antiLag), Usable(AmdGraphics.Feature.Sharpening, sharpen),
            Usable(AmdGraphics.Feature.SuperResolution, rsr), Usable(AmdGraphics.Feature.Chill, chill));
    }

    /// <summary>
    /// 0.31 (log de 13/12: "Dica aplicada … lossless" sem nada depois): em vez de ignorar o pedido
    /// calado quando outra mudança de gráficos está em andamento, espera ela terminar (até 5 s).
    /// </summary>
    private async Task<bool> WaitGraphicsIdleAsync(string what)
    {
        for (var i = 0; i < 25 && _gfxBusy; i++) await Task.Delay(200);
        if (!_gfxBusy) return true;
        DebugLog.Write($"[GRAFICOS] {what}: ignorado — outra mudança de gráficos ainda em andamento.");
        return false;
    }

    private async Task RequestFrameGenAsync(FrameGenSource source)
    {
        if (!await WaitGraphicsIdleAsync($"Geração de quadros → {source}")) return;
        _gfxBusy = true;
        try
        {
            await RefreshGraphicsAsync(freshGameProbe: true);   // decide sobre o estado real (relê o .ini do jogo agora)
            if (_gfx.FrameGen == source) { DebugLog.Write($"[GRAFICOS] Geração de quadros → {source}: já estava."); return; }
            var decision = GraphicsPolicy.Request(_gfx, GraphicsFeature.FrameGen, source != FrameGenSource.Off, source);
            var notes = new List<string>(decision.Notes);
            if (decision.Allowed) notes.AddRange(await ApplyGraphicsAsync(_gfx, decision.State));
            DebugLog.Write($"[GRAFICOS] Geração de quadros → {source}: {(decision.Allowed ? "ok" : "recusado")}{(notes.Count > 0 ? " · " + string.Join(" ", notes) : "")}");
            await RefreshGraphicsAsync(string.Join(" ", notes));
        }
        finally { _gfxBusy = false; }
    }

    private async Task RequestAmdFeatureAsync(string tag)
    {
        var feature = tag switch
        {
            "antilag" => GraphicsFeature.AntiLag,
            "sharpen" => GraphicsFeature.Sharpening,
            "rsr" => GraphicsFeature.Rsr,
            "fsr4" => GraphicsFeature.Fsr4,
            "chill" => GraphicsFeature.Chill,
            "up-off" => GraphicsFeature.Rsr,   // "Sem ampliação": desliga RSR e FSR 4.1
            "all-off" => GraphicsFeature.Rsr,  // 0.31: "Desligar tudo": geração de quadros e todos os recursos AMD
            _ => (GraphicsFeature?)null,
        };
        if (feature is null) return;
        if (!await WaitGraphicsIdleAsync($"Recurso AMD '{tag}'")) return;
        _gfxBusy = true;
        try
        {
            await RefreshGraphicsAsync();
            GraphicsPolicy.Decision decision;
            bool on;
            if (tag == "all-off")
            {
                on = false;
                decision = new GraphicsPolicy.Decision(true, _gfx with
                {
                    FrameGen = FrameGenSource.Off, AntiLag = false, Sharpening = false, Rsr = false, Fsr4 = false, Chill = false,
                }, Array.Empty<string>());
            }
            else if (tag == "up-off")
            {
                on = false;
                decision = new GraphicsPolicy.Decision(true, _gfx with { Rsr = false, Fsr4 = false }, Array.Empty<string>());
            }
            else
            {
                // Ampliação: tocar na já escolhida não desliga (para isso há "Sem ampliação").
                on = feature is GraphicsFeature.Rsr or GraphicsFeature.Fsr4 || !(feature switch
                {
                    GraphicsFeature.AntiLag => _gfx.AntiLag,
                    GraphicsFeature.Sharpening => _gfx.Sharpening,
                    _ => _gfx.Chill,
                });
                decision = GraphicsPolicy.Request(_gfx, feature.Value, on);
            }
            var notes = new List<string>(decision.Notes);
            if (decision.Allowed) notes.AddRange(await ApplyGraphicsAsync(_gfx, decision.State));
            DebugLog.Write($"[GRAFICOS] {feature} → {(on ? "ligar" : "desligar")}: {(decision.Allowed ? "ok" : "recusado")}{(notes.Count > 0 ? " · " + string.Join(" ", notes) : "")}");
            await RefreshGraphicsAsync(string.Join(" ", notes));
        }
        finally { _gfxBusy = false; }
    }

    /// <summary>O limite de FPS do TDP inteligente foi ligado no QS: um limitador só (desliga o Chill).</summary>
    private async Task OnSmartFpsLimitChangedAsync(bool on)
    {
        FpsCapService.Shared?.Poke();   // 0.30: aplica o limite novo já
        if (!on || _gfxBusy) return;
        _gfxBusy = true;
        try
        {
            await RefreshGraphicsAsync();
            if (!_gfx.Chill) return;
            var ok = await Task.Run(() => AmdGraphics.SetEnabled(AmdGraphics.Feature.Chill, false));
            await RefreshGraphicsAsync(ok ? "Radeon Chill desligado: um limitador de FPS só." : "Não consegui desligar o Radeon Chill.");
        }
        finally { _gfxBusy = false; }
    }

    /// <summary>Leva o driver/Lossless de <paramref name="from"/> para <paramref name="to"/>. Devolve avisos de falha.</summary>
    /// <summary>0.31: o diário anota os gráficos de cada partida (para a dica do jogo).</summary>
    private void PublishGraphicsSnapshot()
    {
        try
        {
            var (res, _) = ReadDisplay();
            GameSessionInfo.Graphics = new GameSessionInfo.GraphicsSnapshot(
                _gfx.FrameGen switch { FrameGenSource.Amd => "amd", FrameGenSource.Lossless => "lossless", _ => _gfx.GameFrameGen == true ? "game" : "off" },
                _gfx.Rsr, _gfx.Sharpening, res, DisplayIdentity.CurrentKey());
        }
        catch (Exception ex) { DebugLog.Swallowed(ex); }
    }

    private async Task<List<string>> ApplyGraphicsAsync(GraphicsState from, GraphicsState to)
    {
        var failures = new List<string>();

        // Desligar primeiro (nunca há dois ligados ao mesmo tempo, nem por um instante).
        if (from.FrameGen == FrameGenSource.Lossless && to.FrameGen != FrameGenSource.Lossless && _lsfgIsActive)
            await SetLosslessAsync(false, failures);
        // AFMF desliga sempre que não for a escolhida — também se veio ligado do Adrenalin junto com o Lossless.
        if (to.FrameGen != FrameGenSource.Amd && (from.FrameGen == FrameGenSource.Amd || _afmfReal))
            await SetAmdAsync(AmdGraphics.Feature.FluidMotionFrames, false, "AMD Fluid Motion Frames", failures);
        var frameGenOffFailed = failures.Count > 0;
        if (from.Rsr && !to.Rsr) await SetAmdAsync(AmdGraphics.Feature.SuperResolution, false, "Radeon Super Resolution", failures);
        if (from.Fsr4 && !to.Fsr4) await SetAmdAsync(AmdGraphics.Feature.FsrUpgrade, false, "FSR 4.1", failures);
        if (from.Sharpening && !to.Sharpening) await SetAmdAsync(AmdGraphics.Feature.Sharpening, false, "Nitidez", failures);
        if (from.Chill && !to.Chill) await SetAmdAsync(AmdGraphics.Feature.Chill, false, "Radeon Chill", failures);
        if (from.AntiLag && !to.AntiLag) await SetAmdAsync(AmdGraphics.Feature.AntiLag, false, "Anti-Lag", failures);
        if (from.SmartFpsLimit && !to.SmartFpsLimit) SetSmartFpsLimit(false);

        // Depois ligar.
        if (!from.AntiLag && to.AntiLag) await SetAmdAsync(AmdGraphics.Feature.AntiLag, true, "Anti-Lag", failures);
        if (!from.Chill && to.Chill) await SetAmdAsync(AmdGraphics.Feature.Chill, true, "Radeon Chill", failures);
        if (!from.Sharpening && to.Sharpening) await SetAmdAsync(AmdGraphics.Feature.Sharpening, true, "Nitidez", failures);
        if (!from.Rsr && to.Rsr) await SetAmdAsync(AmdGraphics.Feature.SuperResolution, true, "Radeon Super Resolution", failures);
        if (!from.Fsr4 && to.Fsr4) await SetAmdAsync(AmdGraphics.Feature.FsrUpgrade, true, "FSR 4.1", failures);
        // Nunca duas: se a outra geração de quadros não desligou, a nova não liga.
        if (frameGenOffFailed && to.FrameGen != FrameGenSource.Off && to.FrameGen != from.FrameGen)
            failures.Add($"{GraphicsPolicy.Name(to.FrameGen)} não ligada: a outra não desligou.");
        else
        {
            if (from.FrameGen != FrameGenSource.Amd && to.FrameGen == FrameGenSource.Amd)
                await SetAmdAsync(AmdGraphics.Feature.FluidMotionFrames, true, "AMD Fluid Motion Frames", failures);
            if (from.FrameGen != FrameGenSource.Lossless && to.FrameGen == FrameGenSource.Lossless && !_lsfgIsActive)
                await SetLosslessAsync(true, failures);
        }
        if (!from.SmartFpsLimit && to.SmartFpsLimit) SetSmartFpsLimit(true);
        return failures;
    }

    private static async Task SetAmdAsync(AmdGraphics.Feature feature, bool on, string name, List<string> failures)
    {
        if (!await Task.Run(() => AmdGraphics.SetEnabled(feature, on)))
            failures.Add($"Não consegui {(on ? "ligar" : "desligar")}: {name}.");
    }

    private async Task SetLosslessAsync(bool on, List<string> failures)
    {
        if (_lsfgIsActive == on) return;
        // Desligar com o Lossless já fechado: só corrige o estado (o atalho o ligaria de novo).
        if (!on && OperatingSystem.IsWindows() && !LosslessScalingService.IsLosslessRunning())
        {
            _lsfgIsActive = false;
            UpdateLsfgButtonState();
            return;
        }
        await OnLsfgToggleClickCore(this, new Avalonia.Interactivity.RoutedEventArgs());
        if (_lsfgIsActive != on) failures.Add($"Não consegui {(on ? "ligar" : "desligar")} o Lossless.");
    }

    /// <summary>0.30: o Chill pediu o lugar do limite de FPS: o limite (do jogo aberto, ou o padrão) fica livre.</summary>
    private void SetSmartFpsLimit(bool on)
    {
        if (on) return;   // ligar o limite é sempre pelo painel, com o valor escolhido
        try
        {
            var gameId = GameSessionInfo.RunningGameId;
            if (gameId is not null)
                FpsLimitStore.Shared.Set(gameId, _viewModel.RunningGame?.Title ?? "", 0);
            else
                FpsLimitStore.Shared.SetDefault(0);
            FpsCapService.Shared?.Poke();
            NewQsPanel?.RefreshSmartTdp();
        }
        catch (Exception ex) { DebugLog.Write($"[GRAFICOS] Não consegui tirar o limite de FPS: {ex.Message}"); }
    }

    // ----------------------------------------------------------------- receitas

    /// <summary>Valor da geração de quadros para a receita: "desligada" ou "amd" (Lossless não entra: precisa da janela do jogo).</summary>
    private string? ReadRecipeFrameGen()
    {
        if (_lsfgIsActive) return null;
        var afmf = AmdGraphics.Available ? AmdGraphics.IsEnabled(AmdGraphics.Feature.FluidMotionFrames) : null;
        return afmf is null ? null : afmf.Value ? "amd" : "desligada";
    }

    private bool WriteRecipeFrameGen(string value)
    {
        var on = string.Equals(value, "amd", StringComparison.OrdinalIgnoreCase);
        if (on)
        {
            var gameDir = _viewModel.RunningGame?.ExecutablePath is { Length: > 0 } exe ? Path.GetDirectoryName(exe) : null;
            if (InGameFrameGen.Probe(gameDir, GameSessionInfo.DetectedGamePid, fresh: true) == true)
            {
                DebugLog.Write("[RECEITA] Geração de quadros da AMD não ligada: o jogo está com a dele ligada.");
                return false;
            }
            if (_lsfgIsActive) return false;   // nunca duas
        }
        // Receita roda na thread da tela: não espera o Adrenalin abrir (ele já é garantido na abertura).
        return AmdGraphics.SetEnabled(AmdGraphics.Feature.FluidMotionFrames, on, allowLaunch: false);
    }

    private static string? ReadRecipeAmdFlag(AmdGraphics.Feature feature) =>
        AmdGraphics.Available && AmdGraphics.IsEnabled(feature) is { } on ? (on ? "on" : "off") : null;

    private static bool WriteRecipeAmdFlag(AmdGraphics.Feature feature, string value) =>
        AmdGraphics.SetEnabled(feature, string.Equals(value, "on", StringComparison.OrdinalIgnoreCase));
}
