using Pal.Rendering;
using Pal4.Core.Formats;
using Pal5.Core.Formats;

namespace Pal5.Rendering;

/// <summary>Managed DDS/TGA path. A full texture belongs to its scene.
/// Cropped textures belong to the caller, so HUD elements can survive a map change.</summary>
public class Pal5TextureSet<T> : IDisposable where T : class
{
    private readonly Func<string, byte[]> _read;
    private readonly IRgbaTextureBackend<T> _backend;
    private readonly Action<T> _release;
    private readonly Action<string> _report;
    private readonly TextureCache<(T? Texture, bool Cutout, bool Translucent, string? Path)> _textures;
    private readonly Dictionary<string, DdsImage> _cropSources = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _failed = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public T White { get; }
    public int Loaded => _textures.Loaded;
    public int Failed => _failed.Count;

    public Pal5TextureSet(Func<string, byte[]> read, IRgbaTextureBackend<T> backend, Action<T> release, Action<string> report)
    {
        _read = read;
        _backend = backend;
        _release = release;
        _report = report;
        _textures = new(info => info.Texture != null, info => release(info.Texture!));
        White = backend.Upload(new RgbaTexture(1, 1, [255, 255, 255, 255], false));
    }

    public void Clear()
    {
        bool used = Loaded != 0 || Failed != 0 || _cropSources.Count != 0;
        _cropSources.Clear();
        _failed.Clear();
        _textures.Clear();
        if (used) AfterClear();
    }

    protected virtual void AfterClear() { }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { Clear(); }
        finally
        {
            _textures.Dispose();
            _release(White);
        }
    }

    // Full uploads drop their decoded CPU copy. Only repeated crops need to retain it.
    private DdsImage? Decode(string path, bool keepPixels)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(Pal5TextureSet<T>));
        if (_cropSources.TryGetValue(path, out var image)) return image;
        if (_failed.Contains(path)) return null;
        try
        {
            byte[] bytes = _read(path);
            image = path.EndsWith(".tga", StringComparison.OrdinalIgnoreCase)
                ? Pal5Tga.Read(bytes)
                : DdsReader.Read(bytes);
            if (keepPixels) _cropSources[path] = image;
            return image;
        }
        catch (Exception error)
        {
            _failed.Add(path);
            _report($"Texture '{path}' failed: {error.Message}");
            return null;
        }
    }

    public (T? Texture, bool Cutout, bool Translucent, string? Path) GetTexture(string? path, bool linear = false)
    {
        if (string.IsNullOrEmpty(path)) return default;
        var key = new TextureKey(path, Linear: linear);
        if (_textures.TryGet(key, out var info)) return info;
        var request = _textures.Begin(key);
        var decoded = Decode(path, keepPixels: false);
        if (decoded == null) return request.Publish(default);
        var texture = _backend.Upload(new RgbaTexture(decoded.Width, decoded.Height, decoded.Pixels,
            mipmaps: true, linear: linear));
        return request.Publish((texture, decoded.UsesAlphaCutout, decoded.UsesAlphaBlend, path));
    }

    public (int Width, int Height, bool TransparentCorner)? GetImageMetrics(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var image = Decode(path, keepPixels: true);
        return image == null ? null : (image.Width, image.Height, image.Pixels[^1] == 0);
    }

    public T? GetNormalizedRegion(string? path, float u0, float v0, float u1, float v1)
    {
        if (string.IsNullOrEmpty(path) || Decode(path, keepPixels: true) is not { } decoded) return null;
        int x0 = Math.Clamp((int)MathF.Round(MathF.Min(u0, u1) * decoded.Width), 0, decoded.Width - 1);
        int y0 = Math.Clamp((int)MathF.Round(MathF.Min(v0, v1) * decoded.Height), 0, decoded.Height - 1);
        int x1 = Math.Clamp((int)MathF.Round(MathF.Max(u0, u1) * decoded.Width), x0 + 1, decoded.Width);
        int y1 = Math.Clamp((int)MathF.Round(MathF.Max(v0, v1) * decoded.Height), y0 + 1, decoded.Height);
        return Crop(decoded, x0, y0, x1 - x0, y1 - y0);
    }

    public T? GetRegion(string? path, int x0, int y0, int width, int height)
    {
        if (string.IsNullOrEmpty(path) || Decode(path, keepPixels: true) is not { } decoded) return null;
        int x = Math.Clamp(x0, 0, decoded.Width);
        int y = Math.Clamp(y0, 0, decoded.Height);
        return Crop(decoded, x, y, Math.Min(width, decoded.Width - x), Math.Min(height, decoded.Height - y));
    }

    private T? Crop(DdsImage decoded, int x, int y, int w, int h)
    {
        if (w <= 0 || h <= 0) return null;
        var pixels = new byte[w * h * 4];
        for (int row = 0; row < h; row++)
            Buffer.BlockCopy(decoded.Pixels, ((y + row) * decoded.Width + x) * 4, pixels, row * w * 4, w * 4);
        return _backend.Upload(new RgbaTexture(w, h, pixels, w > 1 && h > 1));
    }

    /// <summary>
    /// Port of RuntimeTexture::GetAtlasBounds: tightens normalized atlas frames
    /// to the alpha-bearing extent across all mip levels, with a 2px guard at
    /// level 0 (used by grass slices to place the authored quad exactly).
    /// </summary>
    public (T? Texture, float[] Bounds) GetAtlas(string? path, float[] regions, byte minAlpha, int padding)
    {
        var bounds = (float[])regions.Clone();
        if (string.IsNullOrEmpty(path)) return (null, bounds);
        DdsImage? decoded = Decode(path, keepPixels: true);
        if (decoded == null) return (null, bounds);
        Pal5Atlas.Measure(decoded, regions, bounds, minAlpha, padding);
        return (GetTexture(path).Texture, bounds);
    }
}
