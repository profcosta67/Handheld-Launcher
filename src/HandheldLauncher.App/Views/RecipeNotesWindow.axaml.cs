using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using HandheldLauncher.App.Platform;

namespace HandheldLauncher.App.Views;

/// <summary>0.29: editar as notas da receita do jogo. Devolve true por ShowDialog quando salvou.</summary>
public partial class RecipeNotesWindow : Window, IGamepadKeyboardHost
{
    public RecipeNotesWindow(string gameTitle, string notes)
    {
        InitializeComponent();
        ThemeManager.ApplyFont(this, HandheldLauncher.Core.Services.AppSettingsStore.Load().UiFont);
        GameTitleText.Text = gameTitle;
        NotesBox.Text = notes;

        AddHandler(GotFocusEvent, (_, e) =>
        {
            if (e.Source is TextBox box && !ReferenceEquals(Keyboard.Target, box))
                Keyboard.Show(box);
        }, RoutingStrategies.Bubble);

        Keyboard.SubmitRequested += (_, _) => Keyboard.Hide();
    }

    public RecipeNotesWindow() : this(string.Empty, string.Empty)
    {
    }

    public string Notes => (NotesBox.Text ?? "").Trim();

    public bool HandleKeyboardGamepadAction(HandheldLauncher.App.Input.GamepadAction action)
        => Keyboard.IsOpen && Keyboard.HandleGamepadAction(action);

    public bool ShowKeyboardFor(TextBox target)
    {
        Keyboard.Show(target);
        target.Focus();
        return true;
    }

    private void OnKeyboardClick(object? sender, RoutedEventArgs e)
    {
        if (Keyboard.IsOpen) Keyboard.Hide();
        else Keyboard.Show(NotesBox);
    }

    private void OnSaveClick(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}
