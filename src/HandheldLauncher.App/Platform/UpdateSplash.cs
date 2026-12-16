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

    // 0.32 (16/12, pedido do Marcelo): pop-up de TV de tubo com chiado, em vez da janela simples — que a
    // tela cheia do Xbox maximizava. O desenho é C# 5 compilado pelo Windows PowerShell na primeira
    // atualização e guardado na pasta temporária (as seguintes só carregam). Se compilar falhar, cai
    // na janela simples de antes.
    private const string CrtVersion = "crt-1";

    private const string Script = """"
param([string]$flag, [string]$dll)
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
[System.Windows.Forms.Application]::EnableVisualStyles()
$crt = @'
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// Janela de espera da atualização do Handheld Launcher: uma TV de tubo com chiado.
// Compilada pelo Windows PowerShell (C# 5, .NET Framework) — sem recursos de C# novos.
public class HlCrtForm : Form
{
    private const int W = 560, H = 400;
    private static readonly Rectangle Screen = new Rectangle(34, 34, 400, 300);
    private const int NoiseW = 200, NoiseH = 150;

    private readonly string _flag;
    private readonly Timer _timer = new Timer();
    private readonly Random _rnd = new Random();
    private readonly Bitmap _noise;
    private readonly byte[] _noiseBytes;
    private readonly int _noiseStride;
    private readonly Bitmap _scanlines;
    private readonly DateTime _start = DateTime.UtcNow;
    private DateTime _closingAt = DateTime.MinValue;
    private readonly Font _title = new Font("Consolas", 18f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly Font _sub = new Font("Consolas", 13f, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Font _tiny = new Font("Segoe UI", 9f, FontStyle.Bold, GraphicsUnit.Pixel);

    public HlCrtForm(string flag)
    {
        _flag = flag;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(W, H);
        TopMost = true;
        ShowInTaskbar = false;
        DoubleBuffered = true;
        BackColor = Color.FromArgb(22, 20, 18);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        using (var path = Rounded(new Rectangle(0, 0, W, H), 26)) Region = new Region(path);

        _noise = new Bitmap(NoiseW, NoiseH, PixelFormat.Format8bppIndexed);
        var pal = _noise.Palette;
        for (int i = 0; i < 256; i++)
        {
            int v = 18 + i * 150 / 255;
            pal.Entries[i] = Color.FromArgb(255, v, v, v + 6 > 255 ? 255 : v + 6);
        }
        _noise.Palette = pal;
        var probe = _noise.LockBits(new Rectangle(0, 0, NoiseW, NoiseH), ImageLockMode.WriteOnly, PixelFormat.Format8bppIndexed);
        _noiseStride = probe.Stride;
        _noise.UnlockBits(probe);
        _noiseBytes = new byte[_noiseStride * NoiseH];

        _scanlines = new Bitmap(Screen.Width, Screen.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(_scanlines))
        using (var line = new SolidBrush(Color.FromArgb(70, 0, 0, 0)))
            for (int y = 0; y < Screen.Height; y += 3) g.FillRectangle(line, 0, y, Screen.Width, 1);

        _timer.Interval = 55;
        _timer.Tick += OnTick;
        _timer.Start();
    }

    // Janela de ferramenta: a tela cheia do Xbox (modo portátil) maximiza janelas comuns.
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x80 /* WS_EX_TOOLWINDOW */ | 0x8 /* WS_EX_TOPMOST */;
            return cp;
        }
    }

    private void OnTick(object sender, EventArgs e)
    {
        // Algo tentou maximizar ou redimensionar? Volta ao tamanho de pop-up, centralizado.
        if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
        if (ClientSize.Width != W || ClientSize.Height != H)
        {
            ClientSize = new Size(W, H);
            var wa = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + (wa.Height - Height) / 2);
        }

        if (_closingAt == DateTime.MinValue)
        {
            var timedOut = (DateTime.UtcNow - _start).TotalSeconds > 120;
            if (timedOut || !File.Exists(_flag)) _closingAt = DateTime.UtcNow;
        }
        else if ((DateTime.UtcNow - _closingAt).TotalMilliseconds > 520)
        {
            _timer.Stop();
            Close();
            return;
        }
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        DrawCabinet(g);

        var screenPath = Rounded(Screen, 34);
        var state = g.Save();
        g.SetClip(screenPath);
        g.FillRectangle(Brushes.Black, Screen);

        double closing = _closingAt == DateTime.MinValue ? -1 : (DateTime.UtcNow - _closingAt).TotalMilliseconds / 520.0;
        if (closing < 0) DrawStatic(g, screenPath);
        else DrawPowerOff(g, closing);

        // brilho de vidro e cantos escuros do tubo
        using (var glass = new LinearGradientBrush(Screen, Color.FromArgb(34, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 60f))
            g.FillEllipse(glass, Screen.X - 60, Screen.Y - 90, Screen.Width, Screen.Height - 40);
        g.Restore(state);
        using (var rim = new Pen(Color.FromArgb(10, 9, 8), 6f)) g.DrawPath(rim, screenPath);
        screenPath.Dispose();
    }

    private void DrawStatic(Graphics g, GraphicsPath screenPath)
    {
        double t = (DateTime.UtcNow - _start).TotalSeconds;
        _rnd.NextBytes(_noiseBytes);
        // faixas de interferência: linhas deslocadas e mais claras de vez em quando
        if (_rnd.Next(4) == 0)
        {
            int y0 = _rnd.Next(NoiseH - 12), rows = 2 + _rnd.Next(10), shift = _rnd.Next(4, 30);
            for (int y = y0; y < y0 + rows; y++)
            {
                int o = y * _noiseStride;
                for (int x = 0; x < NoiseW; x++)
                {
                    int v = _noiseBytes[o + x] + 90;
                    _noiseBytes[o + x] = (byte)(v > 255 ? 255 : v);
                }
                Array.Copy(_noiseBytes, o, _noiseBytes, o + shift, NoiseW - shift);
            }
        }
        var data = _noise.LockBits(new Rectangle(0, 0, NoiseW, NoiseH), ImageLockMode.WriteOnly, PixelFormat.Format8bppIndexed);
        Marshal.Copy(_noiseBytes, 0, data.Scan0, _noiseBytes.Length);
        _noise.UnlockBits(data);

        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(_noise, Screen);
        g.PixelOffsetMode = PixelOffsetMode.Default;

        // faixa que rola de baixo para cima, como sinal fora de sincronia
        int bandH = 70;
        int bandY = Screen.Bottom - (int)((t * 55) % (Screen.Height + bandH));
        using (var band = new LinearGradientBrush(new Rectangle(Screen.X, bandY, Screen.Width, bandH),
            Color.FromArgb(0, 210, 230, 255), Color.FromArgb(48, 210, 230, 255), 90f))
        {
            var blend = new ColorBlend(3);
            blend.Colors = new[] { Color.FromArgb(0, 210, 230, 255), Color.FromArgb(52, 210, 230, 255), Color.FromArgb(0, 210, 230, 255) };
            blend.Positions = new[] { 0f, 0.5f, 1f };
            band.InterpolationColors = blend;
            g.FillRectangle(band, Screen.X, bandY, Screen.Width, bandH);
        }

        // cantos escuros do tubo (antes do texto, para não apagar a mensagem)
        using (var vignette = new PathGradientBrush(screenPath))
        {
            vignette.CenterColor = Color.FromArgb(0, 0, 0, 0);
            vignette.SurroundColors = new[] { Color.FromArgb(200, 0, 0, 0) };
            vignette.FocusScales = new PointF(0.72f, 0.66f);
            g.FillPath(vignette, screenPath);
        }

        // caixa escura atrás do texto, como legenda de TV
        var box = new Rectangle(Screen.X + 34, Screen.Y + 104, Screen.Width - 68, 92);
        using (var shade = new SolidBrush(Color.FromArgb(185, 6, 8, 12))) g.FillRectangle(shade, box);

        int dots = (int)(t * 2.2) % 4;
        string title = "AGUARDE, ESTAMOS ATUALIZANDO" + new string('.', dots) + new string(' ', 3 - dots);
        int jitter = _rnd.Next(18) == 0 ? _rnd.Next(-3, 4) : 0;
        int alpha = 215 + _rnd.Next(40);
        var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        var titleRect = new RectangleF(box.X + jitter, box.Y + 14, box.Width, 30);
        // separação de cor (aberração) e brilho de fósforo
        using (var red = new SolidBrush(Color.FromArgb(alpha / 3, 255, 60, 80)))
            g.DrawString(title, _title, red, new RectangleF(titleRect.X - 2, titleRect.Y, titleRect.Width, titleRect.Height), fmt);
        using (var cyan = new SolidBrush(Color.FromArgb(alpha / 3, 60, 220, 255)))
            g.DrawString(title, _title, cyan, new RectangleF(titleRect.X + 2, titleRect.Y, titleRect.Width, titleRect.Height), fmt);
        using (var main = new SolidBrush(Color.FromArgb(alpha, 236, 244, 255)))
            g.DrawString(title, _title, main, titleRect, fmt);
        using (var sub = new SolidBrush(Color.FromArgb(alpha - 30, 190, 205, 218)))
            g.DrawString("o launcher volta sozinho em instantes", _sub, sub, new RectangleF(box.X + jitter, box.Y + 52, box.Width, 24), fmt);

        g.DrawImageUnscaled(_scanlines, Screen.X, Screen.Y);
    }

    // Desligando: a imagem achata numa linha e vira um ponto que some.
    private void DrawPowerOff(Graphics g, double p)
    {
        if (p > 1) p = 1;
        int cx = Screen.X + Screen.Width / 2, cy = Screen.Y + Screen.Height / 2;
        if (p < 0.55)
        {
            double k = p / 0.55;
            int h = Math.Max(2, (int)(Screen.Height * (1 - k) * (1 - k)));
            int w = Screen.Width - (int)(Screen.Width * 0.08 * k);
            using (var b = new SolidBrush(Color.FromArgb(235, 230, 240, 255)))
                g.FillRectangle(b, cx - w / 2, cy - h / 2, w, h);
        }
        else
        {
            double k = (p - 0.55) / 0.45;
            int w = Math.Max(3, (int)(Screen.Width * 0.92 * (1 - k) * (1 - k)));
            int a = (int)(255 * (1 - k * 0.7));
            using (var b = new SolidBrush(Color.FromArgb(a, 245, 248, 255)))
                g.FillRectangle(b, cx - w / 2, cy - 1, w, 3);
            using (var glow = new SolidBrush(Color.FromArgb((int)(120 * (1 - k)), 170, 210, 255)))
                g.FillEllipse(glow, cx - 10, cy - 10, 20, 20);
        }
    }

    private void DrawCabinet(Graphics g)
    {
        var all = new Rectangle(0, 0, W, H);
        using (var body = new LinearGradientBrush(all, Color.FromArgb(78, 68, 58), Color.FromArgb(36, 31, 27), 90f))
        using (var path = Rounded(new Rectangle(1, 1, W - 2, H - 2), 26))
        {
            g.FillPath(body, path);
            using (var edge = new Pen(Color.FromArgb(110, 98, 86), 2f)) g.DrawPath(edge, path);
        }
        // moldura interna do tubo
        var bezel = Rectangle.Inflate(Screen, 14, 14);
        using (var bz = new LinearGradientBrush(bezel, Color.FromArgb(28, 25, 22), Color.FromArgb(58, 52, 46), 90f))
        using (var bp = Rounded(bezel, 40)) g.FillPath(bz, bp);

        // painel lateral: dois botões giratórios, alto-falante e luz de ligado
        int px = Screen.Right + 26, pw = W - px - 22;
        DrawKnob(g, px + pw / 2, 78, 22, 35);
        DrawKnob(g, px + pw / 2, 146, 17, -50);
        using (var slot = new Pen(Color.FromArgb(20, 18, 16), 3f))
            for (int y = 196; y < 300; y += 9) g.DrawLine(slot, px + 6, y, px + pw - 6, y);
        bool ledOn = _closingAt == DateTime.MinValue || (DateTime.UtcNow - _closingAt).TotalMilliseconds < 260;
        using (var led = new SolidBrush(ledOn ? Color.FromArgb(255, 70, 60) : Color.FromArgb(70, 30, 28)))
            g.FillEllipse(led, px + pw / 2 - 5, 318, 10, 10);
        if (ledOn)
            using (var halo = new SolidBrush(Color.FromArgb(60, 255, 80, 60)))
                g.FillEllipse(halo, px + pw / 2 - 10, 313, 20, 20);

        var fmt = new StringFormat { Alignment = StringAlignment.Near };
        using (var label = new SolidBrush(Color.FromArgb(150, 196, 180, 160)))
            g.DrawString("HANDHELD  LAUNCHER", _tiny, label, Screen.X + 4, Screen.Bottom + 24, fmt);
        // pés
        using (var foot = new SolidBrush(Color.FromArgb(20, 18, 16)))
        {
            g.FillRectangle(foot, 70, H - 8, 70, 8);
            g.FillRectangle(foot, W - 140, H - 8, 70, 8);
        }
    }

    private static void DrawKnob(Graphics g, int cx, int cy, int r, float angle)
    {
        var rect = new Rectangle(cx - r, cy - r, r * 2, r * 2);
        using (var shadow = new SolidBrush(Color.FromArgb(90, 0, 0, 0))) g.FillEllipse(shadow, rect.X + 2, rect.Y + 3, rect.Width, rect.Height);
        using (var b = new LinearGradientBrush(rect, Color.FromArgb(120, 112, 104), Color.FromArgb(34, 31, 29), 60f)) g.FillEllipse(b, rect);
        using (var rim = new Pen(Color.FromArgb(20, 18, 16), 2f)) g.DrawEllipse(rim, rect);
        double a = angle * Math.PI / 180.0;
        using (var notch = new Pen(Color.FromArgb(220, 214, 200), 3f))
            g.DrawLine(notch, cx, cy, cx + (int)(Math.Sin(a) * (r - 5)), cy - (int)(Math.Cos(a) * (r - 5)));
    }

    private static GraphicsPath Rounded(Rectangle r, int radius)
    {
        int d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose(); _noise.Dispose(); _scanlines.Dispose();
            _title.Dispose(); _sub.Dispose(); _tiny.Dispose();
        }
        base.Dispose(disposing);
    }
}

'@
$ok = $false
try {
    if (-not (Test-Path -LiteralPath $dll)) {
        Add-Type -TypeDefinition $crt -ReferencedAssemblies System.Windows.Forms, System.Drawing -OutputAssembly $dll -OutputType Library
    }
    if (-not ('HlCrtForm' -as [type])) { Add-Type -Path $dll }
    $form = New-Object HlCrtForm -ArgumentList $flag
    $ok = $true
} catch {
    try { Remove-Item -LiteralPath $dll -Force -ErrorAction SilentlyContinue } catch {}
}
if ($ok) { [System.Windows.Forms.Application]::Run($form); return }

$f = New-Object System.Windows.Forms.Form
$f.FormBorderStyle = 'None'
$f.StartPosition = 'CenterScreen'
$f.Size = New-Object System.Drawing.Size(560, 190)
$f.TopMost = $true
$f.ShowInTaskbar = $false
$f.BackColor = [System.Drawing.Color]::FromArgb(28, 26, 42)
$title = New-Object System.Windows.Forms.Label
$title.Text = 'Aguarde, estamos atualizando...'
$title.ForeColor = [System.Drawing.Color]::White
$title.Font = New-Object System.Drawing.Font('Segoe UI', 17, [System.Drawing.FontStyle]::Bold)
$title.TextAlign = 'MiddleCenter'
$title.SetBounds(0, 50, 560, 44)
$sub = New-Object System.Windows.Forms.Label
$sub.Text = 'O launcher volta sozinho em instantes.'
$sub.ForeColor = [System.Drawing.Color]::FromArgb(190, 186, 214)
$sub.Font = New-Object System.Drawing.Font('Segoe UI', 10.5)
$sub.TextAlign = 'MiddleCenter'
$sub.SetBounds(0, 102, 560, 30)
$f.Controls.AddRange(@($title, $sub))
$sw = [System.Diagnostics.Stopwatch]::StartNew()
$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 400
$timer.Add_Tick({
    if ($f.WindowState -ne 'Normal') { $f.WindowState = 'Normal' }
    if (-not (Test-Path -LiteralPath $flag) -or $sw.Elapsed.TotalSeconds -gt 120) { $timer.Stop(); $f.Close() }
})
$timer.Start()
[System.Windows.Forms.Application]::Run($f)
"""";

    /// <summary>Mostra a janela de espera antes de o launcher fechar para instalar. Nunca lança.</summary>
    public static void Show()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            File.WriteAllText(FlagPath, DateTime.Now.ToString("o"));
            File.WriteAllText(ScriptPath, Script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));   // BOM: acentos no PowerShell 5
            var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
            var dll = Path.Combine(Path.GetTempPath(), $"HandheldLauncher-{CrtVersion}.dll");
            foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-File", ScriptPath, FlagPath, dll })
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
