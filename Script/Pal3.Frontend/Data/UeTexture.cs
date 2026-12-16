using Engine.Core.Abstraction;
using System.Collections;

namespace Pal3.Game.Data
{
    /// <summary>
    /// Wraps a UE texture and retains the alpha metadata used by PAL3.
    /// </summary>
    public sealed class Pal3Texture : ITexture2D
    {
        private readonly float _firstPixelAlpha = 1f;
        private readonly (float Left, float Top, float Right, float Bottom)? _alphaBounds;
        private bool _destroyed;
        public UnrealSharp.Engine.UTexture2D? UeTexture { get; private set; }
        internal TexturePixelRows PixelRows { get; set; }

        public Pal3Texture(int width, int height, byte[] rgba)
        {
            Width = width;
            Height = height;
            long pixels = (long)width * height;
            if (width > 0 && height > 0 && pixels <= rgba.Length / 4)
            {
                // Read alpha metadata before the decoder returns its rented buffer.
                _firstPixelAlpha = rgba[3] / 255f;
                _alphaBounds = FindAlphaBounds(rgba, width, height);
                UeTexture = UnrealSharp.SharpDemo.UPal3AssetHelper.CreateTextureFromRgba(
                    width, height, new ArraySegment<byte>(rgba, 0, (int)pixels * 4));
            }
            Pal3TransientAssets.Track(this, UeTexture);
            if (UeTexture == null && TextureCreateFailures++ < 8)
            {
                global::Pal3.Presentation.Debug.LogWarning($"[Pal3Texture] UE texture failed {width}x{height} "
                    + $"len={rgba?.Length ?? -1} expected={(long)width * height * 4}");
            }
        }

        public static int TextureCreateFailures;

        public int Width { get; }
        public int Height { get; }
        public float FirstPixelAlpha => _destroyed ? 1f : _firstPixelAlpha;
        public object NativeObject => (object?)UeTexture ?? this;
        public bool IsNativeObjectDisposed => _destroyed;

        public void SetWrapMode(WrapMode wrapMode) { }
        /// <summary>
        /// Normalized UV rectangle of the non-transparent pixels (avatar portraits
        /// ship with large transparent padding; the HUD dialogue bar crops to this).
        /// Returns false when no sampled pixel meets the alpha threshold.
        /// </summary>
        public bool TryGetAlphaBounds(out float u0, out float v0, out float u1, out float v1)
        {
            if (!_destroyed && _alphaBounds is { } bounds)
            {
                (u0, v0, u1, v1) = bounds;
                return true;
            }
            (u0, v0, u1, v1) = (0f, 0f, 1f, 1f);
            return false;
        }

        private static (float Left, float Top, float Right, float Bottom)? FindAlphaBounds(
            byte[] rgba, int width, int height)
        {
            int minX = width, minY = height, maxX = -1, maxY = -1;
            int step = System.Math.Max(1, System.Math.Min(width, height) / 128);
            for (int y = 0; y < height; y += step)
            {
                int row = y * width;
                for (int x = 0; x < width; x += step)
                {
                    if (rgba[(row + x) * 4 + 3] <= 8) continue;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
            return maxX < 0 ? null : ((float)minX / width, (float)minY / height,
                (float)(maxX + 1) / width, (float)(maxY + 1) / height);
        }
        public ISprite CreateSprite(float x, float y, float width, float height, float pivotX, float pivotY)
            => new UeSprite(this, new global::Pal3.Presentation.Rect(x, y, width, height),
                new Vector2(pivotX, pivotY));
        public void Destroy()
        {
            _destroyed = true;
            Pal3TransientAssets.Release(UeTexture);
            UeTexture = null;
        }
    }

    public sealed class UeSprite : ISprite
    {
        public ITexture2D Texture { get; }
        public object NativeObject => this;
        public bool IsNativeObjectDisposed => false;
        public global::Pal3.Presentation.Rect TextureRect { get; }
        public Vector2 Pivot { get; }

        public UeSprite(ITexture2D texture, global::Pal3.Presentation.Rect textureRect, Vector2 pivot)
        {
            Texture = texture;
            TextureRect = textureRect;
            Pivot = pivot;
        }

        /// <summary>Normalizes a bottom-origin sprite rectangle to the decoded texture's UV coordinates.</summary>
        public (float Left, float Top, float Right, float Bottom) GetTextureUVs()
            => GetTextureUVs(rowsBottomUp: false);

        internal (float Left, float Top, float Right, float Bottom) GetTextureUVs(bool rowsBottomUp)
        {
            var rect = TextureRect;
            bool flip = !rowsBottomUp;
            return (rect.xMin / Texture.Width, TextureCoordinates.ConvertV(rect.yMax / Texture.Height, flip),
                rect.xMax / Texture.Width, TextureCoordinates.ConvertV(rect.yMin / Texture.Height, flip));
        }

        public void Destroy() { }
    }

    public sealed class UeTextureFactory : ITextureFactory
    {
        public ITexture2D CreateTexture(int width, int height, byte[] rgba32DataBuffer)
            => new Pal3Texture(width, height, rgba32DataBuffer);
        public ITexture2D CreateWhiteTexture() => new Pal3Texture(1, 1, [255, 255, 255, 255]);
    }
}
