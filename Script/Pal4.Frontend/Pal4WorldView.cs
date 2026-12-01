using Pal4.Core.Game;
using System.Numerics;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.ProceduralMeshComponent;
using UnrealSharp.SharpDemo;

namespace ManagedSharpDemo;

/// <summary>Uploads a BSP's material sections and owns their transient UE resources.</summary>
internal sealed class Pal4WorldView(AActor owner) : IDisposable
{
    private readonly Dictionary<(string Name, bool IsLightmap), TextureBinding?> _textures = new();
    private UProceduralMeshComponent? _mesh;

    public bool HasSky { get; private set; }

    public void Upload(Pal4WorldAssets assets)
    {
        _mesh ??= owner.AddComponentByClass<UProceduralMeshComponent>(false, new FTransform());
        IReadOnlyList<BspDrawSection> sections = assets.BuildSections();
        for (int i = 0; i < sections.Count; i++)
        {
            UploadMaterialSection(assets, sections[i], i);
        }

        UnrealSharp.Log.UnrealLogger.Log("Pal4", $"[pal4] BSP '{assets.Path}' uploaded {sections.Count} sections");
        int index = sections.Count;
        foreach (Pal4Background background in assets.ReadBackgrounds())
        {
            foreach (BspDrawSection section in background.Sections)
            {
                // The sky dome is authored for an inside view; the opaque
                // material culls its backfaces and leaves black holes. The
                // translucent material is two-sided and the sky textures are
                // fully opaque, so it renders the dome without sorting issues.
                UploadMaterialSection(assets, section, index++, translucent: background.IsSky);
            }

            HasSky |= background.IsSky;
            UnrealSharp.Log.UnrealLogger.Log("Pal4",
                $"[pal4] background '{background.Path}' uploaded {background.Sections.Count} sections");
        }
    }

    private void UploadMaterialSection(Pal4WorldAssets assets, BspDrawSection section, int index,
        bool translucent = false)
    {
        TextureBinding? diffuse = ReadTexture(assets, section.Material.Diffuse, isLightmap: false);
        TextureBinding? lightmap = ReadTexture(assets, section.Material.Lightmap, isLightmap: true);
        float insetU = lightmap != null ? 0.5f / lightmap.Width : 0;
        float insetV = lightmap != null ? 0.5f / lightmap.Height : 0;
        UploadSection(_mesh!, section, index, insetU, insetV);
        if (diffuse == null && lightmap == null)
        {
            return;
        }

        UMaterialInterface material = Pal4SurfaceMaterial.Create(diffuse?.UsesAlphaCutout == true,
            diffuse?.Texture, lightmap?.Texture, assets.Lighting, translucent);
        _mesh!.SetMaterial(index, material);
    }

    private TextureBinding? ReadTexture(Pal4WorldAssets assets, string name, bool isLightmap)
    {
        if (name.Length == 0)
        {
            return null;
        }

        var key = (name, isLightmap);
        if (_textures.TryGetValue(key, out TextureBinding? cached))
        {
            return cached;
        }

        TextureBinding? result = null;
        try
        {
            byte[]? bytes = assets.ReadTextureData(name);
            if (bytes != null)
            {
                Pal4DiffuseTexture image = Pal4DiffuseTexture.Upload(bytes);
                result = new TextureBinding(image.Texture, image.Texture.SizeX, image.Texture.SizeY, image.Cutout);
            }
        }
        catch (Exception error) when (error is InvalidDataException or IOException)
        {
            UnrealSharp.Log.UnrealLogger.LogError("Pal4", $"[pal4] {assets.Path}: {name}: {error.Message}");
        }

        _textures.Add(key, result);
        if (result == null)
        {
            UnrealSharp.Log.UnrealLogger.Log("Pal4", $"[pal4] {assets.Path}: texture {name} unavailable");
        }

        return result;
    }

    internal static void UploadSection(UProceduralMeshComponent mesh, BspDrawSection section, int index,
        float insetU = 0, float insetV = 0, Matrix4x4? localTransform = null)
    {
        var vertices = new List<FVector>(section.Vertices.Count);
        var normals = new List<FVector>(vertices.Capacity);
        var uv0 = new List<FVector2D>(vertices.Capacity);
        var uv1 = new List<FVector2D>(vertices.Capacity);
        foreach (BspDrawVertex vertex in section.Vertices)
        {
            var position = new Vector3(vertex.Position.X, vertex.Position.Y, vertex.Position.Z);
            var normal = new Vector3(vertex.Normal.X, vertex.Normal.Y, vertex.Normal.Z);
            if (localTransform is { } transform)
            {
                position = Vector3.Transform(position, transform);
                normal = Vector3.TransformNormal(normal, transform);
                if (normal.LengthSquared() > 0)
                {
                    normal = Vector3.Normalize(normal);
                }
            }

            vertices.Add(ToUnreal(position.X, position.Y, position.Z));
            normals.Add(ToUnreal(normal.X, normal.Y, normal.Z));
            uv0.Add(new FVector2D(vertex.Uv0.X, vertex.Uv0.Y));
            // Keep UV1 on the atlas edge texels with the shared texture sampler.
            uv1.Add(new FVector2D(Math.Clamp(vertex.Uv1.X, insetU, 1 - insetU),
                Math.Clamp(vertex.Uv1.Y, insetV, 1 - insetV)));
        }

        // The PAL4-to-UE reflection converts the source winding. A local
        // reflection cancels that flip and needs a triangle-order correction.
        IList<int> indices = section.Indices;
        if (localTransform is { } local && local.GetDeterminant() < 0f)
        {
            var flipped = new List<int>(indices);
            for (int triangle = 0; triangle < flipped.Count; triangle += 3)
            {
                (flipped[triangle + 1], flipped[triangle + 2]) = (flipped[triangle + 2], flipped[triangle + 1]);
            }
            indices = flipped;
        }

        UPal3DebugOverlay.CreateProceduralSection(mesh, index, vertices, indices, normals, uv0, uv1, false);
    }

    // PAL4 is Y-up and faces +Z at zero yaw. Reflect the horizontal axis
    // to preserve the view's right direction in UE's Z-up basis.
    internal static FVector ToUnreal(float x, float y, float z) => new(z, -x, y);

    internal static float ToUnrealYaw(float yaw) => -yaw;

    public void Clear()
    {
        HasSky = false;
        if (_mesh is { } mesh && mesh.IsValid())
        {
            mesh.ClearAllMeshSections();
            mesh.OverrideMaterials = new List<UMaterialInterface>();
        }

        foreach (TextureBinding? binding in _textures.Values)
        {
            if (binding != null)
            {
                UPal3AssetHelper.ReleaseTransientAsset(binding.Texture);
            }
        }

        if (_textures.Count != 0)
        {
            UPal3AssetHelper.RequestTransientAssetCollection();
        }

        _textures.Clear();
    }

    public void Dispose()
    {
        Clear();
        if (_mesh is { } mesh && mesh.IsValid())
        {
            mesh.DestroyComponent(owner);
        }

        _mesh = null;
    }

    private sealed record TextureBinding(UTexture2D Texture, int Width, int Height, bool UsesAlphaCutout);
}
