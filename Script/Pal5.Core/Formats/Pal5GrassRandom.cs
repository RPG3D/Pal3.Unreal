namespace Pal5.Core.Formats
{
    using System;
    using System.IO;
    using Pal4.Core.Formats;
    using Pal5.Core.Archive;

    /// <summary>
    /// Retail grass scatter table. The original loader
    /// (<c>sub_6D7860</c>) copies the alpha channel of
    /// <c>Texture/shader/randommap.tga</c> into a byte array; its four stores
    /// reuse the same index, so only the last byte of each pixel survives.
    /// The grass generator then reads four consecutive bytes at
    /// <c>4 * terrainVertex</c> as horizontal jitter X/Z, height and yaw.
    /// </summary>
    public sealed class Pal5GrassRandom
    {
        private const string TexturePath = "/Texture/shader/randommap.tga";
        private readonly byte[] _alpha;

        private Pal5GrassRandom(byte[] alpha, int width, int height)
        {
            _alpha = alpha;
            Width = width;
            Height = height;
        }

        public int Width { get; }
        public int Height { get; }

        public static Pal5GrassRandom? Load(Pal5Vfs vfs)
        {
            if (!vfs.Exists(TexturePath)) return null;
            try
            {
                DdsImage image = Pal5Tga.Read(vfs.ReadAllBytes(TexturePath));
                byte[] alpha = new byte[image.Width * image.Height];
                for (int i = 0; i < alpha.Length; i++)
                    alpha[i] = image.Pixels[i * 4 + 3];
                return new Pal5GrassRandom(alpha, image.Width, image.Height);
            }
            catch (InvalidDataException)
            {
                return null;
            }
        }

        public bool TryGet(int vertex, out float jitterX, out float jitterZ, out float height, out float yaw)
        {
            int offset = vertex * 4;
            if (offset < 0 || offset + 3 >= _alpha.Length)
            {
                jitterX = jitterZ = 0.5f;
                height = yaw = 0f;
                return false;
            }
            const float scale = 1f / 255f;
            jitterX = _alpha[offset] * scale;
            jitterZ = _alpha[offset + 1] * scale;
            height = _alpha[offset + 2] * scale;
            yaw = _alpha[offset + 3] * scale;
            return true;
        }
    }
}
