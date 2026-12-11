namespace Pal5.Core.Formats
{
    using System;
    using System.IO;
    using Pal4.Core.Formats;

    /// <summary>
    /// Minimal TGA decoder for PAL5 UI overlay masks (32-bit truecolor,
    /// uncompressed or RLE). The UI ships most full-screen masks as .tga while
    /// the rest of the textures are .dds.
    /// </summary>
    public static class Pal5Tga
    {
        public static DdsImage Read(byte[] raw)
        {
            if (raw.Length < 18) throw new InvalidDataException("PAL5 TGA too small");
            int idLength = raw[0];
            int colorMap = raw[1];
            int imageType = raw[2];
            int width = raw[12] | (raw[13] << 8);
            int height = raw[14] | (raw[15] << 8);
            int depth = raw[16];
            int descriptor = raw[17];
            if (colorMap != 0 || imageType is not (2 or 10) || depth is not (24 or 32) || width <= 0 || height <= 0)
                throw new InvalidDataException($"Unsupported PAL5 TGA (type {imageType}, {depth}bpp)");

            int offset = 18 + idLength;
            int bytesPerPixel = depth / 8;
            int pixelCount = width * height;
            byte[] rgba = new byte[pixelCount * 4];
            int topOrigin = descriptor & 0x20;

            if (imageType == 2)
            {
                if (offset + pixelCount * bytesPerPixel > raw.Length)
                    throw new InvalidDataException("PAL5 TGA pixel data is truncated");
                for (int i = 0; i < pixelCount; i++)
                {
                    int src = offset + i * bytesPerPixel;
                    int dst = i * 4;
                    rgba[dst] = raw[src + 2];
                    rgba[dst + 1] = raw[src + 1];
                    rgba[dst + 2] = raw[src];
                    rgba[dst + 3] = bytesPerPixel == 4 ? raw[src + 3] : (byte)255;
                }
            }
            else
            {
                int written = 0;
                while (written < pixelCount)
                {
                    if (offset >= raw.Length) throw new InvalidDataException("PAL5 TGA RLE is truncated");
                    int packet = raw[offset++];
                    int count = (packet & 0x7f) + 1;
                    if ((packet & 0x80) != 0)
                    {
                        if (offset + bytesPerPixel > raw.Length) throw new InvalidDataException("PAL5 TGA RLE pixel is truncated");
                        for (int i = 0; i < count && written < pixelCount; i++, written++)
                        {
                            int dst = written * 4;
                            rgba[dst] = raw[offset + 2];
                            rgba[dst + 1] = raw[offset + 1];
                            rgba[dst + 2] = raw[offset];
                            rgba[dst + 3] = bytesPerPixel == 4 ? raw[offset + 3] : (byte)255;
                        }

                        offset += bytesPerPixel;
                    }
                    else
                    {
                        for (int i = 0; i < count && written < pixelCount; i++, written++)
                        {
                            if (offset + bytesPerPixel > raw.Length) throw new InvalidDataException("PAL5 TGA RLE data is truncated");
                            int dst = written * 4;
                            rgba[dst] = raw[offset + 2];
                            rgba[dst + 1] = raw[offset + 1];
                            rgba[dst + 2] = raw[offset];
                            rgba[dst + 3] = bytesPerPixel == 4 ? raw[offset + 3] : (byte)255;
                            offset += bytesPerPixel;
                        }
                    }
                }
            }

            if (topOrigin == 0)
            {
                int stride = width * 4;
                var flipped = new byte[rgba.Length];
                for (int row = 0; row < height; row++)
                {
                    Array.Copy(rgba, row * stride, flipped, (height - 1 - row) * stride, stride);
                }

                rgba = flipped;
            }

            return new DdsImage(width, height, rgba, false);
        }
    }
}
