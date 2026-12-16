using System.Diagnostics;
using System.Text;
using HandheldLauncher.App.Diagnostics;

namespace HandheldLauncher.App.Platform;

/// <summary>
/// 0.32 (pedido de 15/12): entre o launcher fechar para instalar a atualização e a versão nova abrir
/// não ficava nada na tela. A pasta do launcher é trocada inteira nesse meio tempo, então a janela
/// de espera não pode ser do próprio launcher: é um script PowerShell pequeno gravado na pasta
/// temporária, com uma janela "Atualizando…" sempre por cima. Ela some quando a versão nova termina
/// de abrir (apaga o arquivo-sinal) ou depois de 2 minutos, o que vier primeiro.
/// </summary>
internal static class UpdateSplash
{
    private static string FlagPath => Path.Combine(Path.GetTempPath(), "HandheldLauncher-atualizando.flag");
    private static string ScriptPath => Path.Combine(Path.GetTempPath(), "HandheldLauncher-atualizando.ps1");

    private const string Script = """
param([string]$flag)
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
[System.Windows.Forms.Application]::EnableVisualStyles()
$f = New-Object System.Windows.Forms.Form
$f.FormBorderStyle = 'None'
$f.StartPosition = 'CenterScreen'
$f.Size = New-Object System.Drawing.Size(560, 190)
$f.TopMost = $true
$f.ShowInTaskbar = $false
$f.BackColor = [System.Drawing.Color]::FromArgb(28, 26, 42)
$title = New-Object System.Windows.Forms.Label
$title.Text = 'Atualizando o Handheld Launcher'
$title.ForeColor = [System.Drawing.Color]::White
$title.Font = New-Object System.Drawing.Font('Segoe UI', 17, [System.Drawing.FontStyle]::Bold)
$title.TextAlign = 'MiddleCenter'
$title.SetBounds(0, 34, 560, 44)
$sub = New-Object System.Windows.Forms.Label
$sub.Text = 'Instalando a versão nova. O launcher abre sozinho em alguns segundos.'
$sub.ForeColor = [System.Drawing.Color]::FromArgb(190, 186, 214)
$sub.Font = New-Object System.Drawing.Font('Segoe UI', 10.5)
$sub.TextAlign = 'MiddleCenter'
$sub.SetBounds(0, 86, 560, 30)
$bar = New-Object System.Windows.Forms.ProgressBar
$bar.Style = 'Marquee'
$bar.MarqueeAnimationSpeed = 25
$bar.SetBounds(80, 136, 400, 8)
$f.Controls.AddRange(@($title, $sub, $bar))
$sw = [System.Diagnostics.Stopwatch]::StartNew()
$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 400
$timer.Add_Tick({ if (-not (Test-Path -LiteralPath $flag) -or $sw.Elapsed.TotalSeconds -gt 120) { $timer.Stop(); $f.Close() } })
$timer.Start()
[System.Windows.Forms.Application]::Run($f)
""";

    /// <summary>Mostra a janela de espera antes de o launcher fechar para instalar. Nunca lança.</summary>
    public static void Show()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            File.WriteAllText(FlagPath, DateTime.Now.ToString("o"));
            File.WriteAllText(ScriptPath, Script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));   // BOM: acentos no PowerShell 5
            var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-File", ScriptPath, FlagPath })
                psi.ArgumentList.Add(a);
            Process.Start(psi);
            DebugLog.Write("[UPDATE] Janela de espera da instalação aberta.");
        }
        catch (Exception ex) { DebugLog.Write($"[UPDATE] Não consegui abrir a janela de espera: {ex.Message}"); }
    }

    /// <summary>A versão nova abriu: fecha a janela de espera (se houver).</summary>
    public static void Dismiss()
    {
        try
        {
            if (!File.Exists(FlagPath)) return;
            File.Delete(FlagPath);
            DebugLog.Write("[UPDATE] Versão nova aberta — janela de espera fechada.");
        }
        catch (Exception ex) { DebugLog.Swallowed(ex); }
    }
}
