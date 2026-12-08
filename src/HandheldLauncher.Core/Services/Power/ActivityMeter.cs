using System.Collections.Concurrent;
using System.Diagnostics;

namespace HandheldLauncher.Core.Services.Power;

/// <summary>
/// Quanto cada função do launcher trabalha: quantas vezes acordou e quanto tempo levou.
/// Serve ao diagnóstico de bateria ("o launcher está gastando? com o quê?"). Custo próprio
/// desprezível: dois Stopwatch.GetTimestamp e dois Interlocked por medição.
/// </summary>
public static class ActivityMeter
{
    private sealed class Counter
    {
        public long Count;
        public long Ticks;
        public long Bytes;
    }

    private static readonly ConcurrentDictionary<string, Counter> _counters = new(StringComparer.Ordinal);

    /// <summary>Mede o bloco até o Dispose: <c>using var _ = ActivityMeter.Measure("sensores");</c></summary>
    public static Scope Measure(string name) => new(name, Stopwatch.GetTimestamp(), GC.GetAllocatedBytesForCurrentThread());

    public readonly struct Scope : IDisposable
    {
        private readonly string _name;
        private readonly long _start;
        private readonly long _startBytes;

        internal Scope(string name, long start, long startBytes) { _name = name; _start = start; _startBytes = startBytes; }

        public void Dispose()
        {
            if (_name is null) return;
            Add(_name, Stopwatch.GetTimestamp() - _start);
            // 0.29: memória alocada pela função (mesma thread) — o launcher chegou a alocar GBs por
            // minuto com jogo aberto, e o coletor de lixo é que gastava o processador.
            var bytes = GC.GetAllocatedBytesForCurrentThread() - _startBytes;
            if (bytes > 0) Interlocked.Add(ref _counters.GetOrAdd(_name, _ => new Counter()).Bytes, bytes);
        }
    }

    /// <summary>Lê e zera só a memória alocada por função (bytes) desde a última leitura.</summary>
    public static Dictionary<string, long> TakeAllocationSnapshot()
    {
        var result = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var (name, c) in _counters)
        {
            var bytes = Interlocked.Exchange(ref c.Bytes, 0);
            if (bytes > 0) result[name] = bytes;
        }
        return result;
    }

    /// <summary>Registra uma medição já feita (em ticks do Stopwatch).</summary>
    public static void Add(string name, long stopwatchTicks)
    {
        var c = _counters.GetOrAdd(name, _ => new Counter());
        Interlocked.Increment(ref c.Count);
        Interlocked.Add(ref c.Ticks, Math.Max(0, stopwatchTicks));
    }

    /// <summary>Lê e zera: quantas vezes e quantos milissegundos cada função gastou desde a última leitura.</summary>
    public static Dictionary<string, ActivityUsage> TakeSnapshot()
    {
        var result = new Dictionary<string, ActivityUsage>(StringComparer.Ordinal);
        foreach (var (name, c) in _counters)
        {
            var count = Interlocked.Exchange(ref c.Count, 0);
            var ticks = Interlocked.Exchange(ref c.Ticks, 0);
            if (count == 0) continue;
            result[name] = new ActivityUsage(count, ticks * 1000.0 / Stopwatch.Frequency);
        }
        return result;
    }
}

/// <summary>Uso de uma função num intervalo: vezes que acordou e milissegundos de trabalho.</summary>
public readonly record struct ActivityUsage(long Count, double Ms);
