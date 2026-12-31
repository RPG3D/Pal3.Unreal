using ManagedPalUnreal.Rendering;
using Pal.Rendering;
using Pal.UI.Frontend;
using Pal.UI;
using UnrealSharp.Engine;
using PalUnreal.UI;
using UnrealSharp.PalUnreal;

namespace ManagedPalUnreal;

/// <summary>Retail HUD art and its lifetime. Art and transparent hit targets have independent bounds.</summary>
public sealed class HudArtwork(PalWidget widget) : IDisposable
{
    private readonly List<UTexture2D> _owned = new();
    private Clip? _button;

    // On desktop there is no persistent touch menu. Show only the logo, with no hit target.
    public static PalWidget? CreateSaveLogo() =>
        PalWidget.CreateJsonWidgetFromFile(MenuLayouts.LayoutFolder + "AutoSaveLogo.json", 108, false);

    public sealed class Clip(UTexture2D[] frames, IReadOnlyList<WindowsCursor.Step> steps)
    {
        private int _step;
        private double _remaining = steps[0].Jiffies;
        public UTexture2D Current => frames[steps[_step].FrameIndex];

        public void Advance(float deltaTime)
        {
            if (steps.Count == 1) return;
            _remaining -= deltaTime * 60.0;
            while (_remaining <= 0)
            {
                _step = (_step + 1) % steps.Count;
                _remaining += steps[_step].Jiffies;
            }
        }
    }

    public UTexture2D? BindImage(string id, string fallback, Func<UTexture2D?> load,
        int x, int y, int width, int height)
    {
        try
        {
            if (load() is { } texture)
            {
                _owned.Add(texture);
                float w = texture.SizeX, h = texture.SizeY;
                if (x + width <= w && y + height <= h &&
                    widget.SetElementImage(id + "_art", texture, x / w, y / h,
                        (x + width) / w, (y + height) / h)) return texture;
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("HUD", $"{id}: {error.Message}");
        }
        Fallback(id, fallback);
        return null;
    }

    private void Fallback(string id, string label)
    {
        widget.SetElementImage(id + "_art", null!);
        widget.SetElementText(id, label);
    }

    public Clip? LoadCursor(string path)
    {
        try
        {
            if (!UProjectFileLibrary.ReadBytes(path, out var bytes)) return null;
            var cursor = WindowsCursor.Read(bytes.ToArray());
            var frames = new UTexture2D[cursor.Frames.Count];
            for (int i = 0; i < frames.Length; i++)
            {
                var f = cursor.Frames[i];
                if (f.Width != f.Height) throw new InvalidDataException("Expected a square HUD cursor");
                var texture = UnrealTextureBackend.Instance.Upload(new RgbaTexture(f.Width, f.Height, f.Rgba, mipmaps: false));
                if (texture == null) return null;
                frames[i] = texture;
                _owned.Add(texture);
            }
            return new(frames, cursor.Steps);
        }
        catch (InvalidDataException error)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("HUD", $"{path}: {error.Message}");
            return null;
        }
    }

    public UTexture2D? BindCursor(string id, string path, string fallback)
    {
        _button = LoadCursor(path) ?? LoadCursor(fallback);
        if (_button == null) { Fallback(id, "交互"); return null; }
        widget.SetElementText(id, "");
        widget.SetElementImage(id + "_art", _button.Current);
        return _button.Current;
    }

    public void TickCursor(string id, float deltaTime)
    {
        if (_button == null) return;
        var previous = _button.Current;
        _button.Advance(deltaTime);
        if (!ReferenceEquals(previous, _button.Current))
            widget.SetElementImage(id + "_art", _button.Current);
    }

    public void Show(string id, bool visible)
    {
        widget.SetElementVisible(id + "_art", visible);
        widget.SetElementVisible(id, visible);
    }

    public void Dispose()
    {
        foreach (var texture in _owned) UnrealTextureBackend.Release(texture);
        _owned.Clear();
        _button = null;
    }
}
