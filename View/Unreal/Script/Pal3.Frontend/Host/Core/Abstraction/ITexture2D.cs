// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Engine.Core.Abstraction
{
    /// <summary>
    /// Specifies how texture coordinates outside the range of 0 to 1 are handled.
    /// </summary>
    public enum WrapMode
    {
        /// <summary>
        /// Tiles the texture, creating a repeating pattern.
        /// </summary>
        Repeat,

        /// <summary>
        /// Clamps the texture to the last pixel at the edge, creating a solid color border.
        /// </summary>
        Clamp,
    }

    /// <summary>
    /// Interface for a 2D texture.
    /// </summary>
    public interface ITexture2D : IManagedObject
    {
        /// <summary>
        /// The width of the texture.
        /// </summary>
        public int Width { get; }

        /// <summary>
        /// The height of the texture.
        /// </summary>
        public int Height { get; }

        /// <summary>
        /// The alpha of the first decoded pixel, or 1 for textures without decoded pixels.
        /// </summary>
        public float FirstPixelAlpha { get; }

        /// <summary>
        /// Sets the wrap mode of the texture.
        /// </summary>
        /// <param name="wrapMode">The wrap mode to set.</param>
        public void SetWrapMode(WrapMode wrapMode);

        /// <summary>
        /// Creates a sprite from the texture.
        /// </summary>
        /// <param name="x">The x-coordinate of the sprite.</param>
        /// <param name="y">The y-coordinate of the sprite.</param>
        /// <param name="width">The width of the sprite.</param>
        /// <param name="height">The height of the sprite.</param>
        /// <param name="pivotX">The x-coordinate of the pivot point.</param>
        /// <param name="pivotY">The y-coordinate of the pivot point.</param>
        /// <returns>The created sprite.</returns>
        public ISprite CreateSprite(
            float x, float y,
            float width, float height,
            float pivotX, float pivotY);
    }

    /// <summary>
    /// Interface for a sprite object.
    /// </summary>
    public interface ISprite : IManagedObject
    {
        /// <summary>
        /// The texture used by the sprite.
        /// </summary>
        public ITexture2D Texture { get; }
    }

    /// <summary>
    /// Interface for a texture factory that creates textures.
    /// </summary>
    public interface ITextureFactory
    {
        /// <summary>
        /// Creates a new texture with the specified width, height, and RGBA data.
        /// </summary>
        /// <param name="width">The width of the texture.</param>
        /// <param name="height">The height of the texture.</param>
        /// <param name="rgba32DataBuffer">The RGBA32 data of the texture to be read from.
        /// Size should be greater than or equal to width * height * 4.</param>
        /// <returns>The created texture.</returns>
        public ITexture2D CreateTexture(int width, int height, byte[] rgba32DataBuffer);

        /// <summary>
        /// Creates a new white texture.
        /// </summary>
        /// <returns>The created texture.</returns>
        public ITexture2D CreateWhiteTexture();
    }

    /// <summary>
    /// Texture loader and ITexture2D creator interface.
    /// The reason we have a separate Load method interface is because
    /// uploading texture to GPU is single threaded (upload texture to VRAM),
    /// while the loading and decoding part can run in parallel and it should
    /// be thread-safe in general. This two-step approach gives caller
    /// more flexibility.
    /// </summary>
    public interface ITextureLoader
    {
        /// <summary>
        /// Load and decode texture data.
        /// </summary>
        /// <param name="data">Raw texture data in byte array</param>
        /// <param name="hasAlphaChannel">True if texture has alpha channel</param>
        public void Load(byte[] data, out bool hasAlphaChannel);

        /// <summary>
        /// Convert loaded data into ITexture2D instance.
        /// </summary>
        /// <returns>ITexture2D instance</returns>
        public ITexture2D ToTexture();
    }

    /// <summary>
    /// Interface for providing texture resources.
    /// </summary>
    public interface ITextureResourceProvider
    {
        /// <summary>
        /// Gets the path of the texture with the specified name.
        /// </summary>
        /// <param name="name">The name of the texture.</param>
        /// <returns>The path of the texture.</returns>
        public string GetTexturePath(string name);

        /// <summary>
        /// Gets the texture with the specified name.
        /// </summary>
        /// <param name="name">The name of the texture.</param>
        /// <returns>The texture.</returns>
        public ITexture2D GetTexture(string name);

        /// <summary>
        /// Gets the texture with the specified name and determines if it has an alpha channel.
        /// </summary>
        /// <param name="name">The name of the texture.</param>
        /// <param name="hasAlphaChannel">Whether or not the texture has an alpha channel.</param>
        /// <returns>The texture.</returns>
        public ITexture2D GetTexture(string name, out bool hasAlphaChannel);

        public ITexture2D GetModelTexture(string name, out bool hasAlphaChannel);
    }
}
