// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Data
{
    using Engine.Core.Abstraction;
    using System;
    using Core.FileSystem;
    using System.IO;
    using Core.DataReader.Cpk;
    using Engine.Logging;
    using System.Collections.Generic;

    internal sealed class TextureProvider(
        ICpkFileSystem fileSystem,
        UeTextureLoaderFactory loaders,
        ITextureFactory factory,
        string directory,
        Dictionary<string, (ITexture2D Texture, bool Alpha)>? cache) : ITextureResourceProvider
    {
        private readonly string _directory = directory.TrimEnd(CpkConstants.DirectorySeparatorChar).ToLowerInvariant()
            + CpkConstants.DirectorySeparatorChar;

        private byte[]? TryRead(string path)
        {
            try { return fileSystem.ReadAllBytes(path); }
            // A missing or unreadable optional DDS can still have a BMP/TGA source.
            catch (Exception) { return null; }
        }

        internal byte[]? ReadLightmapDds(string name) => TryRead(Path.ChangeExtension(GetTexturePath(name), ".dds"));

        public string GetTexturePath(string name) => _directory + name;

        public ITexture2D GetTexture(string name)
        {
            return GetTexture(name, out _);
        }

        public ITexture2D GetTexture(string name, out bool hasAlphaChannel)
            => GetTexture(name, false, out hasAlphaChannel);

        public ITexture2D GetModelTexture(string name, out bool hasAlphaChannel)
            => GetTexture(name, true, out hasAlphaChannel);

        private ITexture2D GetTexture(string name, bool model, out bool hasAlphaChannel)
        {
            // Return if name is invalid
            if (string.IsNullOrEmpty(name) || !name.Contains('.'))
            {
                hasAlphaChannel = false;
                return factory.CreateWhiteTexture();
            }

            string texturePath = GetTexturePath(name);

            // Note: Most texture files used in (.pol, .cvd) files are stored inside Pal3's CPack
            // archives and they are pre-compressed to DXT format (DXT1 & DXT3). So we need to
            // swap the file extension from original texture format (.bmp, .tga etc.) to dds format.
            string ddsTexturePath;
            try
            {
                ddsTexturePath = Path.ChangeExtension(texturePath, ".dds");
            }
            catch (Exception ex)
            {
                EngineLogger.LogWarning($"Failed to change path extension for texture: {texturePath}, ex: {ex}");
                hasAlphaChannel = false;
                return factory.CreateWhiteTexture();
            }

            // Model DDS uploads lack UI alpha bounds. Cache by the resolved resource
            // so .bmp and .tga aliases share one DDS, without leaking this into UI.
            string key = model ? "model:" + ddsTexturePath : ddsTexturePath;
            bool originalIsDds = texturePath.Equals(ddsTexturePath, StringComparison.OrdinalIgnoreCase);
            if (cache != null && (cache.TryGetValue(key, out var hit) ||
                (!originalIsDds && cache.TryGetValue(texturePath, out hit))))
            {
                hasAlphaChannel = hit.Alpha;
                return hit.Texture;
            }

            byte[]? data = TryRead(ddsTexturePath);
            string extension = ".dds";
            if (data == null && !originalIsDds)
            {
                key = texturePath;
                extension = Path.GetExtension(name);
                data = TryRead(texturePath);
            }
            hasAlphaChannel = false;
            if (data == null)
            {
                EngineLogger.LogWarning($"Texture not found: {texturePath}");
                return null;
            }
            ITexture2D? texture = null;
            if (model && extension == ".dds")
                texture = Pal3Texture.TryUploadModelDds(data, out hasAlphaChannel);
            if (texture == null)
            {
                var loader = loaders.GetTextureLoader(extension);
                loader.Load(data, out hasAlphaChannel);
                texture = loader.ToTexture();
            }
            if (texture != null) cache?.TryAdd(key, (texture, hasAlphaChannel));
            return texture;
        }
    }
}
