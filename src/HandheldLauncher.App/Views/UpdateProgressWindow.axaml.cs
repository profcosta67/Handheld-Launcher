using Avalonia.Controls;

namespace HandheldLauncher.App.Views;

/// <summary>0.29: janelinha com o anel de progresso enquanto a atualização baixa e instala.</summary>
public partial class UpdateProgressWindow : Window
{
    private bool _allowClose;

    public UpdateProgressWindow() : this(null) { }

    public UpdateProgressWindow(string? version)
    {
        InitializeComponent();
        VersionText.Text = string.IsNullOrEmpty(version) ? "" : $"v{version}";
        // Não fecha por Alt+F4 / botão B no meio da troca de arquivos.
        Closing += (_, e) => { if (!_allowClose) e.Cancel = true; };
    }

    public void SetProgress(int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        Ring.Value = percent;
        PercentText.Text = $"{percent}%";
        if (percent >= 100) CaptionText.Text = "Instalando… o launcher vai reabrir sozinho";
    }

    public void ShowInstalling()
    {
        SetProgress(100);
        CaptionText.Text = "Instalando… o launcher vai reabrir sozinho";
    }

    public void ShowFailed(string message)
    {
        CaptionText.Text = message;
    }

    public void CloseForReal()
    {
        _allowClose = true;
        Close();
    }
}
