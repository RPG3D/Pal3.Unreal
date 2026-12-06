using Pal4.Core.Archive;
using Pal4.Core.UI;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.SharpDemo;
using UnrealSharp.UMG;

namespace ManagedSharpDemo;

/// <summary>
/// The original PAL4 loading screen: black plate, glowing light bar with a
/// transparent frame, and the four-frame juaner mascot from loading.xml.
/// The bar is revealed by translating a black mask over the light strip.
/// </summary>
internal sealed class Pal4LoadingScreen : IDisposable
{
    private const float MascotFrameSeconds = 0.12f;
    private const float IndeterminateSeconds = 2.4f;

    private readonly Pal4CpkArchive _archive;
    private readonly Pal4LoadingLayout _layout;
    private readonly Dictionary<string, UTexture2D?> _atlases = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<UTexture2D> _owned = new();

    private int _sequenceFrame;
    private float _sequenceTimer;
    private float _elapsed;
    private int _maskVisibleSlices = -1;
    private float _targetProgress = -1;
    private float _displayedProgress = -1;
    private bool _hasProgress;
    private string _phase = string.Empty;
    private string _detail = string.Empty;
    private string _destination = string.Empty;
    private int _percent = -1;

    private Pal4LoadingScreen(Pal4CpkArchive archive, Pal4LoadingLayout layout, URuntimeJsonWidget widget)
    {
        _archive = archive;
        _layout = layout;
        Widget = widget;
    }

    public URuntimeJsonWidget Widget { get; }

    public static Pal4LoadingScreen? TryCreate(string? dataRoot)
    {
        if (string.IsNullOrWhiteSpace(dataRoot)) return null;
        string uiPath = Path.Combine(dataRoot, "ui.cpk");
        if (!File.Exists(uiPath)) return null;

        Pal4CpkArchive? archive = null;
        URuntimeJsonWidget? widget = null;
        try
        {
            archive = Pal4CpkArchive.Open(uiPath);
            FVector2D viewport = UWidgetLayoutLibrary.ViewportSize;
            double viewportScale = Math.Max(0.001, UWidgetLayoutLibrary.ViewportScale);
            Pal4LoadingLayout layout = Pal4LoadingLayout.Build(archive,
                viewport.X / viewportScale, viewport.Y / viewportScale);
            // Display-only: an interactive full-screen canvas would capture the
            // mouse/touch (and switch the viewport into UI input mode), blocking
            // the touch "skip" button underneath during movie preparation.
            widget = URuntimeJsonWidgetLibrary.CreatePassiveJsonWidget(layout.Json, 200);
            if (widget == null)
            {
                archive.Dispose();
                return null;
            }

            var screen = new Pal4LoadingScreen(archive, layout, widget);
            foreach (Pal4MenuImagePlacement image in layout.Images)
            {
                screen.ApplyImage(image);
            }

            screen.ApplySequenceFrame(0);
            screen.SetMask(0);
            screen.SetFairy(0);
            return screen;
        }
        catch (Exception error)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning(
                "Pal4", "[pal4] original loading screen unavailable: " + error);
            if (widget is { } created && created.IsValid())
            {
                URuntimeJsonWidgetLibrary.RemoveJsonWidget(created);
            }
            archive?.Dispose();
            return null;
        }
    }

    /// <summary>Known progress in 0..1, or a negative value for an indeterminate bar.</summary>
    public void SetProgress(float progress)
    {
        _hasProgress = progress >= 0;
        _targetProgress = progress;
        if (_hasProgress)
        {
            if (_displayedProgress < 0) _displayedProgress = 0;
        }
        else
        {
            _displayedProgress = -1;
        }
    }

    /// <summary>Names the destination shown on the same row as the phase
    /// and percentage (e.g. 前往太平村 · 正在准备场景 … 42%).</summary>
    public void SetDestination(string? title)
    {
        _destination = title?.Trim() ?? string.Empty;
    }

    /// <summary>Current phase and item detail, mirroring PAL3's loading text.
    /// With a destination, the upper row is only "前往&lt;map&gt;" so the
    /// right-hand percentage never overlaps it; the actual phase moves to
    /// the smaller detail row underneath.</summary>
    public void SetTask(string phase, string detail)
    {
        string shownPhase = _destination.Length > 0 ? $"前往{_destination}" : phase;
        string shownDetail = _destination.Length > 0
            ? (detail.Length > 0 ? $"{phase} · {detail}" : phase)
            : detail;
        if (!string.Equals(shownPhase, _phase, StringComparison.Ordinal))
        {
            _phase = shownPhase;
            Widget.SetElementText("loading_phase", shownPhase);
        }

        if (!string.Equals(shownDetail, _detail, StringComparison.Ordinal))
        {
            _detail = shownDetail;
            Widget.SetElementText("loading_detail", shownDetail);
        }
    }

    public void Tick(float deltaTime)
    {
        _elapsed += deltaTime;

        if (_layout.Sequence is { Frames.Count: > 1 } sequence)
        {
            _sequenceTimer += deltaTime;
            if (_sequenceTimer >= MascotFrameSeconds)
            {
                _sequenceTimer %= MascotFrameSeconds;
                _sequenceFrame = (_sequenceFrame + 1) % sequence.Frames.Count;
                ApplySequenceFrame(_sequenceFrame);
            }
        }

        float progress;
        if (_hasProgress)
        {
            // OpenPAL3 eases the bar instead of stepping it.
            float alpha = 1f - MathF.Exp(-10f * deltaTime);
            _displayedProgress += (_targetProgress - _displayedProgress) * alpha;
            progress = Math.Clamp(_displayedProgress, 0, 1);
        }
        else
        {
            // VLC conversions do not report progress; fill and empty the bar
            // so the screen still looks alive.
            float t = _elapsed % IndeterminateSeconds / IndeterminateSeconds;
            progress = t < 0.5f ? t * 2f : (1f - t) * 2f;
        }

        SetMask(progress);
        SetFairy(progress);

        if (_hasProgress)
        {
            int percent = (int)MathF.Round(progress * 100f);
            if (percent != _percent)
            {
                _percent = percent;
                Widget.SetElementText("loading_percent", percent + "%");
            }
        }
        else if (_percent != -1)
        {
            _percent = -1;
            Widget.SetElementText("loading_percent", string.Empty);
        }
    }

    private void SetMask(float fraction)
    {
        IReadOnlyList<Pal4LoadingMaskSlice> slices = _layout.MaskSlices;
        if (slices.Count == 0) return;

        // The mask covers the unlit right part of the bar. Slices are ordered
        // left to right, so the visible ones form a suffix.
        double leading = _layout.BarLeft + _layout.FillWidth * Math.Clamp(fraction, 0, 1);
        int visible = 0;
        for (int i = slices.Count - 1; i >= 0 && slices[i].Right > leading; i--)
        {
            visible++;
        }

        if (visible == _maskVisibleSlices) return;
        int firstVisible = slices.Count - visible;
        if (_maskVisibleSlices < 0)
        {
            for (int i = 0; i < slices.Count; i++)
            {
                Widget.SetElementVisible(slices[i].ElementId, i >= firstVisible);
            }
        }
        else
        {
            int previousFirst = slices.Count - _maskVisibleSlices;
            int from = Math.Min(firstVisible, previousFirst);
            int to = Math.Max(firstVisible, previousFirst);
            for (int i = from; i < to; i++)
            {
                Widget.SetElementVisible(slices[i].ElementId, i >= firstVisible);
            }
        }

        _maskVisibleSlices = visible;
    }

    /// <summary>Keeps the juaner mascot's centre on the lit bar's leading edge.</summary>
    private void SetFairy(float fraction)
    {
        if (_layout.FairyElementId == null) return;
        double leading = _layout.BarLeft + _layout.FillWidth * Math.Clamp(fraction, 0, 1);
        double delta = leading - _layout.FairyCenterX;
        Widget.SetElementRenderTranslation(_layout.FairyElementId, new FVector2D((float)delta, 0));
    }

    private void ApplyImage(Pal4MenuImagePlacement image)
    {
        // The map slot is emitted as a dark border, not an atlas image; the
        // dark bar mask is emitted as fixed slices by Pal4LoadingLayout.
        if (string.Equals(image.Image, "heitiao", StringComparison.OrdinalIgnoreCase)) return;
        if (string.Equals(image.Image, "loadingdark", StringComparison.OrdinalIgnoreCase)) return;
        if (!TryGetAtlas(image.Set, out UTexture2D? texture) || texture == null) return;
        float u0 = image.AtlasX / (float)texture.SizeX;
        float v0 = image.AtlasY / (float)texture.SizeY;
        float u1 = (image.AtlasX + image.AtlasWidth) / (float)texture.SizeX;
        float v1 = (image.AtlasY + image.AtlasHeight) / (float)texture.SizeY;
        Widget.SetElementImage(image.ElementId, texture, u0, v0, u1, v1);
    }

    private void ApplySequenceFrame(int index)
    {
        if (_layout.Sequence is not { } sequence || sequence.Frames.Count == 0) return;
        Pal4MenuImageRef frame = sequence.Frames[Math.Clamp(index, 0, sequence.Frames.Count - 1)];
        if (!TryGetAtlas(frame.Set, out UTexture2D? texture) || texture == null) return;
        float u0 = frame.AtlasX / (float)texture.SizeX;
        float v0 = frame.AtlasY / (float)texture.SizeY;
        float u1 = (frame.AtlasX + frame.AtlasWidth) / (float)texture.SizeX;
        float v1 = (frame.AtlasY + frame.AtlasHeight) / (float)texture.SizeY;
        Widget.SetElementImage(sequence.ElementId, texture, u0, v0, u1, v1);
    }

    private bool TryGetAtlas(string set, out UTexture2D? texture)
    {
        if (_atlases.TryGetValue(set, out texture)) return texture != null;
        if (!_layout.AtlasPaths.TryGetValue(set, out string? entryPath)) return false;

        Pal4CpkEntry? entry = _archive.FindByPath(entryPath) ?? _archive.Find(Path.GetFileName(entryPath));
        if (entry == null) return false;

        texture = RenderingLibrary.ImportBufferAsTexture2D(_archive.ReadAllBytes(entry));
        _atlases[set] = texture;
        if (texture != null) _owned.Add(texture);
        return texture != null;
    }

    public void Dispose()
    {
        // Detach the widget first; releasing its textures alone would leave a
        // stale full-screen canvas above the movie or the loaded scene.
        if (Widget.IsValid())
        {
            URuntimeJsonWidgetLibrary.RemoveJsonWidget(Widget);
        }

        // These textures come from ImportBufferAsTexture2D, which is not
        // registered with GPal3Assets; ReleaseTransientAsset is a no-op and
        // RequestTransientAssetCollection only forces a full GC.
        _owned.Clear();
        _atlases.Clear();
        _archive.Dispose();
    }
}
