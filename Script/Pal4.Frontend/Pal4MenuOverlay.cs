using Pal4.Core.Formats;
using Pal4.Core.Game;
using System.Numerics;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.ProceduralMeshComponent;
using UnrealSharp.SharpDemo;

namespace ManagedSharpDemo;

/// <summary>
/// A translucent DFF overlay (water / cloud layers) drawn over the menu BSP.
/// Sections whose DFF material userdata name matches a `.uva` entry animate
/// their UVs as <c>uv * scale + offset</c>.
/// </summary>
internal sealed class Pal4MenuOverlay : IDisposable
{
    private readonly AActor _owner;
    private readonly UProceduralMeshComponent _mesh;
    private readonly List<SectionState> _sections = new();
    private readonly List<UTexture2D> _textures = new();
    private float _elapsed;

    private Pal4MenuOverlay(AActor owner, UProceduralMeshComponent mesh)
    {
        _owner = owner;
        _mesh = mesh;
    }

    public static Pal4MenuOverlay? TryCreate(AActor owner, Pal4WorldAssets assets, string dffPath, string uvaPath)
    {
        IReadOnlyList<BspDrawSection>? sections = assets.ReadDffSections(dffPath);
        if (sections == null || sections.Count == 0)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal4", $"[pal4] menu overlay '{dffPath}' is missing");
            return null;
        }

        byte[]? uvaBytes = assets.ReadEntryBytes(uvaPath);
        var animations = new Dictionary<string, Pal4UvAnimation>(StringComparer.OrdinalIgnoreCase);
        if (uvaBytes != null)
        {
            foreach (Pal4UvAnimation animation in UvaFile.Read(uvaBytes))
            {
                animations[animation.Name] = animation;
            }
        }

        UProceduralMeshComponent mesh = owner.AddComponentByClass<UProceduralMeshComponent>(false, new FTransform());
        mesh.CastShadow = false;
        var overlay = new Pal4MenuOverlay(owner, mesh);
        try
        {
            for (int index = 0; index < sections.Count; index++)
            {
                BspDrawSection section = sections[index];
                Pal4WorldView.UploadSection(mesh, section, index);
                UTexture2D? texture = overlay.UploadTexture(assets, section.Material.Diffuse);
                if (texture != null)
                {
                    UMaterialInterface? material = Pal4SurfaceMaterial.Create(
                        masked: false, diffuse: texture, lightmap: null, lighting: default, translucent: true);
                    if (material != null) mesh.SetMaterial(index, material);
                }

                animations.TryGetValue(section.Material.Name, out Pal4UvAnimation? animation);
                overlay._sections.Add(new SectionState(index, section, animation));
            }
        }
        catch
        {
            // The component was added to the driver actor before the loop; on
            // failure it must not stay visible behind the menu or in-game.
            overlay.Dispose();
            throw;
        }

        UnrealSharp.Log.UnrealLogger.Log(
            "Pal4", $"[pal4] menu overlay '{dffPath}' sections={sections.Count} animations={animations.Count}");
        return overlay;
    }

    private UTexture2D? UploadTexture(Pal4WorldAssets assets, string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        try
        {
            byte[]? bytes = assets.ReadTextureData(name);
            if (bytes == null) return null;
            Pal4DiffuseTexture image = Pal4DiffuseTexture.Upload(bytes);
            _textures.Add(image.Texture);
            return image.Texture;
        }
        catch (Exception error) when (error is InvalidDataException or IOException)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal4", $"[pal4] menu overlay texture '{name}': {error.Message}");
            return null;
        }
    }

    public void Tick(float deltaTime)
    {
        if (_sections.TrueForAll(section => section.Animation == null)) return;
        _elapsed += deltaTime;

        foreach (SectionState state in _sections)
        {
            if (state.Animation is not { } animation) continue;

            Pal4UvKey key = animation.Sample(_elapsed);
            var uv0 = new List<FVector2D>(state.BaseUv.Count);
            foreach (Vector2 uv in state.BaseUv)
            {
                uv0.Add(new FVector2D(
                    uv.X * key.ScaleX + key.OffsetX,
                    uv.Y * key.ScaleY + key.OffsetY));
            }

            _mesh.UpdateMeshSection(state.Index, state.Positions, state.Normals, uv0,
                Array.Empty<FVector2D>(), Array.Empty<FVector2D>(), Array.Empty<FVector2D>(),
                Array.Empty<FLinearColor>(), Array.Empty<FProcMeshTangent>());
        }
    }

    public void Dispose()
    {
        if (_mesh.IsValid()) _mesh.DestroyComponent(_owner);
        foreach (UTexture2D texture in _textures)
        {
            UPal3AssetHelper.ReleaseTransientAsset(texture);
        }

        if (_textures.Count > 0) UPal3AssetHelper.RequestTransientAssetCollection();
        _textures.Clear();
        _sections.Clear();
    }

    private sealed class SectionState
    {
        public SectionState(int index, BspDrawSection section, Pal4UvAnimation? animation)
        {
            Index = index;
            Animation = animation;
            BaseUv = new List<Vector2>(section.Vertices.Count);
            Positions = new List<FVector>(section.Vertices.Count);
            Normals = new List<FVector>(section.Vertices.Count);
            foreach (BspDrawVertex vertex in section.Vertices)
            {
                BaseUv.Add(vertex.Uv0);
                Positions.Add(Pal4WorldView.ToUnreal(vertex.Position.X, vertex.Position.Y, vertex.Position.Z));
                Normals.Add(Pal4WorldView.ToUnreal(vertex.Normal.X, vertex.Normal.Y, vertex.Normal.Z));
            }
        }

        public int Index { get; }
        public Pal4UvAnimation? Animation { get; }
        public List<Vector2> BaseUv { get; }
        public List<FVector> Positions { get; }
        public List<FVector> Normals { get; }
    }
}
