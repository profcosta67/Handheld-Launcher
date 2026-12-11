using System.Diagnostics;
using Microsoft.Win32;
using HandheldLauncher.App.Diagnostics;

namespace HandheldLauncher.App.Platform;

/// <summary>
/// 0.30 — Tira o Lossless Scaling da inicialização do Windows (pedido do usuário em 11/12: o
/// launcher abre o Lossless só quando ele for escolhido no Quick Settings). Desliga do mesmo jeito
/// que o Gerenciador de Tarefas → Inicializar: marca a entrada como desativada em
/// "StartupApproved", sem apagar nada — dá para religar pelo próprio Gerenciador de Tarefas.
/// Tarefas agendadas que abrem o Lossless no logon também são desativadas (schtasks /DISABLE).
/// Opção: <c>"BlockLosslessAutostart": false</c> no settings.json deixa como está.
/// </summary>
internal static class LosslessAutostart
{
    private const string ExeName = "LosslessScaling.exe";
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Run32Path = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedRun = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ApprovedRun32 = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32";
    private const string ApprovedFolder = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";

    public static void DisableAll()
    {
        if (!OperatingSystem.IsWindows()) return;
        var changed = 0;
        try
        {
            changed += DisableRunEntries(Registry.CurrentUser, RunPath, ApprovedRun);
            changed += DisableRunEntries(Registry.LocalMachine, RunPath, ApprovedRun);
            changed += DisableRunEntries(Registry.LocalMachine, Run32Path, ApprovedRun32);
            changed += DisableStartupFolder(Registry.CurrentUser, Environment.GetFolderPath(Environment.SpecialFolder.Startup));
            changed += DisableStartupFolder(Registry.LocalMachine, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup));
            changed += DisableScheduledTasks();
        }
        catch (Exception ex) { DebugLog.Write($"[PATINHO] Não consegui conferir a inicialização do Lossless: {ex.Message}"); }
        if (changed > 0) DebugLog.Write($"[PATINHO] Lossless tirado da inicialização do Windows ({changed} entrada(s)).");
    }

    private static int DisableRunEntries(RegistryKey hive, string runPath, string approvedPath)
    {
        using var run = hive.OpenSubKey(runPath);
        if (run is null) return 0;
        var n = 0;
        foreach (var name in run.GetValueNames())
        {
            if (run.GetValue(name) is not string cmd || !cmd.Contains(ExeName, StringComparison.OrdinalIgnoreCase)) continue;
            if (MarkDisabled(hive, approvedPath, name)) { n++; DebugLog.Write($"[PATINHO] Inicialização desativada: '{name}' ({cmd})."); }
        }
        return n;
    }

    private static int DisableStartupFolder(RegistryKey hive, string folder)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return 0;
        var n = 0;
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            var name = Path.GetFileName(file);
            if (!name.Contains("Lossless", StringComparison.OrdinalIgnoreCase)) continue;
            if (MarkDisabled(hive, ApprovedFolder, name)) { n++; DebugLog.Write($"[PATINHO] Atalho de inicialização desativado: '{name}'."); }
        }
        return n;
    }

    /// <summary>Mesmo formato do Gerenciador de Tarefas: 12 bytes, primeiro = 3 (desativado) + data.</summary>
    private static bool MarkDisabled(RegistryKey hive, string approvedPath, string valueName)
    {
        try
        {
            using var key = hive.CreateSubKey(approvedPath, writable: true);
            if (key is null) return false;
            if (key.GetValue(valueName) is byte[] { Length: > 0 } current && (current[0] & 1) == 1) return false;   // já desativado
            var data = new byte[12];
            data[0] = 3;
            BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(data, 4);
            key.SetValue(valueName, data, RegistryValueKind.Binary);
            return true;
        }
        catch (Exception ex) { DebugLog.Write($"[PATINHO] Não consegui desativar '{valueName}': {ex.Message}"); return false; }
    }

    private static int DisableScheduledTasks()
    {
        var csv = RunSchtasks("/Query /FO CSV /V /NH");
        if (csv is null) return 0;
        var n = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // /V repete a tarefa por gatilho
        foreach (var line in csv.Split('\n'))
        {
            if (!line.Contains(ExeName, StringComparison.OrdinalIgnoreCase)) continue;
            var fields = ParseCsv(line);
            if (fields.Count < 4) continue;
            var task = fields[1];
            var status = fields.Count > 3 ? fields[3] : "";
            if (string.IsNullOrWhiteSpace(task) || !seen.Add(task) || status.Contains("Desabilitad", StringComparison.OrdinalIgnoreCase)
                || status.Contains("Disabled", StringComparison.OrdinalIgnoreCase)) continue;
            if (RunSchtasks($"/Change /TN \"{task}\" /DISABLE") is not null) { n++; DebugLog.Write($"[PATINHO] Tarefa agendada do Lossless desativada: '{task}'."); }
        }
        return n;
    }

    private static string? RunSchtasks(string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("schtasks.exe", args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            });
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(15000)) { try { p.Kill(); } catch { } return null; }
            return p.ExitCode == 0 ? output : null;
        }
        catch (Exception ex) { DebugLog.Swallowed(ex); return null; }
    }

    private static List<string> ParseCsv(string line)
    {
        var fields = new List<string>();
        var sb = new System.Text.StringBuilder();
        var quoted = false;
        foreach (var c in line.TrimEnd('\r'))
        {
            if (c == '"') { quoted = !quoted; continue; }
            if (c == ',' && !quoted) { fields.Add(sb.ToString()); sb.Clear(); continue; }
            sb.Append(c);
        }
        fields.Add(sb.ToString());
        return fields;
    }
}
