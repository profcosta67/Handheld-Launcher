using Avalonia.Controls;

namespace HandheldLauncher.App.Views;

/// <summary>0.29: janelinha com o anel de progresso enquanto a atualização baixa e instala.</summary>
public partial class UpdateProgressWindow : Window
{
    private bool _allowClose;
    private bool _installing;

    /// <summary>A pessoa fechou a janela durante o download.</summary>
    public event EventHandler? CancelRequested;

    public UpdateProgressWindow() : this(null) { }

    public UpdateProgressWindow(string? version)
    {
        InitializeComponent();
        VersionText.Text = string.IsNullOrEmpty(version) ? "" : $"v{version}";
        // Fecha com B / Alt+F4 durante o download (cancela); na instalação, não.
        Closing += (_, e) =>
        {
            if (_allowClose) return;
            if (_installing) { e.Cancel = true; return; }
            CancelRequested?.Invoke(this, EventArgs.Empty);
        };
        KeyDown += (_, e) => { if (e.Key is Avalonia.Input.Key.Escape && !_installing) Close(); };
    }

    public void SetProgress(int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        Ring.Value = percent;
        PercentText.Text = $"{percent}%";
        if (percent >= 100) { _installing = true; CaptionText.Text = "Instalando… o launcher vai reabrir sozinho"; }
    }

    public void ShowInstalling()
    {
        SetProgress(100);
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
