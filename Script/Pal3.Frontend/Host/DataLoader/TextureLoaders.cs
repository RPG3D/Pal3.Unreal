// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Engine.DataLoader
{
    using System;
    using System.Buffers;
    using Core.Abstraction;
    using Pal3.Core.DataReader.Bmp;
    using System.IO;
    using Pal3.Core.DataReader.Dxt;
    using Pal3.Core.DataReader.Tga;

    /// <summary>
    /// .bmp file loader and Texture2D converter.
    /// </summary>
    public sealed class BmpTextureLoader : ITextureLoader
    {
        private readonly ITextureFactory _textureFactory;
        private BmpFile _image;

        public BmpTextureLoader(ITextureFactory textureFactory)
        {
            _textureFactory = textureFactory;
        }

        public void Load(byte[] data, out bool hasAlphaChannel)
        {
            if (_image != null) throw new Exception("BMP texture already loaded");

            hasAlphaChannel = false;
            _image = new BmpFileReader().Read(data);
        }

        // Flip image if height is negative
        private void FlipImage()
        {
            if (_image.Info.Height > 0) return;

            int width = _image.Info.AbsWidth;
            int height = _image.Info.AbsHeight;

            for (int y = 0; y < height / 2; y++)
            {
                for(int x = 0, o1 = y * width, o2 = (height - y - 1) * width; x < width; x++, o1++, o2++)
                {
                    (_image.ImageData[o1], _image.ImageData[o2]) = (_image.ImageData[o2], _image.ImageData[o1]);
                }
            }

            _image.Info.Height = height;
        }

        public ITexture2D ToTexture()
        {
            if (_image == null) return null;

            if (_image.Info.Height < 0)
            {
                FlipImage();
            }

            byte[] rawRgbaDataBuffer = ArrayPool<byte>.Shared.Rent(_image.ImageData.Length * 4);

            try
            {
                for (int i = 0; i < _image.ImageData.Length; i++)
                {
                    rawRgbaDataBuffer[i * 4 + 0] = _image.ImageData[i].B;
                    rawRgbaDataBuffer[i * 4 + 1] = _image.ImageData[i].G;
                    rawRgbaDataBuffer[i * 4 + 2] = _image.ImageData[i].R;
                    rawRgbaDataBuffer[i * 4 + 3] = _image.ImageData[i].A;
                }

                // Use the buffer instead of a new array
                return _textureFactory.CreateTexture(_image.Info.AbsWidth, _image.Info.AbsHeight, rawRgbaDataBuffer);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rawRgbaDataBuffer);
                _image = null;
            }
        }
    }

	/// <summary>
	/// .dds file loader and Texture2D converter.
	/// </summary>
	public sealed class DxtTextureLoader : ITextureLoader
	{
		private readonly ITextureFactory _textureFactory;

		private int _width;
		private int _height;
		private byte[] _rawRgbaDataBuffer;

		public DxtTextureLoader(ITextureFactory textureFactory)
		{
			_textureFactory = textureFactory;
		}

		public void Load(byte[] data, out bool hasAlphaChannel)
		{
			if (_rawRgbaDataBuffer != null) throw new Exception("DXT texture already loaded");

			using MemoryStream stream = new(data);
			using BinaryReader headerReader = new(stream);

			if (new string(headerReader.ReadChars(4)) != "DDS ")
			{
				throw new InvalidDataException("Not a valid DXT file");
			}

			DxtHeader header = DxtHeader.ReadHeader(headerReader);

			_width = header.Width;
			_height = header.Height;

			_rawRgbaDataBuffer = ArrayPool<byte>.Shared.Rent(_width * _height * 4);

			switch (header.DxtPixelFormat.Format)
			{
				case "DXT1":
					hasAlphaChannel = false;
					Dxt1Decoder.ToRgba32(data, _width, _height, _rawRgbaDataBuffer);
					break;
				case "DXT3":
					hasAlphaChannel = true;
					Dxt3Decoder.ToRgba32(data, _width, _height, _rawRgbaDataBuffer);
					break;
				case "DXT5":
					throw new NotImplementedException("DXT5 decoder not implemented");
				default:
					throw new Exception($"DXT Texture format: {header.DxtPixelFormat.Format} is not supported");
			}
		}

		public ITexture2D ToTexture()
		{
			if (_rawRgbaDataBuffer == null) return null;

			try
			{
				return _textureFactory.CreateTexture(_width, _height, _rawRgbaDataBuffer);
			}
			finally
			{
				ArrayPool<byte>.Shared.Return(_rawRgbaDataBuffer);
				_rawRgbaDataBuffer = null;
			}
		}
	}

    /// <summary>
    /// .tga file loader and Texture2D converter.
    /// </summary>
    public sealed class TgaTextureLoader : ITextureLoader
    {
        private readonly ITextureFactory _textureFactory;

        private short _width;
        private short _height;
        private byte[] _rawRgbaDataBuffer;

        public TgaTextureLoader(ITextureFactory textureFactory)
        {
            _textureFactory = textureFactory;
        }

        public unsafe void Load(byte[] data, out bool hasAlphaChannel)
        {
            if (_rawRgbaDataBuffer != null) throw new Exception("TGA texture already loaded");

            byte bitDepth;

            fixed (byte* p = &data[12])
            {
                _width = *(short*)p;
                _height = *(short*)(p + 2);
                bitDepth = *(p + 4);
            }

            _rawRgbaDataBuffer = ArrayPool<byte>.Shared.Rent(_width * _height * 4);

            switch (bitDepth)
            {
                case 24:
                    hasAlphaChannel = false;
                    TgaDecoder.Decode24BitDataToRgba32(
                        data, _width, _height, _rawRgbaDataBuffer);
                    break;
                case 32:
                    TgaDecoder.Decode32BitDataToRgba32(
                        data, _width, _height, _rawRgbaDataBuffer, out hasAlphaChannel);
                    break;
                default:
                    throw new Exception("TGA texture had non 32/24 bit depth");
            }
        }

        public ITexture2D ToTexture()
        {
            if (_rawRgbaDataBuffer == null) return null;

            try
            {
                return _textureFactory.CreateTexture(_width, _height, _rawRgbaDataBuffer);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(_rawRgbaDataBuffer);
                _rawRgbaDataBuffer = null;
            }
        }
    }
}
