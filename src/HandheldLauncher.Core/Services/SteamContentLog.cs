using System.Text.RegularExpressions;

namespace HandheldLauncher.Core.Services;

/// <summary>
/// 0.31 — Lê o fim do <c>logs/content_log.txt</c> da Steam para saber, quase ao vivo, o que ela está
/// fazendo com cada jogo: baixando, atualizando arquivos (staging/commit), pausado, terminado.
/// O <c>appmanifest_*.acf</c> só é regravado de tempos em tempos (por isso o painel mostrava 0%
/// num jogo que a Steam já estava atualizando). Leitura tolerante: linha que não entende é ignorada.
/// </summary>
public static class SteamContentLog
{
    public enum Phase { None, Downloading, Updating, Paused, Queued, Finished }

    public sealed class AppStatus
    {
        public Phase Phase { get; set; }
        public long? DownloadDone { get; set; }
        public long? DownloadTotal { get; set; }
        public long? StageDone { get; set; }
        public long? StageTotal { get; set; }
        /// <summary>Ordem da última linha sobre o app (maior = mais recente).</summary>
        public int LastLine { get; set; }
    }

    // 0.32 (log real de 15/12): a Steam escreve "AppID 123 App update changed : ..." — com "App" antes.
    private static readonly Regex UpdateChanged = new(@"AppID\s+(\d+)\s+(?:App\s+)?update changed\s*:\s*(.*)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex StateChanged = new(@"AppID\s+(\d+)\s+state changed\s*:\s*(.*)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Finished = new(@"AppID\s+(\d+)\s+(?:finished update|update canceled|update cancelled)(.*)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Started = new(@"AppID\s+(\d+)\s+update started\s*:\s*download\s+(\d+)\s*/\s*(\d+).*?stage\s+(\d+)\s*/\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static Dictionary<string, AppStatus> Parse(string text)
    {
        var result = new Dictionary<string, AppStatus>();
        if (string.IsNullOrEmpty(text)) return result;
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            Match m;
            if ((m = Started.Match(line)).Success)
            {
                var s = Get(result, m.Groups[1].Value, i);
                s.DownloadDone = long.Parse(m.Groups[2].Value);
                s.DownloadTotal = long.Parse(m.Groups[3].Value);
                s.StageDone = long.Parse(m.Groups[4].Value);
                s.StageTotal = long.Parse(m.Groups[5].Value);
            }
            else if ((m = UpdateChanged.Match(line)).Success)
            {
                var s = Get(result, m.Groups[1].Value, i);
                var flags = m.Groups[2].Value;
                s.Phase = !Contains(flags, "Running Update") && !Contains(flags, "Downloading") && !Contains(flags, "Staging") && !Contains(flags, "Committing")
                    ? (Contains(flags, "Paused") || Contains(flags, "Suspended") ? Phase.Paused : Phase.None)
                    : Contains(flags, "Downloading") ? Phase.Downloading
                    : Contains(flags, "Staging") || Contains(flags, "Committing") || Contains(flags, "Verifying") || Contains(flags, "Validating") || Contains(flags, "Preallocating") ? Phase.Updating
                    : Contains(flags, "Paused") ? Phase.Paused
                    : Phase.Downloading;
            }
            else if ((m = StateChanged.Match(line)).Success)
            {
                var s = Get(result, m.Groups[1].Value, i);
                var flags = m.Groups[2].Value;
                if (Contains(flags, "Fully Installed") && !Contains(flags, "Update Required") && !Contains(flags, "Update Running"))
                    s.Phase = Phase.Finished;
                // 0.32: na fila da Steam (ou suspenso pela própria Steam para outro passar na frente)
                else if (Contains(flags, "Update Queued") && !Contains(flags, "Update Running") && s.Phase is not (Phase.Downloading or Phase.Updating))
                    s.Phase = Contains(flags, "Paused") ? Phase.Paused : Phase.Queued;   // "(Suspended)" = esperando a vez
            }
            else if ((m = Finished.Match(line)).Success)
            {
                // "update canceled : Priority (Suspended)" é a Steam pondo outro na frente, não o fim
                Get(result, m.Groups[1].Value, i).Phase = Contains(m.Groups[2].Value, "Suspended") ? Phase.Queued : Phase.Finished;
            }
        }
        return result;
    }

    /// <summary>Lê só o fim do arquivo (a Steam o deixa crescer bastante). Null se não houver.</summary>
    public static Dictionary<string, AppStatus>? Read(string steamRoot, int tailBytes = 96 * 1024)
    {
        try
        {
            var path = Path.Combine(steamRoot, "logs", "content_log.txt");
            if (!File.Exists(path)) return null;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length > tailBytes) fs.Seek(-tailBytes, SeekOrigin.End);
            using var reader = new StreamReader(fs);
            return Parse(reader.ReadToEnd());
        }
        catch { return null; }
    }

    private static bool Contains(string flags, string word) => flags.Contains(word, StringComparison.OrdinalIgnoreCase);

    private static AppStatus Get(Dictionary<string, AppStatus> d, string id, int line)
    {
        if (!d.TryGetValue(id, out var s)) d[id] = s = new AppStatus();
        s.LastLine = line;
        return s;
    }
}
