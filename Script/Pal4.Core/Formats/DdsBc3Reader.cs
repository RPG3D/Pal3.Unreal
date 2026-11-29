namespace Pal4.Core.Formats
{
    using System;
    using System.Buffers.Binary;
    using System.IO;

    public sealed record DdsBc3Image(int Width, int Height, byte[] Pixels, bool UsesAlphaCutout);

    /// <summary>Decodes the first mip of a legacy DDS DXT5/BC3 2D texture into RGBA8.</summary>
    public static class DdsBc3Reader
    {
        private const int HeaderSize = 128;

        public static DdsBc3Image Read(ReadOnlySpan<byte> data)
        {
            if (data.Length < HeaderSize || !data[..4].SequenceEqual("DDS "u8) ||
                ReadU32(data, 4) != 124 || ReadU32(data, 76) != 32 ||
                (ReadU32(data, 80) & 4) == 0 || !data.Slice(84, 4).SequenceEqual("DXT5"u8) ||
                (ReadU32(data, 112) & (0x200 | 0x200000)) != 0)
            {
                throw new InvalidDataException("Expected a legacy DDS DXT5 2D texture");
            }

            uint width = ReadU32(data, 16);
            uint height = ReadU32(data, 12);
            long blocksWide = (width + 3L) / 4;
            long blocksHigh = (height + 3L) / 4;
            long blockCount = blocksWide * blocksHigh;
            if (width == 0 || height == 0 || blockCount > (data.Length - HeaderSize) / 16 ||
                (long)width * height > Array.MaxLength / 4)
            {
                throw new InvalidDataException("Truncated DDS DXT5 mip or invalid dimensions");
            }

            var pixels = new byte[(int)((long)width * height * 4)];
            bool usesAlphaCutout = false;
            int offset = HeaderSize;
            for (int y = 0; y < blocksHigh; y++)
            {
                for (int x = 0; x < blocksWide; x++)
                {
                    usesAlphaCutout |= DecodeBlock(data.Slice(offset, 16), pixels, (int)width, (int)height, x * 4, y * 4);
                    offset += 16;
                }
            }

            return new DdsBc3Image((int)width, (int)height, pixels, usesAlphaCutout);
        }

        private static bool DecodeBlock(ReadOnlySpan<byte> source, Span<byte> pixels, int width, int height, int x, int y)
        {
            Span<byte> alphas = stackalloc byte[8];
            int a0 = source[0];
            int a1 = source[1];
            alphas[0] = source[0];
            alphas[1] = source[1];
            if (a0 > a1)
            {
                for (int i = 1; i <= 6; i++)
                {
                    alphas[i + 1] = (byte)(((7 - i) * a0 + i * a1) / 7);
                }
            }
            else
            {
                for (int i = 1; i <= 4; i++)
                {
                    alphas[i + 1] = (byte)(((5 - i) * a0 + i * a1) / 5);
                }

                alphas[6] = 0;
                alphas[7] = 255;
            }

            Span<byte> colors = stackalloc byte[12];
            Unpack565(BinaryPrimitives.ReadUInt16LittleEndian(source[8..]), colors);
            Unpack565(BinaryPrimitives.ReadUInt16LittleEndian(source[10..]), colors[3..]);
            for (int i = 0; i < 3; i++)
            {
                colors[6 + i] = (byte)((2 * colors[i] + colors[3 + i]) / 3);
                colors[9 + i] = (byte)((colors[i] + 2 * colors[3 + i]) / 3);
            }

            ulong alphaBits = BinaryPrimitives.ReadUInt64LittleEndian(source) >> 16;
            uint colorBits = ReadU32(source, 12);
            bool usesAlphaCutout = false;
            int blockWidth = Math.Min(4, width - x);
            int blockHeight = Math.Min(4, height - y);
            for (int row = 0; row < blockHeight; row++)
            {
                int dest = ((y + row) * width + x) * 4;
                for (int column = 0; column < blockWidth; column++)
                {
                    int i = row * 4 + column;
                    int color = (int)((colorBits >> (2 * i)) & 3) * 3;
                    byte alpha = alphas[(int)((alphaBits >> (3 * i)) & 7)];
                    pixels[dest++] = colors[color];
                    pixels[dest++] = colors[color + 1];
                    pixels[dest++] = colors[color + 2];
                    pixels[dest++] = alpha;
                    usesAlphaCutout |= alpha < 128;
                }
            }

            return usesAlphaCutout;
        }

        private static void Unpack565(ushort packed, Span<byte> dest)
        {
            int r = packed >> 11;
            int g = (packed >> 5) & 63;
            int b = packed & 31;
            dest[0] = (byte)((r << 3) | (r >> 2));
            dest[1] = (byte)((g << 2) | (g >> 4));
            dest[2] = (byte)((b << 3) | (b >> 2));
        }

        private static uint ReadU32(ReadOnlySpan<byte> source, int offset) =>
            BinaryPrimitives.ReadUInt32LittleEndian(source[offset..]);
    }
}
