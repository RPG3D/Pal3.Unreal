namespace ManagedSharpDemo;

using System.Diagnostics;
using System.Globalization;
using UnrealSharp;

/// <summary>One aggregate per resource operation, scoped to synchronous loading
/// steps. Never carry a scope across a yield or into a background task.</summary>
internal sealed class Pal5LoadProfile
{
    [ThreadStatic] private static Pal5LoadProfile? _current;
    private readonly Dictionary<string, Bucket> _buckets = new();
    private long _accounted;
    public bool TraceEnabled { get; set; }

    private sealed class Bucket
    {
        public int Count;
        public long Ticks, Self, Peak;
        public string? Slowest;
    }

    public void Reset()
    {
        _buckets.Clear();
        _accounted = 0;
    }

    public readonly struct Activation : IDisposable
    {
        private readonly Pal5LoadProfile? _previous;
        internal Activation(Pal5LoadProfile profile)
        {
            _previous = _current;
            _current = profile;
        }
        public void Dispose() => _current = _previous;
    }

    public Activation Activate() => new(this);

    public ref struct Scope
    {
        private readonly Pal5LoadProfile? _owner;
        private readonly string _kind;
        private readonly string? _name;
        private readonly long _start, _prior;
        private CpuTraceScope _trace;
        private readonly bool _tracing;

        internal Scope(Pal5LoadProfile owner, string kind, string? name)
        {
            _owner = owner;
            _kind = kind;
            _name = name;
            // Use fixed timer names. Paths belong in the summary, never in the trace name table.
            _tracing = owner.TraceEnabled;
            _trace = _tracing ? Profiler.TraceScope(kind) : default;
            _prior = owner._accounted;
            _start = Stopwatch.GetTimestamp();
        }

        public void Dispose()
        {
            if (_owner == null) return;
            long elapsed = Stopwatch.GetTimestamp() - _start;
            if (_tracing) _trace.Dispose();
            // Nested scopes have already charged their own exclusive time.
            long self = elapsed - (_owner._accounted - _prior);
            _owner._accounted += self;
            _owner.Add(_kind, _name, elapsed, self);
        }
    }

    public static Scope Measure(string kind, string? name = null) =>
        _current is { } profile ? new Scope(profile, kind, name) : default;

    // Request latency includes overlapping work and time between polls.
    public static void RecordLatency(string kind, string name, long start) =>
        _current?.Add(kind, name, Stopwatch.GetTimestamp() - start, 0);

    private void Add(string kind, string? name, long elapsed, long self)
    {
        if (!_buckets.TryGetValue(kind, out var bucket)) _buckets.Add(kind, bucket = new());
        bucket.Count++;
        bucket.Ticks += elapsed;
        bucket.Self += self;
        if (elapsed <= bucket.Peak) return;
        bucket.Peak = elapsed;
        bucket.Slowest = name;
    }

    public void Log(string scene)
    {
        foreach (string row in Describe())
            UnrealSharp.Log.UnrealLogger.Log("Pal5", $"[pal5] load {scene} {row}");
    }

    public IEnumerable<string> Describe()
    {
        static double Ms(long ticks) => ticks * 1000d / Stopwatch.Frequency;
        foreach (var (kind, b) in _buckets.OrderByDescending(pair => pair.Value.Self))
            yield return string.Create(CultureInfo.InvariantCulture,
                $"{kind} count={b.Count} selfMs={Ms(b.Self):F2} totalMs={Ms(b.Ticks):F2} maxMs={Ms(b.Peak):F2} slowest={b.Slowest ?? "-"}");
    }
}
