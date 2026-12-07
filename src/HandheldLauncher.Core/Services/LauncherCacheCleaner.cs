namespace HandheldLauncher.Core.Services;

/// <summary>
/// 0.29 — Limpeza do cache do próprio launcher. Só o que se refaz sozinho (baixado de novo
/// quando precisar) ou que é sobra: informações de jogos baixadas, imagens de conquistas e
/// capturas da loja, capas do catálogo do Xbox Cloud, log antigo, relatórios de falha velhos,
/// arquivos temporários e cópias de arquivos estragados.
///
/// <para><b>Nunca</b> toca em configurações, biblioteca, receitas, metas e aprendizado do TDP,
/// diário de sessões, amostras de bateria, capas dos jogos (podem ser escolhidas à mão), saves
/// ou backups de cor da tela. A lista de exclusão abaixo é conferida por teste.</para>
/// </summary>
public static class LauncherCacheCleaner
{
    /// <summary>Uma categoria do que pode sair.</summary>
    public sealed record Category(string Name, string Description, IReadOnlyList<string> Files, long Bytes);

    /// <summary>Arquivos e pastas que a limpeza jamais apaga (nomes relativos à pasta do launcher).</summary>
    public static readonly IReadOnlyList<string> Protected = new[]
    {
        "settings.json", "library.json", "recipes.json", "recipe-restore.json",
        "smart-tdp.json", "smart-tdp-targets.json", "smart-tdp-resets.json",
        "session-diary.jsonl", "sessions.jsonl", "battery", "battery-wear.jsonl",
        "gamma_backup.bin", "health-alerts.json", "debug.log", "quit-flag.txt",
    };

    /// <summary>O que dá para limpar agora, por categoria (só categorias com algo dentro).</summary>
    public static IReadOnlyList<Category> Scan(string root, DateTime nowUtc)
    {
        var result = new List<Category>();
        void Add(string name, string description, IEnumerable<string> files)
        {
            var list = files.Where(f => !IsProtected(root, f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (list.Count == 0) return;
            result.Add(new Category(name, description, list, list.Sum(SizeOf)));
        }

        Add("Informações de jogos baixadas",
            "Descrições, notas e dados das lojas. Baixadas de novo ao abrir a página do jogo.",
            FilesIn(Path.Combine(root, "details-cache")).Concat(FilesIn(Path.Combine(root, "rawg_cache"))));

        Add("Imagens de conquistas e capturas",
            "Ícones de conquistas e capturas de tela da loja. Baixadas de novo quando aparecerem.",
            FilesIn(Path.Combine(root, "artwork", "achievements")).Concat(FilesIn(Path.Combine(root, "artwork", "screenshots"))));

        Add("Capas do Xbox Cloud",
            "Capas do catálogo de jogos na nuvem. Baixadas de novo ao abrir o catálogo.",
            FilesIn(Path.Combine(root, "xcloud", "images")));

        var old = nowUtc.AddDays(-14);
        var dayAgo = nowUtc.AddDays(-1);
        Add("Logs e sobras",
            "Log da sessão anterior, relatórios de falha com mais de 14 dias, temporários e cópias de arquivos estragados.",
            Existing(Path.Combine(root, "debug.old.log"))
                .Concat(FilesIn(Path.Combine(root, "crashes")).Where(f => ModifiedUtc(f) < old))
                .Concat(TopFiles(root, "*.tmp").Where(f => ModifiedUtc(f) < dayAgo))
                .Concat(TopFiles(root, "*.bad")));

        return result;
    }

    /// <summary>Apaga os arquivos das categorias. Arquivo em uso é pulado. Devolve bytes liberados e pulados.</summary>
    public static (long FreedBytes, int Skipped) Clean(string root, IEnumerable<Category> categories)
    {
        long freed = 0;
        var skipped = 0;
        foreach (var file in categories.SelectMany(c => c.Files))
        {
            if (IsProtected(root, file) || !IsInside(root, file)) { skipped++; continue; }
            try
            {
                var size = SizeOf(file);
                File.Delete(file);
                freed += size;
            }
            catch { skipped++; }
        }
        return (freed, skipped);
    }

    public static bool IsProtected(string root, string file)
    {
        string rel;
        try { rel = Path.GetRelativePath(root, file); }
        catch { return true; }
        var first = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
        return Protected.Any(p => string.Equals(p, first, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsInside(string root, string file)
    {
        var r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(file).StartsWith(r, StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> FilesIn(string dir)
    {
        try { return Directory.Exists(dir) ? Directory.GetFiles(dir, "*", SearchOption.AllDirectories) : Array.Empty<string>(); }
        catch { return Array.Empty<string>(); }
    }

    private static IEnumerable<string> TopFiles(string dir, string pattern)
    {
        try { return Directory.Exists(dir) ? Directory.GetFiles(dir, pattern, SearchOption.TopDirectoryOnly) : Array.Empty<string>(); }
        catch { return Array.Empty<string>(); }
    }

    private static IEnumerable<string> Existing(string file) => File.Exists(file) ? new[] { file } : Array.Empty<string>();

    private static long SizeOf(string file)
    {
        try { return new FileInfo(file).Length; } catch { return 0; }
    }

    private static DateTime ModifiedUtc(string file)
    {
        try { return File.GetLastWriteTimeUtc(file); } catch { return DateTime.MaxValue; }
    }
}
