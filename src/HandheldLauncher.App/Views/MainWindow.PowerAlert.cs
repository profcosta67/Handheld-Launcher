using Avalonia.Threading;
using HandheldLauncher.App.Diagnostics;
using HandheldLauncher.App.ViewModels;

namespace HandheldLauncher.App.Views;

/// <summary>
/// v0.28: aviso na tela quando o carregador desconecta (ou volta) com um jogo aberto.
/// Caso real (05/12): o cabo soltou às 20:41 no meio do FC 27 a 35 W; a bateria foi de 67% a
/// 33% em 23 minutos e o usuário só percebeu quando já estava baixa.
///
/// <para>Usa a mesma janela transparente do HUD (não pega foco nem clique), um pouco abaixo dele,
/// por alguns segundos. Em jogo de tela cheia exclusiva não aparece por cima — o registro fica no
/// log como [ENERGIA].</para>
/// </summary>
public partial class MainWindow
{
    private bool _alertChargerDuringGame = true;
    private bool? _lastOnAcForAlert;
    private NativeHudWindow? _powerToast;
    private DispatcherTimer? _powerToastTimer;

    /// <summary>Chamado pelo relógio da bateria (15 s): só reage quando muda tomada/bateria.</summary>
    private void NotePowerSourceDuringGame(MainViewModel vm, (int Percent, bool OnAc)? power)
    {
        if (power is not { } p) return;
        var previous = _lastOnAcForAlert;
        _lastOnAcForAlert = p.OnAc;
        if (previous is not { } was || was == p.OnAc) return;

        var game = vm.RunningGame?.Title;
        DebugLog.Write(p.OnAc
            ? $"[ENERGIA] Carregador conectado ({p.Percent}%){(game is null ? "" : $" durante '{game}'")}."
            : $"[ENERGIA] Carregador desconectado — na bateria ({p.Percent}%){(game is null ? "" : $" durante '{game}'")}.");

        if (game is null || !_alertChargerDuringGame || !OperatingSystem.IsWindows()) return;
        ShowPowerToast(p.OnAc
            ? $"<C=66BB6A>Carregador conectado<C> · bateria {p.Percent}%"
            : $"<C=FFB300>Carregador desconectado<C> · jogando na bateria ({p.Percent}%)",
            p.OnAc ? 5 : 10);
    }

    private void ShowPowerToast(string markup, int seconds)
    {
        try
        {
            _powerToastTimer?.Stop();
            _powerToast ??= new NativeHudWindow(topOffset: 64);
            _powerToast.SetText(markup);
            if (!_powerToast.IsVisible) _powerToast.Show();

            _powerToastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
            _powerToastTimer.Tick += (_, _) =>
            {
                _powerToastTimer?.Stop();
                try { _powerToast?.Close(); } catch (Exception ex) { DebugLog.Swallowed(ex); }
                _powerToast = null;
            };
            _powerToastTimer.Start();
        }
        catch (Exception ex) { DebugLog.Swallowed(ex); }
    }
}

public partial class MainWindow
{
    /// <summary>0.29: jogo abrindo com receita — aplica e avisa na tela o que mudou (ou falhou).</summary>
    private void ApplyRecipeForRunningGame(MainViewModel vm)
    {
        if (vm.RunningGame is not { } game || _overlayWindow is null) return;
        if (HandheldLauncher.Core.Services.Recipes.RecipeSkipOnce.Shared.Consume(game.Id, DateTime.UtcNow))
        {
            DebugLog.Write($"[RECEITA] '{game.Title}' aberto sem a receita (pedido no menu, só desta vez).");
            if (OperatingSystem.IsWindows()) ShowPowerToast("<C=FFB300>Receita ignorada desta vez<C>", 5);
            return;
        }
        // 0.30: jogo adotado com a receita dele ainda aplicada (o launcher reiniciou no meio do jogo):
        // não desfaz e refaz com o jogo rodando — fica como está e é desfeita quando o jogo fechar.
        if (vm.AdoptedProcessId != 0 && _overlayWindow.PendingRecipeGameId() == game.Id)
        {
            DebugLog.Write($"[RECEITA] '{game.Title}': receita já aplicada desde antes do reinício — mantida.");
            return;
        }
        var report = _overlayWindow.ApplyRecipeFor(game.Id, game.Title, game.IsApplication);
        if (report is null || report.Steps.Count == 0) return;
        var which = _overlayWindow.LastRecipeKind switch
        {
            HandheldLauncher.Core.Services.Recipes.RecipeResolver.Kind.Default => "Receita padrão",
            HandheldLauncher.Core.Services.Recipes.RecipeResolver.Kind.Screen => "Receita desta tela",
            _ => "Receita",
        };
        var head = report.AllOk ? $"<C=66BB6A>{which} aplicada<C>" : $"<C=FFB300>{which} aplicada com falhas<C>";
        var screenNote = _overlayWindow.LastRecipeSkippedDisplay ? " · outra tela: resolução e Hz mantidos" : "";
        if (OperatingSystem.IsWindows()) ShowPowerToast($"{head} · {report.Summary()}{screenNote}", report.AllOk ? 6 : 10);
    }
}
