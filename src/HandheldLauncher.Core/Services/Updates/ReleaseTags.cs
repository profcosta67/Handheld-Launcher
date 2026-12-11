using System.Text.RegularExpressions;

namespace HandheldLauncher.Core.Services.Updates;

/// <summary>
/// 0.29 — Achar a versão mais nova sem a API do GitHub. A API pública limita ~60 consultas
/// por hora por rede (11/12: o Legion ficou o dia todo com "403 rate limit" e o launcher
/// dizia "versão mais recente"). A página de releases em Atom
/// (github.com/&lt;dono&gt;/&lt;repo&gt;/releases.atom) não entra nesse limite; dela tiramos as
/// tags, e os arquivos vêm de github.com/.../releases/download/&lt;tag&gt;/, também sem API.
/// </summary>
public static partial class ReleaseTags
{
    [GeneratedRegex(@"/releases/tag/([^""<>\s]+)", RegexOptions.CultureInvariant)]
    private static partial Regex TagLink();

    /// <summary>Tags citadas no Atom, sem repetição, na ordem em que aparecem.</summary>
    public static IReadOnlyList<string> FromAtom(string? atom)
    {
        var list = new List<string>();
        if (string.IsNullOrEmpty(atom)) return list;
        foreach (Match m in TagLink().Matches(atom))
        {
            var tag = Uri.UnescapeDataString(m.Groups[1].Value);
            if (!list.Contains(tag, StringComparer.OrdinalIgnoreCase)) list.Add(tag);
        }
        return list;
    }

    /// <summary>A maior tag do tipo pedido: beta ("v1.2.3-beta.4") ou oficial ("v1.2.3"). Null se não houver.</summary>
    public static string? Newest(IEnumerable<string> tags, bool beta)
    {
        string? best = null;
        ReleaseVersion? bestVersion = null;
        foreach (var tag in tags)
        {
            if (ReleaseVersion.TryParse(tag) is not { } v || v.IsBeta != beta) continue;
            if (bestVersion is null || v.CompareTo(bestVersion) > 0) { best = tag; bestVersion = v; }
        }
        return best;
    }
}

/// <summary>"v0.29.0-beta.88" / "0.28.0": só o formato que o projeto usa (oficial ou -beta.N).</summary>
public sealed record ReleaseVersion(int Major, int Minor, int Patch, int? Beta) : IComparable<ReleaseVersion>
{
    public bool IsBeta => Beta is not null;

    public static ReleaseVersion? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var s = text.Trim();
        if (s.StartsWith('v') || s.StartsWith('V')) s = s[1..];
        int? beta = null;
        var dash = s.IndexOf('-');
        if (dash >= 0)
        {
            var pre = s[(dash + 1)..];
            s = s[..dash];
            if (!pre.StartsWith("beta.", StringComparison.OrdinalIgnoreCase)
                || !int.TryParse(pre[5..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var b))
                return null;
            beta = b;
        }
        var parts = s.Split('.');
        if (parts.Length != 3) return null;
        var n = new int[3];
        for (var i = 0; i < 3; i++)
            if (!int.TryParse(parts[i], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out n[i])) return null;
        return new ReleaseVersion(n[0], n[1], n[2], beta);
    }

    public int CompareTo(ReleaseVersion? other)
    {
        if (other is null) return 1;
        var c = Major.CompareTo(other.Major);
        if (c == 0) c = Minor.CompareTo(other.Minor);
        if (c == 0) c = Patch.CompareTo(other.Patch);
        if (c != 0) return c;
        // SemVer: 1.2.3-beta.N < 1.2.3
        if (Beta is null) return other.Beta is null ? 0 : 1;
        if (other.Beta is null) return -1;
        return Beta.Value.CompareTo(other.Beta.Value);
    }
}

/// <summary>
/// 0.29 — Quando a API do GitHub responder "rate limit", espera antes de tentar de novo
/// (cada tentativa bloqueada também conta no limite).
/// </summary>
public sealed class RateLimitBackoff
{
    public static readonly TimeSpan Wait = TimeSpan.FromMinutes(60);
    private DateTime? _until;

    public static bool IsRateLimit(Exception ex) =>
        ex.Message.Contains("rate limit", StringComparison.OrdinalIgnoreCase)
        || (ex.Message.Contains("403", StringComparison.Ordinal) && ex.Message.Contains("limit", StringComparison.OrdinalIgnoreCase));

    public void Hit(DateTime nowUtc) => _until = nowUtc + Wait;

    public void Clear() => _until = null;

    /// <summary>Até quando esperar (UTC), ou null se pode tentar.</summary>
    public DateTime? BlockedUntil(DateTime nowUtc) => _until is { } u && nowUtc < u ? u : null;
}
