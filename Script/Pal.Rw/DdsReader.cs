namespace Pal4.Core.Formats
{
    using System;
    using System.Buffers.Binary;
    using System.IO;
    using System.Numerics;
    using System.Text;

    public sealed record DdsImage(int Width, int Height, byte[] Pixels, bool UsesAlphaCutout)
    {
        /// <summary>Infers blending for surfaces dominated by continuous opacity.</summary>
        public bool UsesAlphaBlend
        {
            get
            {
                int partial = 0;
                for (int i = 3; i < Pixels.Length; i += 4)
                {
                    byte alpha = Pixels[i];
                    // Clear texels often mark foliage silhouettes or unused atlas space.
                    if (alpha == 0) return false;
                    if (alpha < 255) partial++;
                }

                int texelCount = Pixels.Length / 4;
                return partial > texelCount / 2;
            }
        }
    }

    /// <summary>
    /// Decodes the first mip of a legacy DDS 2D texture into RGBA8. PAL4 ships
    /// mostly DXT5, with DXT3 in UI/effect/prop archives and a few uncompressed
    /// 24/32-bit images.
    /// </summary>
    public static class DdsReader
    {
        private const int HeaderSize = 128;
        private const uint FlagsFourCc = 0x4;
        private const uint FlagsRgb = 0x40;

        public static DdsImage Read(ReadOnlySpan<byte> data)
        {
            if (data.Length < HeaderSize || !data[..4].SequenceEqual("DDS "u8) ||
                ReadU32(data, 4) != 124 || ReadU32(data, 76) != 32)
            {
                throw new InvalidDataException("Expected a legacy DDS 2D texture");
            }

            uint caps2 = ReadU32(data, 112);
            if ((caps2 & (0x200u | 0x200000u)) != 0)
            {
                throw new InvalidDataException("Cubemap/volume DDS textures are not supported");
            }

            uint width = ReadU32(data, 16);
            uint height = ReadU32(data, 12);
            if (width == 0 || height == 0 || (long)width * height > Array.MaxLength / 4)
            {
                throw new InvalidDataException("Invalid DDS dimensions");
            }

            uint pixelFlags = ReadU32(data, 80);
            // Reject truncated payloads before allocating the RGBA buffer:
            // dimensions are file-controlled and otherwise could reserve
            // gigabytes only to fail the per-block checks afterwards.
            ValidatePayload(data, width, height, pixelFlags);
            byte[] pixels = new byte[(int)((long)width * height * 4)];
            bool usesAlphaCutout;
            if ((pixelFlags & FlagsFourCc) != 0)
            {
                string fourCc = Encoding.ASCII.GetString(data.Slice(84, 4));
                usesAlphaCutout = fourCc switch
                {
                    "DXT1" => DecodeBc1(data, (int)width, (int)height, pixels),
                    "DXT3" => DecodeBc2(data, (int)width, (int)height, pixels),
                    "DXT5" => DecodeBc3(data, (int)width, (int)height, pixels),
                    _ => throw new InvalidDataException($"Unsupported DDS format '{fourCc}'"),
                };
            }
            else if ((pixelFlags & FlagsRgb) != 0)
            {
                usesAlphaCutout = DecodeRgb(data, (int)width, (int)height, pixels);
            }
            else
            {
                throw new InvalidDataException("Unsupported DDS pixel format");
            }

            return new DdsImage((int)width, (int)height, pixels, usesAlphaCutout);
        }

        private static void ValidatePayload(ReadOnlySpan<byte> data, uint width, uint height,
            uint pixelFlags)
        {
            long required;
            if ((pixelFlags & FlagsFourCc) != 0)
            {
                string fourCc = Encoding.ASCII.GetString(data.Slice(84, 4));
                int blockBytes = fourCc switch
                {
                    "DXT1" => 8,
                    "DXT2" or "DXT3" or "DXT4" or "DXT5" => 16,
                    _ => throw new InvalidDataException($"Unsupported DDS format '{fourCc}'"),
                };
                long blocksWide = ((long)width + 3) / 4;
                long blocksHigh = ((long)height + 3) / 4;
                required = blocksWide * blocksHigh * blockBytes;
            }
            else if ((pixelFlags & FlagsRgb) != 0)
            {
                uint bitsPerPixel = ReadU32(data, 88);
                if (bitsPerPixel is not (24u or 32u))
                {
                    throw new InvalidDataException($"Unsupported DDS RGB bit count {bitsPerPixel}");
                }

                long rowBytes = (long)width * (bitsPerPixel / 8);
                long pitch = ReadU32(data, 20);
                if (pitch < rowBytes) pitch = rowBytes;
                required = pitch * height;
            }
            else
            {
                throw new InvalidDataException("Unsupported DDS pixel format");
            }

            if (required < 0 || (long)HeaderSize + required > data.Length)
            {
                throw new InvalidDataException("Truncated DDS mip");
            }
        }

        private static bool DecodeBc1(ReadOnlySpan<byte> data, int width, int height, byte[] pixels)
        {
            int blocksWide = (width + 3) / 4;
            int blocksHigh = (height + 3) / 4;
            if ((long)blocksWide * blocksHigh * 8 > data.Length - HeaderSize)
            {
                throw new InvalidDataException("Truncated DDS DXT1 mip");
            }

            bool cutout = false;
            Span<byte> colors = stackalloc byte[16];
            int offset = HeaderSize;
            for (int blockY = 0; blockY < blocksHigh; blockY++)
            {
                for (int blockX = 0; blockX < blocksWide; blockX++)
                {
                    bool transparentIndex = DecodeColorPalette(data.Slice(offset, 8), colors, forceFourColor: false);
                    uint bits = ReadU32(data, offset + 4);
                    cutout |= BlitColorBlock(colors, bits, pixels, width, height, blockX * 4, blockY * 4,
                        transparentIndex ? (byte)0 : (byte)255);
                    offset += 8;
                }
            }

            return cutout;
        }

        private static bool DecodeBc2(ReadOnlySpan<byte> data, int width, int height, byte[] pixels)
        {
            int blocksWide = (width + 3) / 4;
            int blocksHigh = (height + 3) / 4;
            if ((long)blocksWide * blocksHigh * 16 > data.Length - HeaderSize)
            {
                throw new InvalidDataException("Truncated DDS DXT3 mip");
            }

            bool cutout = false;
            Span<byte> colors = stackalloc byte[16];
            int offset = HeaderSize;
            for (int blockY = 0; blockY < blocksHigh; blockY++)
            {
                for (int blockX = 0; blockX < blocksWide; blockX++)
                {
                    // 16 4-bit alpha values, low nibble first.
                    ulong alphas = BinaryPrimitives.ReadUInt64LittleEndian(data[offset..]);
                    DecodeColorPalette(data.Slice(offset + 8, 8), colors, forceFourColor: true);
                    uint bits = ReadU32(data, offset + 12);

                    int blockWidth = Math.Min(4, width - blockX * 4);
                    int blockHeight = Math.Min(4, height - blockY * 4);
                    for (int row = 0; row < blockHeight; row++)
                    {
                        int dest = ((blockY * 4 + row) * width + blockX * 4) * 4;
                        for (int column = 0; column < blockWidth; column++)
                        {
                            int index = row * 4 + column;
                            int color = (int)((bits >> (2 * index)) & 3) * 4;
                            byte alpha = (byte)(((alphas >> (4 * index)) & 0xF) * 17);
                            pixels[dest++] = colors[color];
                            pixels[dest++] = colors[color + 1];
                            pixels[dest++] = colors[color + 2];
                            pixels[dest++] = alpha;
                            cutout |= alpha < 128;
                        }
                    }

                    offset += 16;
                }
            }

            return cutout;
        }

        private static bool DecodeBc3(ReadOnlySpan<byte> data, int width, int height, byte[] pixels)
        {
            int blocksWide = (width + 3) / 4;
            int blocksHigh = (height + 3) / 4;
            if ((long)blocksWide * blocksHigh * 16 > data.Length - HeaderSize)
            {
                throw new InvalidDataException("Truncated DDS DXT5 mip");
            }

            bool cutout = false;
            Span<byte> alphas = stackalloc byte[8];
            Span<byte> colors = stackalloc byte[16];
            int offset = HeaderSize;
            for (int blockY = 0; blockY < blocksHigh; blockY++)
            {
                for (int blockX = 0; blockX < blocksWide; blockX++)
                {
                    int a0 = data[offset];
                    int a1 = data[offset + 1];
                    alphas[0] = data[offset];
                    alphas[1] = data[offset + 1];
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

                    DecodeColorPalette(data.Slice(offset + 8, 8), colors, forceFourColor: true);
                    ulong alphaBits = BinaryPrimitives.ReadUInt64LittleEndian(data[offset..]) >> 16;
                    uint colorBits = ReadU32(data, offset + 12);

                    int blockWidth = Math.Min(4, width - blockX * 4);
                    int blockHeight = Math.Min(4, height - blockY * 4);
                    for (int row = 0; row < blockHeight; row++)
                    {
                        int dest = ((blockY * 4 + row) * width + blockX * 4) * 4;
                        for (int column = 0; column < blockWidth; column++)
                        {
                            int index = row * 4 + column;
                            int color = (int)((colorBits >> (2 * index)) & 3) * 4;
                            byte alpha = alphas[(int)((alphaBits >> (3 * index)) & 7)];
                            pixels[dest++] = colors[color];
                            pixels[dest++] = colors[color + 1];
                            pixels[dest++] = colors[color + 2];
                            pixels[dest++] = alpha;
                            cutout |= alpha < 128;
                        }
                    }

                    offset += 16;
                }
            }

            return cutout;
        }

        /// <summary>
        /// Fills four RGBA palette entries. Returns true when the palette's
        /// fourth entry is transparent black (DXT1 3-color mode).
        /// </summary>
        private static bool DecodeColorPalette(ReadOnlySpan<byte> block, Span<byte> colors, bool forceFourColor)
        {
            ushort c0 = BinaryPrimitives.ReadUInt16LittleEndian(block);
            ushort c1 = BinaryPrimitives.ReadUInt16LittleEndian(block[2..]);
            Unpack565(c0, colors);
            Unpack565(c1, colors[4..]);
            colors[3] = 255;
            colors[7] = 255;

            bool fourColor = forceFourColor || c0 > c1;
            if (fourColor)
            {
                for (int i = 0; i < 3; i++)
                {
                    colors[8 + i] = (byte)((2 * colors[i] + colors[4 + i]) / 3);
                    colors[12 + i] = (byte)((colors[i] + 2 * colors[4 + i]) / 3);
                }

                colors[11] = 255;
                colors[15] = 255;
                return false;
            }

            for (int i = 0; i < 3; i++)
            {
                colors[8 + i] = (byte)((colors[i] + colors[4 + i]) / 2);
            }

            colors[11] = 255;
            colors[12] = 0;
            colors[13] = 0;
            colors[14] = 0;
            colors[15] = 0;
            return true;
        }

        private static bool BlitColorBlock(Span<byte> colors, uint bits, byte[] pixels, int width, int height,
            int x, int y, byte defaultAlpha)
        {
            bool cutout = false;
            int blockWidth = Math.Min(4, width - x);
            int blockHeight = Math.Min(4, height - y);
            for (int row = 0; row < blockHeight; row++)
            {
                int dest = ((y + row) * width + x) * 4;
                for (int column = 0; column < blockWidth; column++)
                {
                    int index = (int)((bits >> (2 * (row * 4 + column))) & 3);
                    int color = index * 4;
                    byte alpha = index == 3 && defaultAlpha == 0 ? (byte)0 : (byte)255;
                    pixels[dest++] = colors[color];
                    pixels[dest++] = colors[color + 1];
                    pixels[dest++] = colors[color + 2];
                    pixels[dest++] = alpha;
                    cutout |= alpha < 128;
                }
            }

            return cutout;
        }

        private static bool DecodeRgb(ReadOnlySpan<byte> data, int width, int height, byte[] pixels)
        {
            uint bitsPerPixel = ReadU32(data, 88);
            if (bitsPerPixel is not (24u or 32u))
            {
                throw new InvalidDataException($"Unsupported DDS RGB bit count {bitsPerPixel}");
            }

            uint redMask = ReadU32(data, 92);
            uint greenMask = ReadU32(data, 96);
            uint blueMask = ReadU32(data, 100);
            uint alphaMask = ReadU32(data, 104);
            int bytesPerPixel = (int)bitsPerPixel / 8;
            int rowBytes = width * bytesPerPixel;
            int pitch = (int)ReadU32(data, 20);
            if (pitch < rowBytes) pitch = rowBytes;
            if ((long)HeaderSize + (long)pitch * height > data.Length)
            {
                throw new InvalidDataException("Truncated DDS RGB mip");
            }

            bool cutout = false;
            for (int y = 0; y < height; y++)
            {
                int source = HeaderSize + y * pitch;
                int dest = y * width * 4;
                for (int x = 0; x < width; x++)
                {
                    uint value = bytesPerPixel == 4
                        ? BinaryPrimitives.ReadUInt32LittleEndian(data[source..])
                        : (uint)(data[source] | (data[source + 1] << 8) | (data[source + 2] << 16));
                    byte alpha = alphaMask == 0 ? (byte)255 : ExtractChannel(value, alphaMask);
                    pixels[dest++] = ExtractChannel(value, redMask);
                    pixels[dest++] = ExtractChannel(value, greenMask);
                    pixels[dest++] = ExtractChannel(value, blueMask);
                    pixels[dest++] = alpha;
                    cutout |= alpha < 128;
                    source += bytesPerPixel;
                }
            }

            return cutout;
        }

        private static byte ExtractChannel(uint value, uint mask)
        {
            if (mask == 0) return 0;
            int shift = BitOperations.TrailingZeroCount(mask);
            uint max = mask >> shift;
            return (byte)(((value & mask) >> shift) * 255 / max);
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
