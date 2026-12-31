using Pal.Rendering;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeAssets;

namespace ManagedPalUnreal.Rendering;

public sealed class UnrealTextureBackend : IRgbaTextureBackend<UTexture2D?>
{
    public static readonly UnrealTextureBackend Instance = new();

    public UTexture2D? Upload(RgbaTexture image) =>
        URuntimeTextureLibrary.CreateRgbaTexture(image.Width, image.Height,
            image.RowsFor(TextureOrigin.TopLeft), image.Mipmaps, image.Linear);

    public static void Release(UTexture2D texture) => URuntimeTextureLibrary.ReleaseTexture(texture);
    public static void RequestCollection() => URuntimeTextureLibrary.RequestAssetCollection();
}
