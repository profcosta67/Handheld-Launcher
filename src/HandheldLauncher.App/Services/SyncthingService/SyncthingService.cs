using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using HandheldLauncher.App.Diagnostics;

namespace HandheldLauncher.Services.Syncthing;

/// <summary>
/// Sobe e mantém o Syncthing em segundo plano e garante que a GUI local já
/// responde antes de a tela embutida (WebView) apontar para ela.
/// </summary>
public sealed class SyncthingService : IDisposable
{
    /// <summary>Endereço da interface web local — é a URL carregada no WebView.</summary>
    public const string BaseUrl = "http://127.0.0.1:8384";

    private static readonly HttpClient HealthClient = new() { Timeout = TimeSpan.FromSeconds(2) };

    private Process? _syncthingProcess;
    private string? _syncthingPath;

    /// <summary>True quando o syncthing.exe foi encontrado (Tools do app, PATH ou instalação padrão).</summary>
    public bool IsAvailable => !string.IsNullOrEmpty(_syncthingPath);

    public bool IsRunning => _syncthingProcess != null && !_syncthingProcess.HasExited;

    public void Initialize()
    {
        _syncthingPath = FindSyncthingExecutable();
        if (_syncthingPath != null)
        {
            DebugLog.Write($"[Syncthing] Executável encontrado em: {_syncthingPath}");
        }
        else
        {
            DebugLog.Write("[Syncthing] Executável não encontrado. A sincronização não funcionará até que o Syncthing seja instalado.");
        }
    }

    public bool Start()
    {
        if (IsRunning) return true;
        if (string.IsNullOrEmpty(_syncthingPath)) return false;

        // 0.32 (17/12): se o launcher foi fechado à força, o Syncthing da sessão anterior sobrava rodando
        // (e a nova abertura dava "Failed to acquire lock", além de segurar arquivos da pasta do launcher
        // durante atualizações). Se for o NOSSO executável, adota o processo em vez de tentar subir outro;
        // o desligamento normal passa a encerrá-lo como se tivesse sido iniciado por esta sessão.
        if (TryAdoptOrphan()) return true;

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = _syncthingPath,
                Arguments = "serve --no-browser", // Roda em background sem abrir o navegador
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            _syncthingProcess = Process.Start(startInfo);
            if (_syncthingProcess != null)
            {
                ChildProcessJob.TryAdd(_syncthingProcess);   // se o launcher morrer de qualquer jeito, o Syncthing morre junto
                // 24/11 (relato: "salvando as modificações" na tela roxa e não saía): a saída do
                // Syncthing era redirecionada e nunca lida. Quando o buffer do Windows enche — e
                // criar/compartilhar uma pasta gera bastante log —, o Syncthing trava esperando
                // alguém ler, e a interface fica presa. Agora a saída é lida o tempo todo; só avisos
                // e erros vão para o nosso log.
                _syncthingProcess.OutputDataReceived += (_, e) => NoteSyncthingLine(e.Data);
                _syncthingProcess.ErrorDataReceived += (_, e) => NoteSyncthingLine(e.Data);
                _syncthingProcess.BeginOutputReadLine();
                _syncthingProcess.BeginErrorReadLine();
                DebugLog.Write("[Syncthing] Processo iniciado em segundo plano.");
                return true;
            }
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[Syncthing] Erro ao iniciar: {ex.Message}");
        }

        return false;
    }

    /// <summary>
    /// Garante o Syncthing no ar: se a GUI já responde (inclusive uma instância
    /// aberta fora do launcher, ou de uma sessão anterior) não inicia nada;
    /// senão inicia o executável e espera a GUI responder até
    /// <paramref name="timeout"/>. Devolve false se não der para ficar pronto.
    /// </summary>
    public async Task<bool> EnsureRunningAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (await IsGuiUpAsync(cancellationToken).ConfigureAwait(false)) return true;

        if (!IsAvailable)
        {
            DebugLog.Write("[Syncthing] Executável não encontrado: não há como iniciar.");
            return false;
        }

        if (!Start()) return false;

        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (await IsGuiUpAsync(cancellationToken).ConfigureAwait(false)) return true;
            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        }

        DebugLog.Write($"[Syncthing] GUI não respondeu em {timeout.TotalSeconds:0}s.");
        return false;
    }

    // /rest/noauth/health responde 200 assim que a GUI está pronta para uso —
    // mais confiável do que esperar um tempo fixo depois do Process.Start.
    private static async Task<bool> IsGuiUpAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await HealthClient
                .GetAsync(BaseUrl + "/rest/noauth/health", cancellationToken)
                .ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    private static int _loggedLines;

    private static void NoteSyncthingLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        if (!(line.Contains("WARNING", StringComparison.Ordinal) || line.Contains("ERROR", StringComparison.Ordinal)
              || line.Contains("WRN", StringComparison.Ordinal) || line.Contains("ERR", StringComparison.Ordinal))) return;
        if (Interlocked.Increment(ref _loggedLines) > 200) return;   // não enche o log
        DebugLog.Write($"[Syncthing] {line.Trim()}");
    }

    // Processos adotados (o "monitor" do syncthing serve e o filho dele têm o mesmo nome). Parados juntos no Stop.
    private readonly System.Collections.Generic.List<Process> _adopted = new();

    private bool TryAdoptOrphan()
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(_syncthingPath)) return false;
        try
        {
            // Só o Syncthing que vem NA PASTA do launcher (Tools\syncthing.exe) é "nosso". Um Syncthing do
            // usuário (PATH, instalação padrão, SyncTrayzor...) nunca é adotado nem encerrado por nós.
            var bundled = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "Tools", "syncthing.exe"));
            if (!string.Equals(Path.GetFullPath(_syncthingPath), bundled, StringComparison.OrdinalIgnoreCase)) return false;

            foreach (var p in Process.GetProcessesByName("syncthing"))
            {
                var keep = false;
                try
                {
                    var path = p.MainModule?.FileName;
                    if (path is not null && !p.HasExited
                        && string.Equals(Path.GetFullPath(path), bundled, StringComparison.OrdinalIgnoreCase))
                    {
                        ChildProcessJob.TryAdd(p);
                        _adopted.Add(p);
                        keep = true;
                    }
                }
                catch (Exception ex) { DebugLog.Swallowed(ex); }
                finally { if (!keep) p.Dispose(); }
            }

            if (_adopted.Count == 0) return false;
            _syncthingProcess = _adopted[0];
            DebugLog.Write($"[Syncthing] {_adopted.Count} processo(s) da sessão anterior ainda rodando — adotados em vez de iniciar outro.");
            return true;
        }
        catch (Exception ex) { DebugLog.Swallowed(ex); }
        return false;
    }

    public void Stop()
    {
        if (_syncthingProcess == null) return;
        try
        {
            foreach (var other in _adopted)
            {
                try { if (!other.HasExited) other.Kill(entireProcessTree: true); }
                catch (Exception ex) { DebugLog.Swallowed(ex); }
            }
            _adopted.Clear();
            if (!_syncthingProcess.HasExited)
            {
                _syncthingProcess.Kill(entireProcessTree: true);
                _syncthingProcess.WaitForExit(3000);
            }
            _syncthingProcess.Dispose();
            _syncthingProcess = null;
            DebugLog.Write("[Syncthing] Processo parado.");
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[Syncthing] Erro ao parar: {ex.Message}");
        }
    }

    public void Dispose() => Stop();

    private string? FindSyncthingExecutable()
    {
        // Fase 1 Linux: o binário é `syncthing` no Linux/macOS e `syncthing.exe`
        // no Windows.
        var exeName = OperatingSystem.IsWindows() ? "syncthing.exe" : "syncthing";

        // 1. Procura na pasta Tools do próprio launcher
        var localPath = Path.Combine(AppContext.BaseDirectory, "Tools", exeName);
        if (File.Exists(localPath)) return localPath;

        // 2. Procura no PATH do sistema
        var paths = Environment.GetEnvironmentVariable("PATH")?.Split(Path.PathSeparator) ?? Array.Empty<string>();
        foreach (var path in paths)
        {
            var fullPath = Path.Combine(path, exeName);
            if (File.Exists(fullPath)) return fullPath;
        }

        // 3. Locais comuns por plataforma
        if (OperatingSystem.IsWindows())
        {
            var commonPaths = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Syncthing", "syncthing.exe"),
                "C:\\ProgramData\\chocolatey\\bin\\syncthing.exe"
            };
            return commonPaths.FirstOrDefault(File.Exists);
        }

        // Linux: instalações manuais costumam ficar fora do PATH.
        var linuxCandidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "syncthing"),
            "/usr/local/bin/syncthing"
        };
        return linuxCandidates.FirstOrDefault(File.Exists);
    }
}

/// <summary>
/// 0.32 (17/12): "job" do Windows com a regra "ao fechar o job, mata tudo dentro". O launcher guarda o job até
/// morrer; se ele for encerrado à força (vigia de 12 s, Gerenciador de Tarefas, queda), o Windows encerra o
/// Syncthing junto — sem processo órfão e sem arquivo da pasta do launcher preso na atualização.
/// Só Windows; qualquer falha é ignorada (o comportamento antigo continua valendo).
/// </summary>
internal static class ChildProcessJob
{
    private static IntPtr _job;
    private static bool _failed;
    private static readonly object Gate = new();

    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x2000;

    [StructLayout(LayoutKind.Sequential)]
    private struct JobBasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobExtendedLimitInformation
    {
        public JobBasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    public static void TryAdd(Process process)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            lock (Gate)
            {
                if (_failed) return;
                if (_job == IntPtr.Zero)
                {
                    _job = CreateJobObject(IntPtr.Zero, null);
                    if (_job == IntPtr.Zero) { _failed = true; return; }

                    var info = new JobExtendedLimitInformation();
                    info.BasicLimitInformation.LimitFlags = JobObjectLimitKillOnJobClose;
                    var size = Marshal.SizeOf<JobExtendedLimitInformation>();
                    var ptr = Marshal.AllocHGlobal(size);
                    try
                    {
                        Marshal.StructureToPtr(info, ptr, false);
                        if (!SetInformationJobObject(_job, JobObjectExtendedLimitInformation, ptr, (uint)size))
                        {
                            DebugLog.Write($"[Syncthing] Job do Windows não configurado (erro {Marshal.GetLastWin32Error()}) — segue sem ele.");
                            _failed = true;
                            return;
                        }
                    }
                    finally { Marshal.FreeHGlobal(ptr); }
                }

                if (!AssignProcessToJobObject(_job, process.Handle))
                    DebugLog.Write($"[Syncthing] Não foi possível ligar o processo ao job (erro {Marshal.GetLastWin32Error()}) — segue sem ele.");
            }
        }
        catch (Exception ex) { DebugLog.Swallowed(ex); }
    }
}
