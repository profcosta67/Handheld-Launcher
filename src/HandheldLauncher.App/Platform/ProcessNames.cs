using System.Runtime.InteropServices;
using System.Text;

namespace HandheldLauncher.App.Platform;

/// <summary>
/// v0.28: nome do executável de um processo sem o custo do <c>Process.ProcessName</c>.
/// No Windows, <c>ProcessName</c> de outro processo tira um "retrato" de TODOS os processos do
/// sistema (um buffer de MBs a cada chamada). O vigia do jogo fazia isso para cada janela aberta a
/// cada segundo: o diagnóstico de bateria mostrou o launcher alocando ~4,5 GB/min e fazendo ~40
/// coletas completas de memória por minuto durante o jogo — quase um núcleo do processador.
/// Aqui é só abrir o processo e perguntar o caminho (OpenProcess + QueryFullProcessImageName), com
/// um cache curto por pid.
/// </summary>
internal static class ProcessNames
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private static readonly Dictionary<uint, (string Name, long At)> Cache = new();
    private static readonly object Gate = new();

    /// <summary>Nome sem ".exe", em minúsculas; null se não deu para ler.</summary>
    public static string? TryGet(uint pid)
    {
        if (pid == 0) return null;
        var now = Environment.TickCount64;
        lock (Gate)
        {
            if (Cache.TryGetValue(pid, out var c) && now - c.At < 10_000) return c.Name;
        }

        string? name = null;
        if (OperatingSystem.IsWindows())
        {
            var h = OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (h != IntPtr.Zero)
            {
                try
                {
                    var sb = new StringBuilder(1024);
                    var size = (uint)sb.Capacity;
                    if (QueryFullProcessImageName(h, 0, sb, ref size))
                        name = Path.GetFileNameWithoutExtension(sb.ToString()).ToLowerInvariant();
                }
                finally { CloseHandle(h); }
            }
        }
        if (name is null) return null;

        lock (Gate)
        {
            if (Cache.Count > 512) Cache.Clear();
            Cache[pid] = (name, now);
        }
        return name;
    }

    /// <summary>0.31: caminho completo do executável (acesso limitado — funciona com antitrapaça, ao contrário de MainModule).</summary>
    public static string? TryGetPath(uint pid)
    {
        if (pid == 0 || !OperatingSystem.IsWindows()) return null;
        var h = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            var size = (uint)sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder exeName, ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
