using System.Diagnostics;
using System.Text.Json;
using UnrealSharp;

namespace ManagedSharpDemo;

/// <summary>Opt-in managed timing; disabled during normal play and never advances a script.</summary>
internal sealed class Pal4TickProfile
{
    private sealed class Metric
    {
        public long Ticks;
        public long MaxTicks;
        public long Count;
    }

    private readonly Dictionary<string, Metric> _metrics = new(StringComparer.Ordinal);
    private bool _enabled;
    private bool _traceEnabled;
    private readonly Dictionary<string, long> _allocated = new(StringComparer.Ordinal);
    private bool _allocationAvailable = true;

    public bool Enabled => _enabled;
    public bool TraceEnabled => _traceEnabled;
    public TraceRegion Trace(string name) => new(_traceEnabled, name);

    // Keep the disabled path entirely managed: the SDK's TraceScope still
    // encodes its name and enters native code when the CPU channel is off.
    // Each region captures its own enabled state so an in-tick control command
    // cannot leave an already opened native scope unbalanced.
    public ref struct TraceRegion
    {
        private CpuTraceScope _scope;
        private bool _active;

        internal TraceRegion(bool enabled, string name)
        {
            _scope = enabled ? Profiler.TraceScope(name) : default;
            _active = enabled;
        }

        public void Dispose()
        {
            if (!_active) return;
            _scope.Dispose();
            _active = false;
        }
    }

    public long Begin() => _enabled ? Stopwatch.GetTimestamp() : 0;
    public long BeginAllocation()
    {
        if (!_enabled || !_allocationAvailable) return -1;
        try { return GC.GetAllocatedBytesForCurrentThread(); }
        catch (NotSupportedException) { _allocationAvailable = false; return -1; }
    }

    public void EndAllocation(string name, long start)
    {
        if (start < 0 || !_enabled) return;
        _allocated.TryGetValue(name, out long total);
        _allocated[name] = total + GC.GetAllocatedBytesForCurrentThread() - start;
    }

    public void End(string name, long start)
    {
        if (start == 0 || !_enabled) return;
        Add(name, Stopwatch.GetTimestamp() - start);
    }

    public void Step(string name, ref long start)
    {
        if (start == 0 || !_enabled) return;
        Add(name, Stopwatch.GetTimestamp() - start);
        start = Stopwatch.GetTimestamp();
    }

    private void Add(string name, long elapsed)
    {
        if (!_metrics.TryGetValue(name, out Metric? metric))
            _metrics.Add(name, metric = new Metric());
        metric.Ticks += elapsed;
        metric.MaxTicks = Math.Max(metric.MaxTicks, elapsed);
        metric.Count++;
    }

    public string Control(string command)
    {
        switch (command.Trim().ToLowerInvariant())
        {
            case "on": _metrics.Clear(); _allocated.Clear(); _enabled = true; break;
            case "off": _enabled = false; _traceEnabled = false; break;
            case "trace-on": _traceEnabled = true; break;
            case "trace-off": _traceEnabled = false; break;
            case "reset": _metrics.Clear(); _allocated.Clear(); break;
            case "": case "dump": break;
            default: return "bad-profile-action";
        }
        double milliseconds = 1000.0 / Stopwatch.Frequency;
        long frames = _metrics.TryGetValue("total", out Metric? totalMetric) ? totalMetric.Count : 0;
        return JsonSerializer.Serialize(new
        {
            enabled = _enabled,
            traceEnabled = _traceEnabled,
            allocatedBytesPerTick = _allocated.ToDictionary(pair => pair.Key,
                pair => frames > 0 ? (double)pair.Value / frames : 0),
            stages = _metrics.ToDictionary(pair => pair.Key, pair => new
            {
                calls = pair.Value.Count,
                meanMs = pair.Value.Ticks * milliseconds / pair.Value.Count,
                maxMs = pair.Value.MaxTicks * milliseconds,
                perTickMs = frames > 0 ? pair.Value.Ticks * milliseconds / frames : 0,
            }),
        });
    }
}
