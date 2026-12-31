using System.Globalization;

namespace Pal.UI;

public enum PerformanceProfileMode
{
    Off,
    Basic,
    Detail,
    Full
}

/// <summary>
/// Engine-neutral state for the touch/desktop performance profile HUD.
/// Sampling uses wall-clock frame times, independent of story speed, fixed
/// FPS settings or pauses. Views render the values and feed engine metrics.
/// </summary>
public sealed class PerformanceProfile
{
    public const int HistoryCapacity = 150;
    public const double WindowSeconds = 0.25;
    public const float GraphCeilingMs = 47f;
    public const double MintBudgetMs = 1000.0 / 50;
    public const double GoldBudgetMs = 1000.0 / 30;

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private readonly float[] _history = new float[HistoryCapacity];
    private int _historyHead;
    private int _historyCount;
    private int _windowFrames;
    private double _windowStart = -1;
    private double _windowPeak;
    private int _storyFrames;
    private double _storyDirector;
    private double _storyActors;
    private double _storyCamera;
    private double _storyWorld;
    private double _storyHud;

    public PerformanceProfileMode Mode { get; private set; } = PerformanceProfileMode.Off;
    public bool Visible => Mode != PerformanceProfileMode.Off;
    public bool Details => Mode is PerformanceProfileMode.Detail or PerformanceProfileMode.Full;
    public bool Graph => Mode == PerformanceProfileMode.Full;
    public string ModeLabel => Mode switch
    {
        PerformanceProfileMode.Basic => "基础",
        PerformanceProfileMode.Detail => "详情",
        PerformanceProfileMode.Full => "完整",
        _ => "关"
    };

    public double FrameMs { get; private set; }
    public double PeakMs { get; private set; }
    public bool HasStory { get; private set; }
    public double StoryDirectorMs { get; private set; }
    public double StoryActorsMs { get; private set; }
    public double StoryCameraMs { get; private set; }
    public double StoryWorldMs { get; private set; }
    public double StoryHudMs { get; private set; }

    // Engine-specific values are refreshed by the view after RecordFrame
    // crosses a WindowSeconds boundary (or on demand).
    public double ProcessMs { get; set; }
    public double PhysicsMs { get; set; }
    public double RenderCpuMs { get; set; }
    public double GpuMs { get; set; }
    public double DrawCalls { get; set; }
    public double Primitives { get; set; }
    public double VramBytes { get; set; }
    public double RamBytes { get; set; }
    public double RamPeakBytes { get; set; }
    public double ManagedBytes { get; set; }
    public int ViewportWidth { get; set; }
    public int ViewportHeight { get; set; }

    public int HistoryCount => _historyCount;

    public string FpsText => FrameMs > 0 && double.IsFinite(FrameMs)
        ? (1000.0 / FrameMs).ToString("F1", Invariant) : "—";
    public string FrameText => FormatMs(FrameMs);
    public string PeakText => FormatMs(PeakMs);
    public string ProcessMaxText => FormatMs(ProcessMs);
    public string PhysicsMaxText => FormatMs(PhysicsMs);
    public string RenderCpuText => FormatMs(RenderCpuMs);
    public string GpuText => FormatMs(GpuMs);
    public string DrawCallsText => FormatCount(DrawCalls);
    public string PrimitivesText => FormatCount(Primitives);
    public string VramText => FormatMiB(VramBytes);
    public string RamText => FormatMiB(RamBytes);
    public string RamPeakText => FormatMiB(RamPeakBytes);
    public string ManagedText => FormatMiB(ManagedBytes);
    public string ViewportText => ViewportWidth > 0 && ViewportHeight > 0
        ? $"{ViewportWidth} × {ViewportHeight}" : "—";
    public string StoryDirectorText => FormatMs(StoryDirectorMs);
    public string StoryActorsText => FormatMs(StoryActorsMs);
    public string StoryCameraText => FormatMs(StoryCameraMs);
    public string StoryWorldText => FormatMs(StoryWorldMs);
    public string StoryHudText => FormatMs(StoryHudMs);

    public void Initialize(string? setting)
    {
        Mode = ParseSetting(setting);
        Reset();
    }

    public static PerformanceProfileMode ParseSetting(string? setting) =>
        setting?.Trim().ToLowerInvariant() switch
        {
            "full" => PerformanceProfileMode.Full,
            "detail" => PerformanceProfileMode.Detail,
            "1" or "basic" or "on" => PerformanceProfileMode.Basic,
            _ => PerformanceProfileMode.Off
        };

    public void SetMode(PerformanceProfileMode mode)
    {
        Mode = mode;
        Reset();
    }

    /// <summary>Menu cycle: hidden -> basic -> full -> hidden.</summary>
    public void Cycle()
    {
        bool full = Visible && Details && Graph;
        SetMode(full ? PerformanceProfileMode.Off
            : Visible ? PerformanceProfileMode.Full : PerformanceProfileMode.Basic);
    }

    public void Reset()
    {
        _historyHead = 0;
        _historyCount = 0;
        Array.Clear(_history, 0, _history.Length);
        _windowFrames = 0;
        _windowStart = -1;
        _windowPeak = 0;
        FrameMs = 0;
        PeakMs = 0;
        HasStory = false;
        StoryDirectorMs = StoryActorsMs = StoryCameraMs = StoryWorldMs = StoryHudMs = 0;
        ResetStory();
        ProcessMs = PhysicsMs = RenderCpuMs = GpuMs = 0;
        DrawCalls = Primitives = 0;
        VramBytes = RamBytes = RamPeakBytes = ManagedBytes = 0;
        ViewportWidth = ViewportHeight = 0;
    }

    private void ResetStory()
    {
        _storyFrames = 0;
        _storyDirector = _storyActors = _storyCamera = _storyWorld = _storyHud = 0;
    }

    /// <summary>
    /// Records one rendered frame. Returns true when a WindowSeconds sample
    /// window closes and text/graph values should be refreshed (the view should
    /// then also refresh its engine metrics).
    /// </summary>
    public bool RecordFrame(double nowSeconds, double frameMs)
    {
        if (!Visible) return false;
        if (!double.IsFinite(nowSeconds)) nowSeconds = 0;
        if (!double.IsFinite(frameMs) || frameMs < 0) frameMs = 0;

        _history[_historyHead] = (float)frameMs;
        _historyHead = (_historyHead + 1) % HistoryCapacity;
        if (_historyCount < HistoryCapacity) _historyCount++;

        if (_windowStart < 0)
        {
            _windowStart = nowSeconds;
            _windowFrames = 0;
            _windowPeak = 0;
        }
        _windowFrames++;
        _windowPeak = Math.Max(_windowPeak, frameMs);
        if (nowSeconds - _windowStart < WindowSeconds) return false;

        double elapsedMs = (nowSeconds - _windowStart) * 1000.0;
        FrameMs = _windowFrames > 0 ? elapsedMs / _windowFrames : 0;
        PeakMs = _windowPeak;
        _windowStart = nowSeconds;
        _windowFrames = 0;
        _windowPeak = 0;

        HasStory = _storyFrames > 0;
        if (HasStory)
        {
            StoryDirectorMs = _storyDirector / _storyFrames;
            StoryActorsMs = _storyActors / _storyFrames;
            StoryCameraMs = _storyCamera / _storyFrames;
            StoryWorldMs = _storyWorld / _storyFrames;
            StoryHudMs = _storyHud / _storyFrames;
        }
        ResetStory();
        return true;
    }

    public void RecordStory(double directorMs, double actorsMs, double cameraMs, double worldMs, double hudMs)
    {
        if (!Visible || !Details) return;
        _storyDirector += directorMs;
        _storyActors += actorsMs;
        _storyCamera += cameraMs;
        _storyWorld += worldMs;
        _storyHud += hudMs;
        _storyFrames++;
    }

    /// <summary>Chronological frame sample, 0 = oldest retained sample.</summary>
    public float HistoryAt(int index)
    {
        if (index < 0 || index >= _historyCount) return 0f;
        int start = _historyHead - _historyCount;
        if (start < 0) start += HistoryCapacity;
        return _history[(start + index) % HistoryCapacity];
    }

    public static string FormatMs(double ms) =>
        ms <= 0 || !double.IsFinite(ms) ? "—" :
        ms < 0.01 ? "<0.01 ms" : ms.ToString("F2", Invariant) + " ms";

    public static string FormatCount(double count) =>
        count > 0 && double.IsFinite(count)
            ? Math.Round(count).ToString("N0", Invariant) : "—";

    public static string FormatMiB(double bytes) =>
        bytes > 0 && double.IsFinite(bytes)
            ? (bytes / 1048576.0).ToString("F1", Invariant) + " MiB" : "—";
}

/// <summary>
/// Cross-assembly access to the active profile (needed by Unreal's GameHost
/// overlay and frontend pause menus, which are compiled into separate assemblies
/// but share the same Pal.UI instance). Single-view hosts can use it too.
/// </summary>
public static class PerformanceProfileHost
{
    public static PerformanceProfile? Current { get; set; }
    public static string ModeLabel => Current?.ModeLabel ?? "关";
    public static bool Visible => Current?.Visible == true;
    public static bool Details => Current?.Details == true;
    public static bool Graph => Current?.Graph == true;

    public static void Cycle() => Current?.Cycle();

    public static void RecordStory(double directorMs, double actorsMs, double cameraMs,
        double worldMs, double hudMs) =>
        Current?.RecordStory(directorMs, actorsMs, cameraMs, worldMs, hudMs);
}
