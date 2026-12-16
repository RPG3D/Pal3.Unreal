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

        private ITexture2D Load(string path, string extension, out bool hasAlphaChannel)
        {
            var loader = loaders.GetTextureLoader(extension);
            byte[] data;
            try { data = fileSystem.ReadAllBytes(path); }
            catch (Exception)
            {
                hasAlphaChannel = false;
                return null;
            }

            loader.Load(data, out hasAlphaChannel);
            var texture = loader.ToTexture();
            if (texture != null) cache?.TryAdd(path, (texture, hasAlphaChannel));
            return texture;
        }

        public string GetTexturePath(string name) => _directory + name;

        public ITexture2D GetTexture(string name)
        {
            return GetTexture(name, out _);
        }

        public ITexture2D GetTexture(string name, out bool hasAlphaChannel)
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
            string ddsTexturePath = null;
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

            if (cache != null && (cache.TryGetValue(ddsTexturePath, out var hit) || cache.TryGetValue(texturePath, out hit)))
            {
                hasAlphaChannel = hit.Alpha;
                return hit.Texture;
            }

            var texture = Load(ddsTexturePath, ".dds", out hasAlphaChannel)
                ?? Load(texturePath, Path.GetExtension(name), out hasAlphaChannel);
            if (texture == null) EngineLogger.LogWarning($"Texture not found: {texturePath}");
            return texture;
        }
    }
}
