// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Core.DataReader.Tga
{
    using System;

    public static class TgaDecoder
    {
        private const int TGA_FILE_HEADER_SIZE = 18;

        public static byte[] Decode24BitDataToRgba32(byte[] data,
            int width,
            int height)
        {
            byte[] buffer = new byte[width * height * 4];
            Decode24BitDataToRgba32(data, width, height, buffer);
            return buffer;
        }

        public static unsafe void Decode24BitDataToRgba32(byte[] data,
            int width,
            int height,
            byte[] buffer)
        {
            if (buffer == null || buffer.Length < width * height * 4)
            {
                throw new ArgumentException("buffer is null or too small");
            }

            fixed (byte* srcStart = &data[TGA_FILE_HEADER_SIZE], dstStart = buffer)
            {
                byte* src = srcStart, dst = dstStart;
                for (int i = 0; i < width * height; i++, src += 3, dst += 4)
                {
                    *dst = *(src + 2);
                    *(dst + 1) = *(src + 1);
                    *(dst + 2) = *src;
                    *(dst + 3) = 0; // 24-bit don't have alpha
                }
            }
        }

        public static byte[] Decode32BitDataToRgba32(byte[] data,
            int width,
            int height,
            out bool hasAlphaChannel)
        {
            byte[] buffer = new byte[width * height * 4];
            Decode32BitDataToRgba32(data, width, height, buffer, out hasAlphaChannel);
            return buffer;
        }

        public static unsafe void Decode32BitDataToRgba32(byte[] data,
            int width,
            int height,
            byte[] buffer,
            out bool hasAlphaChannel)
        {
            if (buffer == null || buffer.Length < width * height * 4)
            {
                throw new ArgumentException("buffer is null or too small");
            }

            hasAlphaChannel = false;
            fixed (byte* srcStart = &data[TGA_FILE_HEADER_SIZE], dstStart = buffer)
            {
                byte firstAlpha = *(srcStart + 3);
                byte* src = srcStart, dst = dstStart;
                for (var i = 0; i < width * height; i++, src += 4, dst += 4)
                {
                    *dst = *(src + 2);
                    *(dst + 1) = *(src + 1);
                    *(dst + 2) = *src;

                    byte alpha = *(src + 3);
                    *(dst + 3) = alpha;

                    if (alpha != firstAlpha) hasAlphaChannel = true;
                }
            }
        }

        /// <summary>
        /// Full TGA decode shared by views: skips id/color-map data, supports
        /// uncompressed/RLE 24/32-bit pixels and returns top-left RGBA32.
        /// </summary>
        public static bool TryDecodeRgba32TopLeft(byte[] bytes, out int width, out int height, out byte[] rgba)
        {
            width = height = 0;
            rgba = null;
            if (bytes == null || bytes.Length < 18) return false;
            int idLength = bytes[0];
            int colorMapType = bytes[1];
            int imageType = bytes[2];
            int colorMapLength = bytes[5] | (bytes[6] << 8);
            int colorMapEntryBits = bytes[7];
            width = bytes[12] | (bytes[13] << 8);
            height = bytes[14] | (bytes[15] << 8);
            int bpp = bytes[16];
            int descriptor = bytes[17];
            if (width <= 0 || height <= 0 || width * height > 4096 * 4096) return false;
            if (!((imageType == 2 || imageType == 3) || (imageType == 10 || imageType == 11))) return false;
            if (bpp != 24 && bpp != 32) return false;
            int offset = 18 + idLength;
            if (colorMapType == 1)
            {
                if (colorMapEntryBits != 24 && colorMapEntryBits != 32) return false;
                offset += colorMapLength * (colorMapEntryBits / 8);
            }
            int bytesPerPixel = bpp / 8;
            int pixelCount = width * height;
            byte[] raw = new byte[pixelCount * bytesPerPixel];
            bool rle = imageType == 10 || imageType == 11;
            int src = offset;
            if (!rle)
            {
                if (src + raw.Length > bytes.Length) return false;
                Buffer.BlockCopy(bytes, src, raw, 0, raw.Length);
            }
            else
            {
                int dst = 0;
                while (dst < raw.Length)
                {
                    if (src >= bytes.Length) return false;
                    int packet = bytes[src++];
                    int count = (packet & 0x7F) + 1;
                    if ((packet & 0x80) != 0)
                    {
                        if (src + bytesPerPixel > bytes.Length) return false;
                        for (int i = 0; i < count && dst < raw.Length; i++)
                        {
                            Buffer.BlockCopy(bytes, src, raw, dst, bytesPerPixel);
                            dst += bytesPerPixel;
                        }
                        src += bytesPerPixel;
                    }
                    else
                    {
                        int length = count * bytesPerPixel;
                        if (src + length > bytes.Length) return false;
                        int copy = Math.Min(length, raw.Length - dst);
                        Buffer.BlockCopy(bytes, src, raw, dst, copy);
                        src += length;
                        dst += copy;
                    }
                }
            }
            rgba = new byte[pixelCount * 4];
            bool topOrigin = (descriptor & 0x20) != 0;
            for (int y = 0; y < height; y++)
            {
                int dstRow = y * width;
                int srcRow = topOrigin ? y : height - 1 - y;
                for (int x = 0; x < width; x++)
                {
                    int s = (srcRow * width + x) * bytesPerPixel;
                    int d = (dstRow + x) * 4;
                    rgba[d] = raw[s + 2];
                    rgba[d + 1] = raw[s + 1];
                    rgba[d + 2] = raw[s];
                    rgba[d + 3] = bytesPerPixel == 4 ? raw[s + 3] : (byte)255;
                }
            }
            return true;
        }
    }
}