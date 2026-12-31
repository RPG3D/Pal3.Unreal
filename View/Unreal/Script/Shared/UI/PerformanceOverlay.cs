using ManagedPalUnreal.Rendering;
using Pal.Rendering;
using System.Diagnostics;
using Pal.UI;
using Pal.UI.Frontend;
using UnrealSharp.Engine;
using UnrealSharp.InputCore;
using UnrealSharp.PalUnreal;
using PalUnreal.UI;
using UnrealSharp.UMG;

namespace ManagedPalUnreal;

/// <summary>
/// Host-level performance profile overlay shared by the launcher and all game
/// sessions. F3 or a three-finger tap cycles hidden -> basic -> full. Three
/// fingers avoid colliding with UE's four-finger console popup.
/// </summary>
public sealed class PerformanceOverlay : IDisposable
{
    private const int ZOrder = 250;
    private readonly PerformanceProfile _profile = new();
    private readonly bool[] _touchWasDown = new bool[10];
    private PalWidget? _widget;
    private UTexture2D? _graphTexture;
    private byte[]? _graphBytes;
    private long _lastTicks;
    private int _shownMode = -1;
    private bool _shownHasStory;
    private bool _threeFingerFired;
    private bool _disposed;
    private double _windowProcessMax;
    private double _windowPhysicsMax;
    private float _latestRenderMs;
    private float _latestGpuMs;
    private int _latestDrawCalls;
    private int _latestPrimitives;

    public PerformanceOverlay()
    {
        _profile.Initialize(Environment.GetEnvironmentVariable("DOTNETPAL_PROFILE"));
        PerformanceProfileHost.Current = _profile;
    }

    public void Tick(APlayerController? pc)
    {
        if (_disposed) return;
        if (pc != null) HandleInput(pc);
        long nowTicks = Stopwatch.GetTimestamp();
        if (!_profile.Visible)
        {
            _lastTicks = 0;
            _windowProcessMax = 0;
            _windowPhysicsMax = 0;
            if (_widget != null) DisposeWidget();
            _shownMode = -1;
            return;
        }

        double seconds = nowTicks / (double)Stopwatch.Frequency;
        double frameMs = _lastTicks == 0 ? 0 : (nowTicks - _lastTicks) * 1000.0 / Stopwatch.Frequency;
        _lastTicks = nowTicks;
        AccumulateNativeFrameStats();
        bool refreshed = _profile.RecordFrame(seconds, frameMs);
        if (refreshed) SampleMetrics();
        if (_widget == null || _shownMode != (int)_profile.Mode || _shownHasStory != _profile.HasStory)
            RebuildWidget();
        if (refreshed)
        {
            RefreshTexts();
            if (_profile.Graph) UpdateGraph();
        }
    }

    private void HandleInput(APlayerController pc)
    {
        bool shortcut = pc.WasInputKeyJustPressed(Keys.F3) &&
            !pc.IsInputKeyDown(Keys.LeftControl) && !pc.IsInputKeyDown(Keys.RightControl) &&
            !pc.IsInputKeyDown(Keys.LeftShift) && !pc.IsInputKeyDown(Keys.RightShift) &&
            !pc.IsInputKeyDown(Keys.LeftAlt) && !pc.IsInputKeyDown(Keys.RightAlt);
        if (shortcut) Toggle();

        int downCount = 0;
        bool newTouch = false;
        for (int finger = 0; finger < _touchWasDown.Length; finger++)
        {
            pc.GetInputTouchState((ETouchIndex)finger, out _, out _, out bool down);
            if (down)
            {
                downCount++;
                if (!_touchWasDown[finger])
                {
                    _touchWasDown[finger] = true;
                    newTouch = true;
                }
            }
            else _touchWasDown[finger] = false;
        }
        if (downCount >= 3 && newTouch && !_threeFingerFired)
        {
            _threeFingerFired = true;
            Toggle();
        }
        if (downCount == 0) _threeFingerFired = false;
    }

    private void Toggle()
    {
        _profile.Cycle();
        _shownMode = -1;
        if (!_profile.Visible)
        {
            DisposeWidget();
            _lastTicks = 0;
            _windowProcessMax = 0;
            _windowPhysicsMax = 0;
        }
    }

    private void RebuildWidget()
    {
        DisposeWidget();
        _shownMode = (int)_profile.Mode;
        _shownHasStory = _profile.HasStory;
        if (!_profile.Visible) return;
        _widget = PalWidget.CreatePassiveJsonWidget(PerformanceHudLayout.Build(_profile), ZOrder);
        if (_widget == null) return;
        RefreshTexts();
        if (_profile.Graph) UpdateGraph();
    }

    private void DisposeWidget()
    {
        if (_widget != null) PalWidget.RemoveJsonWidget(_widget);
        _widget = null;
        if (_graphTexture != null)
        {
            UnrealTextureBackend.Release(_graphTexture);
            _graphTexture = null;
        }
    }

    private void UpdateGraph()
    {
        if (_widget == null) return;
        _graphBytes ??= new byte[PerformanceGraph.Width * PerformanceGraph.Height * 4];
        PerformanceGraph.Render(_profile, PerformanceGraph.Width, PerformanceGraph.Height, _graphBytes,
            bottomUp: false);
        UTexture2D? texture = UnrealTextureBackend.Instance.Upload(new RgbaTexture(
            PerformanceGraph.Width, PerformanceGraph.Height, _graphBytes, mipmaps: false));
        if (texture == null) return;
        _widget.SetElementImage(PerformanceHudLayout.GraphId, texture, 0f, 0f, 1f, 1f);
        if (_graphTexture != null) UnrealTextureBackend.Release(_graphTexture);
        _graphTexture = texture;
    }

    private void RefreshTexts()
    {
        if (_widget != null) PerformancePresenter.Refresh(_widget.Document, _profile);
    }

    private void AccumulateNativeFrameStats()
    {
        UPalPerformanceHelper.GetFrameStats(out float gameMs, out float renderMs, out float rhiMs,
            out float gpuMs, out float physicsMs, out int drawCalls, out int primitives);
        if (gameMs > _windowProcessMax) _windowProcessMax = gameMs;
        if (physicsMs > _windowPhysicsMax) _windowPhysicsMax = physicsMs;
        _latestRenderMs = renderMs;
        _latestGpuMs = gpuMs;
        _latestDrawCalls = drawCalls;
        _latestPrimitives = primitives;
    }

    private void SampleMetrics()
    {
        var viewport = UWidgetLayoutLibrary.ViewportSize;
        _profile.ViewportWidth = (int)Math.Round(viewport.X);
        _profile.ViewportHeight = (int)Math.Round(viewport.Y);
        _profile.ProcessMs = _windowProcessMax;
        _profile.PhysicsMs = _windowPhysicsMax;
        _windowProcessMax = 0;
        _windowPhysicsMax = 0;
        _profile.RenderCpuMs = _latestRenderMs;
        _profile.GpuMs = _latestGpuMs;
        _profile.DrawCalls = _latestDrawCalls;
        _profile.Primitives = _latestPrimitives;
        UPalPerformanceHelper.GetMemoryStats(out long usedPhysical, out long peakPhysical, out long vram);
        _profile.RamBytes = usedPhysical;
        _profile.RamPeakBytes = Math.Max(peakPhysical, usedPhysical);
        _profile.VramBytes = vram;
        if (_profile.RamBytes <= 0)
        {
            try
            {
                using Process process = Process.GetCurrentProcess();
                _profile.RamBytes = process.WorkingSet64;
                _profile.RamPeakBytes = Math.Max(process.PeakWorkingSet64, _profile.RamBytes);
            }
            catch { }
        }
        long managed = 0;
        try { managed = GC.GetTotalMemory(false); } catch { }
        _profile.ManagedBytes = managed;
        if (_profile.RamBytes <= 0) _profile.RamBytes = managed;
        if (_profile.RamPeakBytes < _profile.RamBytes) _profile.RamPeakBytes = _profile.RamBytes;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DisposeWidget();
        if (ReferenceEquals(PerformanceProfileHost.Current, _profile)) PerformanceProfileHost.Current = null;
        UnrealTextureBackend.RequestCollection();
    }
}
