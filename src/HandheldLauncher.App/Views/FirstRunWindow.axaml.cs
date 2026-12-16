using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using HandheldLauncher.App.Diagnostics;
using HandheldLauncher.App.Platform;
using HandheldLauncher.Core.Services;

namespace HandheldLauncher.App.Views;

/// <summary>
/// 0.31: assistente de primeira execução (controles, modo de uso, estilo do QS e alguns
/// ajustes). Devolve true por ShowDialog quando a pessoa pede para abrir as Configurações.
/// Qualquer saída (Começar, Pular, B) marca FirstRunDone — quem grava é a MainWindow.
/// </summary>
public partial class FirstRunWindow : Window
{
    private int _page;

    /// <summary>A pessoa fechou o assistente (concluído, pulado ou B/X) — não o encerramento do launcher.</summary>
    public bool UserClosed { get; private set; }
    private const int PageCount = 3;

    public FirstRunWindow()
    {
        InitializeComponent();
        try
        {
            var settings = AppSettingsStore.Load();
            ThemeManager.ApplyFont(this, settings.UiFont);
            RadioHandheld.IsChecked = settings.KioskMode;
            RadioDesktop.IsChecked = !settings.KioskMode;
            ComboQsStyle.SelectedIndex = Math.Clamp(settings.QsStyle, 0, 2);
            CheckSounds.IsChecked = settings.SoundEffects;
            CheckBatteryAnimations.IsChecked = settings.ReduceAnimationsOnBattery;
            CheckChargerAlert.IsChecked = settings.AlertChargerDuringGame;
        }
        catch (Exception ex) { DebugLog.Swallowed(ex); }
        Opened += (_, _) => Dispatcher.UIThread.Post(() => BtnNext.Focus(NavigationMethod.Directional));
        // 0.32 (15/12, instalação nova): o launcher se reabriu logo depois da 1ª abertura e o assistente,
        // fechado junto, foi dado como concluído. Só conta como visto se a PESSOA fechou (botões, B, X).
        Closing += (_, e) =>
        {
            if (e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OwnerWindowClosing)
                DebugLog.Write("[PRIMEIRA EXECUÇÃO] Assistente fechado junto com o launcher — aparece de novo na próxima abertura.");
            else
                UserClosed = true;
        };
        ShowPage(0);
    }

    private void ShowPage(int page)
    {
        _page = Math.Clamp(page, 0, PageCount - 1);
        PageWelcome.IsVisible = _page == 0;
        PagePrefs.IsVisible = _page == 1;
        PageDone.IsVisible = _page == 2;
        TxtStep.Text = $"{_page + 1} de {PageCount}";
        TxtTitle.Text = _page switch
        {
            0 => "Boas-vindas ao Handheld Launcher",
            1 => "Do seu jeito",
            _ => "Tudo pronto",
        };
        BtnBack.IsVisible = _page > 0;
        BtnSkip.IsVisible = _page < PageCount - 1;
        BtnSettings.IsVisible = _page == PageCount - 1;
        BtnNext.Content = _page == PageCount - 1 ? "Começar" : "Próximo";
        PageScroll.Offset = new Avalonia.Vector(0, 0);
    }

    private void OnNextClick(object? sender, RoutedEventArgs e)
    {
        if (_page == 1) SavePreferences();
        if (_page < PageCount - 1) { ShowPage(_page + 1); FocusNext(); return; }
        DebugLog.Write("[PRIMEIRA EXECUÇÃO] Assistente concluído.");
        Close(false);
    }

    private void OnBackClick(object? sender, RoutedEventArgs e)
    {
        ShowPage(_page - 1);
        FocusNext();
    }

    private void OnSkipClick(object? sender, RoutedEventArgs e)
    {
        DebugLog.Write($"[PRIMEIRA EXECUÇÃO] Assistente pulado na página {_page + 1}.");
        Close(false);
    }

    private void OnSettingsClick(object? sender, RoutedEventArgs e)
    {
        DebugLog.Write("[PRIMEIRA EXECUÇÃO] Assistente concluído — abrindo Configurações.");
        Close(true);
    }

    /// <summary>O cursor do controle fica no botão principal ao trocar de página.</summary>
    private void FocusNext() => Dispatcher.UIThread.Post(() => BtnNext.Focus(NavigationMethod.Directional));

    /// <summary>Grava as escolhas da página 2 (modo de uso só mexe na abertura automática se mudou).</summary>
    private void SavePreferences()
    {
        try
        {
            var settings = AppSettingsStore.Load();
            var handheld = RadioHandheld.IsChecked == true;
            // A abertura automática segue o AutoRestart (instalação nova: KioskMode=true, AutoRestart=false).
            var modeChanged = settings.AutoRestart != handheld || settings.KioskMode != handheld;
            settings.KioskMode = handheld;
            settings.AutoRestart = handheld;
            settings.ModeChosen = true;
            settings.QsStyle = Math.Clamp(ComboQsStyle.SelectedIndex, 0, 2);
            settings.SoundEffects = CheckSounds.IsChecked == true;
            settings.ReduceAnimationsOnBattery = CheckBatteryAnimations.IsChecked == true;
            settings.AlertChargerDuringGame = CheckChargerAlert.IsChecked == true;
            AppSettingsStore.Save(settings);
            DebugLog.Write($"[PRIMEIRA EXECUÇÃO] Escolhas: modo={(handheld ? "portátil" : "PC")}, QS={settings.QsStyle}, sons={settings.SoundEffects}, animações na bateria={(settings.ReduceAnimationsOnBattery ? "reduzidas" : "normais")}, aviso do carregador={settings.AlertChargerDuringGame}.");
            if (modeChanged && OperatingSystem.IsWindows())
                DebugLog.Write($"[PRIMEIRA EXECUÇÃO] Abertura automática ajustada: {(WatchdogTask.Apply(handheld) ? "ok" : "falhou")}.");
        }
        catch (Exception ex) { DebugLog.Write($"[PRIMEIRA EXECUÇÃO] Não consegui gravar as escolhas: {ex.Message}"); }
    }
}
