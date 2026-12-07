using Pal4.Core.Formats;
using UnrealSharp.Engine;
using UnrealSharp.SharpDemo;

namespace ManagedSharpDemo;

internal readonly record struct Pal4DiffuseTexture(UTexture2D Texture, bool Cutout)
{
    public static Pal4DiffuseTexture Upload(byte[] bytes, bool generateMips = false) =>
        Upload(bytes, 1f, 1f, 1f, 1f, generateMips);

    /// <summary>
    /// Decodes a DDS and optionally tints its RGB / scales its alpha before
    /// upload. PAL4's water textures are white; the waterfall uses a cool
    /// tint and reduced opacity so it reads as water. Non-DDS images are
    /// imported as-is (the tint arguments only apply to DDS data).
    /// </summary>
    public static Pal4DiffuseTexture Upload(byte[] bytes, float tintR, float tintG, float tintB,
        float opacity, bool generateMips = false)
    {
        if (bytes.AsSpan().StartsWith("DDS "u8))
        {
            DdsImage image = DdsReader.Read(bytes);
            if (tintR != 1f || tintG != 1f || tintB != 1f || opacity != 1f)
            {
                for (int i = 0; i + 3 < image.Pixels.Length; i += 4)
                {
                    image.Pixels[i] = (byte)Math.Clamp(image.Pixels[i] * tintR, 0f, 255f);
                    image.Pixels[i + 1] = (byte)Math.Clamp(image.Pixels[i + 1] * tintG, 0f, 255f);
                    image.Pixels[i + 2] = (byte)Math.Clamp(image.Pixels[i + 2] * tintB, 0f, 255f);
                    image.Pixels[i + 3] = (byte)Math.Clamp(image.Pixels[i + 3] * opacity, 0f, 255f);
                }
            }

            UTexture2D texture = (generateMips
                ? UPal3AssetHelper.CreateMippedTextureFromRgba(image.Width, image.Height, image.Pixels)
                : UPal3AssetHelper.CreateTextureFromRgba(image.Width, image.Height, image.Pixels))
                ?? throw new InvalidDataException("Cannot upload PAL4 DDS texture");
            return new Pal4DiffuseTexture(texture, image.UsesAlphaCutout);
        }

        UTexture2D imported = RenderingLibrary.ImportBufferAsTexture2D(bytes) ??
            throw new InvalidDataException("Cannot import PAL4 image");
        return new Pal4DiffuseTexture(imported, Cutout: true);
    }

    public UMaterialInterface CreateMaterial() => Pal4SurfaceMaterial.Create(Cutout, Texture);
}
