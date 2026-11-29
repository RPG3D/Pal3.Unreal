using Pal4.Core.Formats;
using UnrealSharp.Engine;
using UnrealSharp.SharpDemo;

namespace ManagedSharpDemo;

internal readonly record struct Pal4DiffuseTexture(UTexture2D Texture, bool Cutout)
{
    public static Pal4DiffuseTexture Upload(byte[] bytes)
    {
        if (bytes.AsSpan().StartsWith("DDS "u8))
        {
            DdsBc3Image image = DdsBc3Reader.Read(bytes);
            UTexture2D texture = UPal3AssetHelper.CreateTextureFromRgba(image.Width, image.Height, image.Pixels) ??
                throw new InvalidDataException("Cannot upload PAL4 DDS texture");
            return new Pal4DiffuseTexture(texture, image.UsesAlphaCutout);
        }

        UTexture2D imported = RenderingLibrary.ImportBufferAsTexture2D(bytes) ??
            throw new InvalidDataException("Cannot import PAL4 image");
        return new Pal4DiffuseTexture(imported, Cutout: true);
    }

    public UMaterialInterface CreateMaterial() => Pal4SurfaceMaterial.Create(Cutout, Texture);
}
