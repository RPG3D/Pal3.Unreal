namespace ManagedSharpDemo;

using Pal4.Core.Formats;
using Pal5.Core.Formats;
using Pal5.Core.Game;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;

internal readonly record struct Pal5TextureInfo(UTexture2D? Texture, bool Cutout, bool Translucent);

/// <summary>Shared DDS uploads and dynamic materials for PAL5 scene/actor views.</summary>
internal sealed class Pal5TextureCache(Pal5DdsBatch scene) : IDisposable
{
    private readonly Pal5DdsBatch _textures = new(scene);
    private readonly Dictionary<(string ModelPath, string Texture, string Variant), UMaterialInterface> _materials = new();
    public int Count => _textures.Count;
    public int Compressed => _textures.Compressed;

    private static string? ActorPath(Pal5GameData data, string modelPath, string name)
    {
        using var measure = Pal5LoadProfile.Measure("Pal5.Load.ActorPath", name);
        return data.ResolveTexturePath(modelPath, name);
    }

    public bool Prepare(Pal5GameData data, string modelPath, string name)
    {
        var path = ActorPath(data, modelPath, name);
        _textures.Prefetch(data, path);
        return _textures.Ready(path);
    }

    public UMaterialInterface Material(Pal5GameData data, string modelPath, DffMaterial material, string? forceVariant = null)
    {
        string variant = forceVariant ?? "surface";
        var key = (modelPath, material.TextureName + "|" + material.AlphaTextureName, variant);
        // A managed wrapper does not keep its UE material alive after the last
        // mesh using it disappears. Recreate the MID if native GC ran meanwhile.
        if (_materials.TryGetValue(key, out UMaterialInterface? cached) && cached.IsValid()) return cached;

        Pal5TextureInfo info = material.TextureName.Length > 0
            ? _textures.Get(data, ActorPath(data, modelPath, material.TextureName))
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
        _textures.Dispose();
        _materials.Clear();
    }
}
