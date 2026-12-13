namespace ManagedSharpDemo;

using Pal4.Core.Formats;
using Pal5.Core.Formats;
using Pal5.Core.Game;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.SharpDemo;

internal readonly record struct Pal5TextureInfo(UTexture2D? Texture, bool Cutout, bool Translucent);

/// <summary>Shared DDS uploads and dynamic materials for PAL5 scene/actor views.</summary>
internal sealed class Pal5TextureCache : IDisposable
{
    private readonly Dictionary<string, Pal5TextureInfo> _textures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string ModelPath, string Texture, string Variant), UMaterialInterface> _materials = new();
    private readonly List<UTexture2D> _owned = new();
    public int Count => _owned.Count;

    public Pal5TextureInfo Get(Pal5GameData data, string modelPath, string textureName)
    {
        var path = data.ResolveTexturePath(modelPath, textureName);
        if (path == null)
        {
            if (textureName.Length > 0)
                UnrealSharp.Log.UnrealLogger.LogWarning("Pal5",
                    $"[pal5] texture missing model='{modelPath}' texture='{textureName}'");
            return default;
        }
        if (_textures.TryGetValue(path, out Pal5TextureInfo cached)) return cached;
        Pal5TextureInfo info = default;
        try
        {
            DdsImage image = DdsReader.Read(data.Vfs.ReadAllBytes(path));
            UTexture2D? texture = UPal3AssetHelper.CreateMippedTextureFromRgba(image.Width, image.Height, image.Pixels);
            if (texture != null) _owned.Add(texture);
            info = new Pal5TextureInfo(texture, image.UsesAlphaCutout, image.UsesAlphaBlend);
        }
        catch (InvalidDataException error)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] texture unreadable '{path}': {error.Message}");
        }

        _textures[path] = info;
        return info;
    }

    public UMaterialInterface Material(Pal5GameData data, string modelPath, DffMaterial material, string? forceVariant = null)
    {
        string variant = forceVariant ?? "surface";
        var key = (modelPath, material.TextureName + "|" + material.AlphaTextureName, variant);
        // A managed wrapper does not keep its UE material alive after the last
        // mesh using it disappears. Recreate the MID if native GC ran meanwhile.
        if (_materials.TryGetValue(key, out UMaterialInterface? cached) && cached.IsValid()) return cached;

        Pal5TextureInfo info = material.TextureName.Length > 0
            ? Get(data, modelPath, material.TextureName)
            : default;
        if (variant == "surface")
        {
            if (material.AlphaTextureName.Length > 0 || info.Cutout) variant = "masked";
            else if (info.Translucent) variant = "translucent";
        }

        UMaterialInterface result = Pal5SurfaceMaterial.Create(variant, info.Texture);
        _materials[key] = result;
        return result;
    }

    public void Dispose()
    {
        foreach (UTexture2D texture in _owned) UPal3AssetHelper.ReleaseTransientAsset(texture);
        _owned.Clear();
        _textures.Clear();
        _materials.Clear();
    }
}
