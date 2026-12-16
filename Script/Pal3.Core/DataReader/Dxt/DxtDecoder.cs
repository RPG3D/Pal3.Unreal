// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Core.DataReader.Dxt
{
    using System.IO;
    using System;
    using Utilities;

    public sealed class DxtPixelFormat
    {
        public int Size;
        public int Flags;
        public string Format;
        public int RGBBitCount;
        public int RBitMask;
        public int GBitMask;
        public int BBitMask;
        public int ABitMask;

        public static DxtPixelFormat ReadFormat(BinaryReader reader)
        {
            return new DxtPixelFormat
            {
                Size = reader.ReadInt32(),
                Flags = reader.ReadInt32(),
                Format = new string(reader.ReadChars(4)),
                RGBBitCount = reader.ReadInt32(),
                RBitMask = reader.ReadInt32(),
                GBitMask = reader.ReadInt32(),
                BBitMask = reader.ReadInt32(),
                ABitMask = reader.ReadInt32()
            };
        }
    }

    public sealed class DxtHeader
    {
        public int Size;
        public int Flags;
        public int Height;
        public int Width;
        public int PitchOrLinearSize;
        public int Depth;
        public int MipMapCount;
        public byte[] ReservedBytes; // 44 bytes
        public DxtPixelFormat DxtPixelFormat;
        public int Caps1;
        public int Caps2;
        public int Caps3;
        public int Caps4;
        public int Reserved;

        public static DxtHeader ReadHeader(BinaryReader reader)
        {
            return new DxtHeader
            {
                Size = reader.ReadInt32(),
                Flags = reader.ReadInt32(),
                Height = reader.ReadInt32(),
                Width = reader.ReadInt32(),
                PitchOrLinearSize = reader.ReadInt32(),
                Depth = reader.ReadInt32(),
                MipMapCount = reader.ReadInt32(),
                ReservedBytes = reader.ReadBytes(44),
                DxtPixelFormat = DxtPixelFormat.ReadFormat(reader),
                Caps1 = reader.ReadInt32(),
                Caps2 = reader.ReadInt32(),
                Caps3 = reader.ReadInt32(),
                Caps4 = reader.ReadInt32(),
                Reserved = reader.ReadInt32(),
            };
        }
    }

	/// <summary>
	/// Decode DXT1 image data and convert it to RGBA32(RGB888).
	/// </summary>
	public static class Dxt1Decoder
	{
		// 4 chars header label
		// 30 integers + 4 chars format info
		// Total of: 4 + 30 x 4 + 4 = 128
		private const int DDS_FILE_HEADER_SIZE = 128;

		public static byte[] ToRgba32(byte[] data, int width, int height)
		{
			byte[] buffer = new byte[width * height * 4];
			ToRgba32(data, width, height, buffer);
			return buffer;
		}

		public static unsafe void ToRgba32(byte[] data, int width, int height, byte[] buffer)
		{
			if (buffer == null || buffer.Length < width * height * 4)
			{
				throw new ArgumentException("buffer is null or too small");
			}

			fixed (byte* srcStart = &data[DDS_FILE_HEADER_SIZE], dstStart = buffer)
			{
				byte* src = srcStart;
				byte* dst = dstStart;

				for (int j = 0; j < (height + 3) / 4; j++)
				{
					for (int i = 0; i < (width + 3) / 4; i++)
					{
						DecodeDxt1Block(i, j, width, height, src, dst);
						src += 8; // 2 + 2 + 4
					}
				}
			}
		}

		private static unsafe void DecodeDxt1Block(int x, int y, int width, int height, byte* src, byte* dst)
		{
			ushort color0 = *(ushort*)src;
			ushort color1 = *(ushort*)(src + 2);

			CoreUtility.Rgb565ToRgb888(color0, out var r0, out var g0, out var b0);
			CoreUtility.Rgb565ToRgb888(color1, out var r1, out var g1, out var b1);

			uint lookupTable = *(uint*)(src + 4);

			for (int blockY = 0; blockY < 4; blockY++)
			{
				for (int blockX = 0; blockX < 4; blockX++)
				{
					byte r = 0, g = 0, b = 0, a = 255;
					uint index = (lookupTable >> 2 * (4 * blockY + blockX)) & 0x03;

					if (color0 > color1)
					{
						switch (index)
						{
							case 0:
								r = r0; g = g0; b = b0;
								break;
							case 1:
								r = r1; g = g1; b = b1;
								break;
							case 2:
								r = (byte) ((2 * r0 + r1) / 3);
								g = (byte) ((2 * g0 + g1) / 3);
								b = (byte) ((2 * b0 + b1) / 3);
								break;
							case 3:
								r = (byte) ((r0 + 2 * r1) / 3);
								g = (byte) ((g0 + 2 * g1) / 3);
								b = (byte) ((b0 + 2 * b1) / 3);
								break;
						}
					}
					else
					{
						switch (index)
						{
							case 0:
								r = r0; g = g0; b = b0;
								break;
							case 1:
								r = r1; g = g1; b = b1;
								break;
							case 2:
								r = (byte) ((r0 + r1) / 2);
								g = (byte) ((g0 + g1) / 2);
								b = (byte) ((b0 + b1) / 2);
								break;
							case 3:
								r = 0;
								g = 0;
								b = 0;
								a = 0;
								break;
						}
					}

					int px = (x << 2) + blockX;
					int py = (y << 2) + blockY;
					if ((px < width) && (py < height))
					{
						int offset = ((py * width) + px) << 2;
						*(dst + offset) = r;
						*(dst + offset + 1) = g;
						*(dst + offset + 2) = b;
						*(dst + offset + 3) = a;
					}
				}
			}
		}
	}

	/// <summary>
	/// Decode DXT3 image data and convert it to RGBA32(RGB888).
	/// </summary>
	public static class Dxt3Decoder
	{
		// 4 chars header label
		// 30 integers + 4 chars format info
		// Total of: 4 + 30 x 4 + 4 = 128
		private const int DDS_FILE_HEADER_SIZE = 128;

		public static byte[] ToRgba32(byte[] data, int width, int height)
		{
			byte[] buffer = new byte[width * height * 4];
			ToRgba32(data, width, height, buffer);
			return buffer;
		}

		public static unsafe void ToRgba32(byte[] data, int width, int height, byte[] buffer)
		{
			if (buffer == null || buffer.Length < width * height * 4)
			{
				throw new ArgumentException("buffer is null or too small");
			}

			fixed (byte* srcStart = &data[DDS_FILE_HEADER_SIZE], dstStart = buffer)
			{
				byte* src = srcStart;
				byte* dst = dstStart;

				for (int j = 0; j < (height + 3) / 4; j++)
				{
					for (int i = 0; i < (width + 3) / 4; i++)
					{
						DecodeDxt3Block(i, j, width, height, src, dst);
						src += 16; // 8 + 2 + 2 + 4
					}
				}
			}
		}

		private static unsafe void DecodeDxt3Block(int x, int y, int width, int height, byte* src, byte* dst)
		{
			ushort color0 = *(ushort*)(src + 8);
			ushort color1 = *(ushort*)(src + 10);

			CoreUtility.Rgb565ToRgb888(color0, out byte r0, out byte g0, out byte b0);
			CoreUtility.Rgb565ToRgb888(color1, out byte r1, out byte g1, out byte b1);

			uint lookupTable = *(uint*)(src + 12);

			int alphaIndex = 0;
			for (int blockY = 0; blockY < 4; blockY++)
			{
				for (int blockX = 0; blockX < 4; blockX++)
				{
					byte r = 0, g = 0, b = 0, a = 0;

					uint index = (lookupTable >> 2 * (4 * blockY + blockX)) & 0x03;

					if (alphaIndex % 2 == 0)
					{
						a = (byte) ((*(src + alphaIndex / 2) & 0x0F) | ((*(src + alphaIndex / 2) & 0x0F) << 4));
					}
					else
					{
						a = (byte) ((*(src + (alphaIndex-1) / 2) & 0xF0) | ((*(src + (alphaIndex-1) / 2) & 0xF0) << 4));
					}

					alphaIndex++;

					switch (index)
					{
						case 0:
							r = r0; g = g0; b = b0;
							break;
						case 1:
							r = r1; g = g1; b = b1;
							break;
						case 2:
							r = (byte) ((2 * r0 + r1) / 3);
							g = (byte) ((2 * g0 + g1) / 3);
							b = (byte) ((2 * b0 + b1) / 3);
							break;
						case 3:
							r = (byte) ((r0 + 2 * r1) / 3);
							g = (byte) ((g0 + 2 * g1) / 3);
							b = (byte) ((b0 + 2 * b1) / 3);
							break;
					}

					int px = (x << 2) + blockX;
					int py = (y << 2) + blockY;

					if (px < width && py < height)
					{
						int offset = ((py * width) + px) << 2;
						*(dst + offset) = r;
						*(dst + offset + 1) = g;
						*(dst + offset + 2) = b;
						*(dst + offset + 3) = a;
					}
				}
			}
		}
	}
}
