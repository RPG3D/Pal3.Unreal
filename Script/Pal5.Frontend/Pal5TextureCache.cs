namespace ManagedSharpDemo;

using Pal4.Core.Formats;
using Pal5.Core.Formats;
using Pal5.Core.Game;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;

internal readonly record struct Pal5TextureInfo(UTexture2D? Texture, bool Cutout, bool Translucent);

/// <summary>Shared DDS uploads and dynamic materials for PAL5 scene/actor views.</summary>
internal sealed class Pal5TextureCache(Pal5DdsBatch scene, Pal5Scene map) : IDisposable
{
    private readonly Pal5DdsBatch _textures = new(scene);
    private readonly Dictionary<(string Path, string Texture, string Mask, string Variant, uint Color, Pal5DffSurface Surface), UMaterialInterface> _materials = new();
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

    public UMaterialInterface Material(Pal5GameData data, string modelPath, Pal5ActorSection section, bool edge = false)
    {
        DffMaterial material = section.Material;
        var surface = section.Surface;
        string variant = surface.UseSkinShader ? (edge ? "actorEdge" : "actor") : "surface";
        var key = (modelPath, material.TextureName, material.AlphaTextureName, variant, material.Color, surface);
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

        // Sample raw DDS bytes via the same compressed texture cache. The
        // actor shader reverses the colour sampler's sRGB conversion.
        var normal = surface.NormalMap is { } name
            ? _textures.Get(data, ActorPath(data, modelPath, name)).Texture : null;
        var result = Pal5SurfaceMaterial.Create(variant, info.Texture, normal);
        if (surface.UseSkinShader)
            Pal5SurfaceMaterial.ApplySkinLighting(result, map, material.Color, surface, normal != null);
        _materials[key] = result;
        return result;
    }

    /// <summary>Per-component scene effect material with independent tint and UV scroll.</summary>
    public UMaterialInstanceDynamic? CreateEffectMaterial(Pal5GameData data, string modelPath,
        Pal5ActorSection section, bool additive)
    {
        DffMaterial material = section.Material;
        string textureName = material.TextureName.Length > 0
            ? material.TextureName : material.AlphaTextureName;
        if (textureName.Length == 0) return null;
        Pal5TextureInfo info = _textures.Get(data, ActorPath(data, modelPath, textureName));
        if (info.Texture == null) return null;
        return Pal5SurfaceMaterial.Create(additive ? "effect" : "effectAlpha", info.Texture);
    }

    public void Dispose()
    {
        _textures.Dispose();
        _materials.Clear();
    }
}
