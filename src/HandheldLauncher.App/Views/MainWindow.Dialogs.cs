using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using HandheldLauncher.App.Diagnostics;
using HandheldLauncher.App.Input;
using HandheldLauncher.App.Platform;
using HandheldLauncher.App.ViewModels;
using HandheldLauncher.App.Views.Layouts;
using HandheldLauncher.Core.Models;
using HandheldLauncher.Core.Services;

namespace HandheldLauncher.App.Views;

// Parte da MainWindow: abertura dos diálogos modais (Configurações, Adicionar
// Jogo, Editar Jogo, Detalhes, Atualização, Driver, Conectividade, etc.).
// Extraído de MainWindow.axaml.cs (v0.16) — nenhuma mudança de comportamento.
public partial class MainWindow : Window
{
    private void OnUpdateBadgeClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        // 0.29: depois de um download que falhou, "toque pra tentar de novo" procura outra vez.
        if (vm.IsUpdateAvailable) _ = OpenUpdateDialogAsync(vm);
        else _ = vm.CheckForUpdatesAsync(userInitiated: true);
    }

    private bool _updatePromptPending;
    private bool _updateRunning;

    /// <summary>
    /// 0.29: janela "Nova versão disponível" (Atualizar agora / Mais tarde). Abre sozinha na
    /// abertura do launcher quando há versão nova; com outro diálogo aberto, espera ele fechar.
    /// </summary>
    private async Task OpenUpdateDialogAsync(MainViewModel vm)
    {
        if (!vm.IsUpdateAvailable || _updateRunning) return;
        if (_activeDialog is not null || !IsVisible || WindowState == WindowState.Minimized) { _updatePromptPending = true; return; }
        _updatePromptPending = false;
        var dialog = new UpdateWindow(vm);
        _activeDialog = dialog;
        bool update;
        try { update = await dialog.ShowDialog<bool>(this); } finally { _activeDialog = null; }
        if (update) await RunUpdateWithProgressAsync(vm);
        else DebugLog.Write($"[UPDATE] v{vm.PendingUpdateVersion}: pessoa escolheu 'Mais tarde'.");
    }

    /// <summary>Se a janela de atualização ficou esperando outro diálogo fechar, abre agora.</summary>
    private void ShowPendingUpdatePrompt(MainViewModel vm)
    {
        if (_updatePromptPending) Dispatcher.UIThread.Post(() => _ = OpenUpdateDialogAsync(vm), DispatcherPriority.Background);
    }

    /// <summary>0.29: baixa com o anel de progresso na tela e instala (o launcher reabre sozinho).</summary>
    private async Task RunUpdateWithProgressAsync(MainViewModel vm)
    {
        if (_updateRunning) return;
        _updateRunning = true;
        var popup = new UpdateProgressWindow(vm.PendingUpdateVersion);
        using var cancel = new CancellationTokenSource();
        popup.CancelRequested += (_, _) =>
        {
            DebugLog.Write("[UPDATE] Download cancelado pela pessoa (janela de progresso fechada).");
            try { cancel.Cancel(); } catch (ObjectDisposedException) { }
        };
        try
        {
            popup.Show(this);
            DebugLog.Write($"[UPDATE] Baixando v{vm.PendingUpdateVersion} (pedido na janela de atualização).");
            var lastLogged = -1;
            var ok = await vm.DownloadAndApplyUpdateAsync(p => Dispatcher.UIThread.Post(() =>
            {
                popup.SetProgress(p);
                if (p / 25 != lastLogged / 25) { lastLogged = p; DebugLog.Write($"[UPDATE] Download {p}%"); }
            }), cancel.Token);
            if (ok) return;   // o processo sai em seguida (o anel já mostra "Instalando…")
            popup.ShowFailed("Não deu para atualizar agora");
            await Task.Delay(TimeSpan.FromSeconds(3));
            popup.CloseForReal();
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[UPDATE] Erro na atualização com progresso: {ex.Message}");
            popup.CloseForReal();
        }
        finally { _updateRunning = false; }
    }

    private void OnInstallOwnedGameClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Button { DataContext: OwnedSteamGame game } && DataContext is MainViewModel vm) vm.InstallOwnedGame(game);
    }

    public void HandleAddProgramClick() { if (DataContext is MainViewModel vm) _ = OpenAddProgramDialogAsync(vm); }

    private async Task OpenAddProgramDialogAsync(MainViewModel vm)
    {
        var dialog = new AddGameWindow(isApplication: true); _activeDialog = dialog; dialog.Topmost = true;
        GameEntry? result; try { result = await dialog.ShowDialog<GameEntry?>(this); } finally { _activeDialog = null; }
        if (result is null) return; vm.AddManualGame(result); vm.SetFilterApplicationsCommand.Execute(null);
    }

    private async Task OpenAddGameDialogAsync(MainViewModel vm)
    {
        var dialog = new AddGameWindow(); _activeDialog = dialog; dialog.Topmost = true;
        GameEntry? result; try { result = await dialog.ShowDialog<GameEntry?>(this); } finally { _activeDialog = null; }
        if (result is null) return; vm.AddManualGame(result);
    }

    private async Task OpenLayoutPickerAsync()
    {
        AppSettings settings;
        try { settings = AppSettingsStore.Load(); } catch (Exception ex) { DebugLog.Write($"OpenLayoutPicker: falhou ao ler settings: {ex.Message}"); return; }
        var dialog = new LayoutPickerWindow(settings.LayoutTheme); _activeDialog = dialog; dialog.Topmost = true;
        bool apply; try { apply = await dialog.ShowDialog<bool>(this); } finally { _activeDialog = null; }
        if (!apply || dialog.SelectedLayout == settings.LayoutTheme) return;
        settings.LayoutTheme = dialog.SelectedLayout;
        // v0.25.2: o Cartoon vive com a paleta Cartoon (índice 16). Ao sair dele,
        // se a paleta tinha sido forçada pelo layout, volta para o Escuro — a
        // escolha antiga do usuário não fica perdida dentro do tema fechado.
        if (settings.LayoutTheme == 3)
            settings.Theme = settings.CartoonLightMode ? ThemeManager.ThemeCartoonLight : ThemeManager.ThemeCartoon;
        else if (settings.Theme is ThemeManager.ThemeCartoon or ThemeManager.ThemeCartoonLight)
            settings.Theme = 0;
        // v0.16.4: o layout novo traz o som e a fonte que combinam com ele.
        var (font, sound) = ThemeManager.LayoutDefaults(settings.LayoutTheme);
        settings.UiFont = font;
        settings.SoundTheme = sound;
        DebugLog.Write($"OpenLayoutPicker: layout {settings.LayoutTheme} → fonte '{ThemeManager.Fonts[font].Name}', som '{UiSounds.PackNames[sound]}'.");
        try { AppSettingsStore.Save(settings); } catch (Exception ex) { DebugLog.Write($"OpenLayoutPicker: falhou ao salvar: {ex.Message}"); return; }
        if (LauncherRestart.TryStartReplacement()) (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
        else DebugLog.Write("OpenLayoutPicker: layout salvo, mas não deu pra reiniciar — vale na próxima abertura.");
    }

    private async Task OpenEditGameDialogAsync(MainViewModel vm, GameEntry game)
    {
        var dialog = new EditGameWindow(game.TitleOverride ?? game.Title, game.IsApplication); _activeDialog = dialog; dialog.Topmost = true;
        bool saved; try { saved = await dialog.ShowDialog<bool>(this); } finally { _activeDialog = null; }
        if (!saved) return; vm.ApplyEntryEdits(game, dialog.EditedTitle, dialog.IsApplication);
    }

    /// <summary>0.29: ☰ → 📋 Receita → 📝 Notas.</summary>
    private async Task OpenRecipeNotesDialogAsync(MainViewModel vm, GameEntry game)
    {
        var store = HandheldLauncher.Core.Services.Recipes.GameRecipeStore.Shared;
        var recipe = store.Get(game.Id);
        if (recipe is null) return;
        var dialog = new RecipeNotesWindow(game.TitleOverride ?? game.Title, recipe.Notes); _activeDialog = dialog; dialog.Topmost = true;
        bool saved; try { saved = await dialog.ShowDialog<bool>(this); } finally { _activeDialog = null; }
        if (!saved) return;
        recipe = store.Get(game.Id) ?? recipe;   // relê: pode ter mudado com o diálogo aberto
        recipe.Notes = dialog.Notes;
        if (store.Save(recipe)) DebugLog.Write($"[RECEITA] Notas de '{game.Title}' salvas ({recipe.Notes.Length} caracteres).");
        else DebugLog.Write($"[RECEITA] Não consegui gravar as notas de '{game.Title}'.");
    }

    /// <summary>0.31: assistente de primeira execução (só numa instalação nova ou a pedido nas Configurações).</summary>
    private async Task OpenFirstRunDialogAsync(MainViewModel vm)
    {
        if (_activeDialog is not null) return;
        var dialog = new FirstRunWindow(); _activeDialog = dialog;
        bool openSettings;
        try { openSettings = await dialog.ShowDialog<bool>(this); }
        finally { _activeDialog = null; }
        if (!dialog.UserClosed) return;   // fechado pelo encerramento do launcher: mostra de novo na próxima
        try
        {
            var settings = AppSettingsStore.Load();
            settings.FirstRunDone = true;
            AppSettingsStore.Save(settings);
            ApplyAppearance(vm, settings);   // sons/animações escolhidos já valem
        }
        catch (Exception ex) { DebugLog.Write($"[PRIMEIRA EXECUÇÃO] Não consegui marcar como concluído: {ex.Message}"); }
        if (openSettings) await OpenSettingsDialogAsync(vm);
        else ShowPendingUpdatePrompt(vm);
    }

    private async Task OpenSettingsDialogAsync(MainViewModel vm)
    {
        var settingsVm = new SettingsViewModel(_syncthingService);
         var dialog = new SettingsWindow(settingsVm); 
        dialog.ViewModel.VersionText = vm.AppVersionText;
        dialog.ViewModel.UpdatesAvailable = vm.UpdatesInstalled;
        dialog.CheckForUpdates = vm.CheckForUpdatesWithResultAsync;
        dialog.Topmost = true;
        _activeDialog = dialog;
        try { await dialog.ShowDialog(this); }
        finally
        {
            _activeDialog = null;
            // A janela principal volta a ficar Topmost somente depois que o modal fecha.
            if (IsVisible && WindowState != WindowState.Minimized)
            {
                Topmost = true;
                _topmostEnforcerTimer?.Start();
            }
        }
        ApplyAppearance(vm, AppSettingsStore.Load());
        vm.RefreshArtworkState();
        ShowPendingUpdatePrompt(vm);   // 0.29: "Procurar atualizações" achou versão nova
    }

    private async Task OpenGameDetailsDialogAsync(MainViewModel vm, GameEntry game)
    {
        var detailsVm = vm.CreateGameDetailsViewModel(game);
        var dialog = new GameDetailsWindow { DataContext = detailsVm };
        var settings = AppSettingsStore.Load();
        ThemeManager.ApplyFont(dialog, settings.UiFont); dialog.Topmost = true;
        // v0.18 Detalhes 2.0: página em tela cheia + ações. Favoritar acontece
        // com a página aberta; Jogar/Mais opções rodam DEPOIS que ela fecha
        // (o jogo/menu não pode abrir por baixo de uma janela Topmost).
        dialog.FitToOwner(this);
        dialog.FavoriteToggleRequested += () => detailsVm.IsFavorite = vm.ToggleFavoriteFromDetails(game);
        var wasTopmost = Topmost;
        dialog.ExternalAppOpening += () => { _topmostEnforcerTimer?.Stop(); Topmost = false; };
        _activeDialog = dialog;
        try { await dialog.ShowDialog(this); }
        finally
        {
            _activeDialog = null;
            if (dialog.OpenedExternalApp && IsVisible) Topmost = wasTopmost;
        }
        vm.RefreshRecipeBadges();   // 0.29: a aba Receita pode ter ligado/desligado/apagado

        switch (dialog.Result)
        {
            case GameDetailsWindow.DetailsResult.Play: vm.PlayGameFromDetails(game); break;
            case GameDetailsWindow.DetailsResult.Options: vm.OpenGameMenuFromDetails(game); break;
        }
    }

    private async Task OpenSystemUpdateDialogAsync()
    {
        var dialog = new SystemUpdateWindow(); _activeDialog = dialog; dialog.Topmost = true;
        try { await dialog.ShowDialog(this); } finally { _activeDialog = null; }
    }

    private async Task OpenDriverUpdateDialogAsync()
    {
        var dialog = new DriverUpdateWindow(); _activeDialog = dialog; dialog.Topmost = true;
        try { await dialog.ShowDialog(this); } finally { _activeDialog = null; }
    }

    // v0.16.2: Central de Ajuda (verificações de saúde). Mesmo padrão dos
    // outros diálogos: _activeDialog faz o OnGamepadTick mandar o controle
    // pro DialogGamepadNavigator enquanto ela está aberta.
    private async Task OpenHelpCenterDialogAsync()
    {
        var dialog = new HelpCenterWindow(); _activeDialog = dialog; dialog.Topmost = true;
        var wasTopmost = Topmost;
        // Explorer/navegador abertos pela Central não podem ficar escondidos
        // atrás do launcher "sempre por cima" (modo Handheld).
        dialog.ExternalAppOpening += () => { _topmostEnforcerTimer?.Stop(); Topmost = false; };
        try { await dialog.ShowDialog(this); }
        finally
        {
            _activeDialog = null;
            if (dialog.OpenedExternalApp && IsVisible) Topmost = wasTopmost;
        }

        // 18/11: "🧩 Componentes" fecha a Central e abre aqui (ver HelpCenterWindow).
        if (dialog.ComponentsRequested) await OpenComponentsDialogAsync();
        else if (dialog.BatteryRequested) await OpenBatteryDiagnosticsDialogAsync();
    }

    // v0.18 "Saúde do aparelho" / "Gerenciador de armazenamento": mesmo
    // padrão dos outros diálogos simples (_activeDialog + Topmost) — nenhum
    // dos dois tem navegação própria de controle, então o
    // DialogGamepadNavigator genérico (B fecha, A clica, setas movem foco)
    // já basta.
    private async Task OpenDeviceHealthDialogAsync(MainViewModel vm)
    {
        vm.HealthAlerts.MarkAllSeen();
        var dialog = new DeviceHealthWindow(vm) { Topmost = true };
        _activeDialog = dialog;
        try { await dialog.ShowDialog(this); } finally { _activeDialog = null; }
        if (dialog.BatteryRequested) await OpenBatteryDiagnosticsDialogAsync();
    }

    /// <summary>v0.28: diagnóstico de bateria (Central de Ajuda e Saúde do aparelho).</summary>
    public async Task OpenBatteryDiagnosticsDialogAsync()
    {
        var dialog = new BatteryDiagnosticsWindow { Topmost = true };
        _activeDialog = dialog;
        try
        {
            ThemeManager.ApplyFont(dialog, AppSettingsStore.Load().UiFont);
            await dialog.ShowDialog(this);
        }
        catch (Exception ex) { DebugLog.Write($"[BATERIA] Falha ao abrir a tela: {ex.Message}"); }
        finally { _activeDialog = null; }
    }

    private async Task OpenStorageManagerDialogAsync(MainViewModel vm)
    {
        var dialog = new StorageManagerWindow(vm) { Topmost = true };
        // v0.18 (mover jogo): Steam/Configurações do Windows abertas daqui não
        // podem ficar escondidas atrás do launcher — mesmo padrão da Central de Ajuda.
        var wasTopmost = Topmost;
        dialog.ExternalAppOpening += () => { _topmostEnforcerTimer?.Stop(); Topmost = false; };
        _activeDialog = dialog;
        try { await dialog.ShowDialog(this); }
        finally
        {
            _activeDialog = null;
            if (dialog.OpenedExternalApp && IsVisible) Topmost = wasTopmost;
        }
    }

    public void OpenWindowsSettings(string uri)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            // O launcher é normalmente Topmost. Rebaixa-o antes de abrir
            // as Configurações do Windows para não cobrir a janela externa.
            _externalSettingsOpen = true;
            Topmost = false;
            var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle != IntPtr.Zero)
                SetWindowPos(handle, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true });
            DebugLog.Write($"[CONNECTIVITY] Configurações externas solicitadas: {uri}");
        }
        catch (Exception ex)
        {
            _externalSettingsOpen = false;
            DebugLog.Write($"[CONNECTIVITY] Não foi possível abrir {uri}: {ex.Message}");
            Topmost = true;
        }
    }

    // v0.18 "Modo xCloud" (Fase 1): abre o Xbox Cloud Gaming no navegador
    // padrão. Mesma lógica de OpenWindowsSettings acima (copiada, não
    // reaproveitada, pra não mexer no comportamento das Configurações do
    // Windows): rebaixa o Topmost e só devolve quando o launcher RECEBE O
    // FOCO de volta (handler Activated + _externalSettingsOpen). NÃO usa
    // OpenExternalUrl: aquele reafirma o Topmost depois de 3s quando não há
    // diálogo aberto — aqui isso cobriria o navegador no meio do jogo.
    // Enquanto o navegador está na frente, OnGamepadTick já ignora os botões
    // (exceto L3+R3 do Quick Settings), então o A/B do jogo em nuvem não
    // mexe na biblioteca por trás.
    // v0.18 (ajuste pós-beta.24): agora abre pela aba "Nuvem" — a URL é a página
    // do jogo escolhido (ou o início do xCloud) — no Edge em modo app e tela
    // cheia (ver Platform/XCloudLauncher), em vez do navegador padrão em janela.
    public void OpenXCloud(string url)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            _externalSettingsOpen = true;
            Topmost = false;
            var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle != IntPtr.Zero)
                SetWindowPos(handle, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);

            XCloudLauncher.Open(url);
        }
        catch (Exception ex)
        {
            _externalSettingsOpen = false;
            DebugLog.Write($"[XCLOUD] Não foi possível abrir o navegador: {ex.Message}");
            Topmost = true;
        }
    }

    // v0.18 — aviso da Saúde do aparelho. Só aparece com o launcher NA FRENTE,
    // sem jogo aberto e sem diálogo aberto: um aviso por cima de jogo poderia
    // tirar o foco dele (ou derrubar tela cheia exclusiva). Quando não dá pra
    // mostrar, o alerta continua registrado na tela de Saúde e no contador do
    // menu — só o aviso flutuante é que não aparece.
    private HealthAlertPopupWindow? _healthPopup;

    private void ShowHealthAlertPopup(MainViewModel vm, HealthAlertItem alert)
    {
        try
        {
            if (vm.RunningGame is not null || _activeDialog is not null || !IsVisible
                || WindowState == WindowState.Minimized || !IsOurWindowInForeground())
            {
                DebugLog.Write($"[SAUDE] Aviso '{alert.Title}' só registrado (jogo/diálogo aberto ou launcher fora da frente).");
                return;
            }

            try { _healthPopup?.Close(); } catch (Exception swallowedEx) { DebugLog.Swallowed(swallowedEx); }
            var popup = new HealthAlertPopupWindow(alert.Title, alert.Message) { WindowStartupLocation = WindowStartupLocation.Manual };
            ThemeManager.ApplyFont(popup, AppSettingsStore.Load().UiFont);
            var screen = Screens.ScreenFromPoint(Position) ?? Screens.Primary;
            if (screen is not null)
            {
                var scale = screen.Scaling > 0 ? screen.Scaling : 1.0;
                var area = screen.WorkingArea;
                popup.Position = new PixelPoint(area.Right - (int)((420 + 24) * scale), area.Y + (int)(24 * scale));
            }
            _healthPopup = popup;
            popup.Closed += (_, _) => { if (ReferenceEquals(_healthPopup, popup)) _healthPopup = null; };
            popup.Show(this);
        }
        catch (Exception ex) { DebugLog.Swallowed(ex); }
    }

    /// <summary>
    /// 18/11: tela dos componentes de fora (PawnIO, HidHide, RTSS). Chamada pela Central de Ajuda
    /// e, uma vez por versão, quando algo está faltando (ver Platform/StartupComponents).
    /// </summary>
    public async Task OpenComponentsDialogAsync()
    {
        var dialog = new ComponentsWindow { Topmost = true };
        _activeDialog = dialog;
        try
        {
            ThemeManager.ApplyFont(dialog, AppSettingsStore.Load().UiFont);
            await dialog.ShowDialog(this);
        }
        catch (Exception ex) { DebugLog.Write($"[COMPONENTES] Falha ao abrir a tela: {ex.Message}"); }
        finally { _activeDialog = null; }
    }

    /// <summary>
    /// Aviso automático de componente em falta: nunca por cima de jogo, de outro diálogo, nem com
    /// o launcher fora da frente — a mesma regra dos avisos de saúde.
    /// </summary>
    public void ShowComponentsNotice()
    {
        try
        {
            if (DataContext is MainViewModel { RunningGame: not null } or MainViewModel { IsLaunching: true }
                || _activeDialog is not null
                || !IsVisible || WindowState == WindowState.Minimized || !IsOurWindowInForeground())
            {
                DebugLog.Write("[COMPONENTES] Aviso não mostrado agora (jogo/diálogo aberto ou launcher fora da frente) — fica na Central de Ajuda.");
                return;
            }
            // Só marca como "já avisado" quando o aviso realmente aparece, senão a versão passava
            // sem nunca mostrar nada (jogo aberto na hora da verificação, por exemplo).
            HandheldLauncher.App.Platform.StartupComponents.MarkNoticeShown();
            _ = OpenComponentsDialogAsync();
        }
        catch (Exception ex) { DebugLog.Swallowed(ex); }
    }

    public async Task OpenConnectivityPopup()
    {
        var dialog = new ConnectivityPopupWindow { Topmost = true };
        _activeDialog = dialog;
        try { await dialog.ShowDialog(this); }
        finally { _activeDialog = null; }
    }

    private void OnOpenWifiSettingsClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => ToggleControlCenter();

    private void OnOpenBluetoothSettingsClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => ToggleControlCenter();

}
