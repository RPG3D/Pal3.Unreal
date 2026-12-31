namespace Pal.Rendering;

/// <summary>Order of the rows in the supplied pixel buffer, independent of mesh UVs.</summary>
public enum TextureOrigin { TopLeft, BottomLeft }

/// <summary>One tightly packed level of RGBA8. The caller owns the buffer until
/// Upload returns. Backends must not mutate it or retain it after submission.</summary>
public sealed class RgbaTexture
{
    private readonly ArraySegment<byte> _pixels;
    public int Width { get; }
    public int Height { get; }
    public TextureOrigin Origin { get; }
    public bool Mipmaps { get; }
    public bool Linear { get; }

    public RgbaTexture(int width, int height, byte[] pixels, bool mipmaps,
        TextureOrigin origin = TextureOrigin.TopLeft, bool linear = false)
        : this(width, height, new ArraySegment<byte>(pixels), mipmaps, origin, linear) { }

    public RgbaTexture(int width, int height, ArraySegment<byte> pixels, bool mipmaps,
        TextureOrigin origin = TextureOrigin.TopLeft, bool linear = false)
    {
        if (width <= 0 || height <= 0 || pixels.Count % 4 != 0 || (long)width * height != pixels.Count / 4)
            throw new ArgumentException("Expected one complete RGBA8 image", nameof(pixels));
        if (origin is not (TextureOrigin.TopLeft or TextureOrigin.BottomLeft))
            throw new ArgumentOutOfRangeException(nameof(origin));
        (Width, Height, _pixels, Origin, Mipmaps, Linear) = (width, height, pixels, origin, mipmaps, linear);
    }

    /// <summary>Borrow the original bytes for native APIs that accept arrays.
    /// Only an origin change with more than one row allocates another buffer.</summary>
    public ArraySegment<byte> RowsFor(TextureOrigin target)
    {
        if (target is not (TextureOrigin.TopLeft or TextureOrigin.BottomLeft))
            throw new ArgumentOutOfRangeException(nameof(target));
        if (target == Origin || Height == 1) return _pixels;
        var result = new byte[_pixels.Count];
        int stride = Width * 4;
        for (int row = 0; row < Height; row++)
            Buffer.BlockCopy(_pixels.Array!, _pixels.Offset + row * stride, result, (Height - row - 1) * stride, stride);
        return new ArraySegment<byte>(result);
    }

    public byte[] PixelsFor(TextureOrigin target)
    {
        var rows = RowsFor(target);
        return rows.Count == rows.Array!.Length ? rows.Array : rows.ToArray();
    }
}

/// <summary>Submit on the host's render resource thread. The caller owns
/// the returned native texture and its lifetime.</summary>
public interface IRgbaTextureBackend<out TTexture>
{
    TTexture Upload(RgbaTexture image);
}
