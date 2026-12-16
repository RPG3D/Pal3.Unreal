using Pal4.Core.Formats;
using Pal4.Core.Game;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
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
    private UStaticMeshComponent? _mesh;
    private readonly List<(UMaterialInstanceDynamic Material, Pal4UvAnimation Animation)> _clips = new();
    public bool Valid => _mesh != null && Pal4WorldView.ValidMesh(_mesh);
    private readonly List<UTexture2D> _textures = new();
    private float _elapsed;

    private Pal4MenuOverlay(AActor owner) => _owner = owner;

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

        var overlay = new Pal4MenuOverlay(owner);
        try
        {
            var batch = new MeshBatch();
            foreach (var section in sections)
            {
                var texture = overlay.UploadTexture(assets, section.Material.Diffuse);
                var material = Pal4SurfaceMaterial.Create(false, texture, translucent: true, twoSidedTranslucency: true);
                Pal4WorldView.AddSection(batch, section, material);
                if (animations.TryGetValue(section.Material.Name, out var animation))
                    overlay._clips.Add((material, animation));
            }
            overlay._mesh = Pal4WorldView.Attach(owner, batch.Build());
        }
        catch
        {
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
        _elapsed += deltaTime;
        foreach (var (material, animation) in _clips)
            Pal4SurfaceMaterial.SetUv(material, animation.Sample(_elapsed));
    }

    public void Dispose()
    {
        if (_mesh != null && _mesh.IsValid()) _mesh.DestroyComponent(_owner);
        _mesh = null;
        _clips.Clear();
        foreach (UTexture2D texture in _textures)
        {
            UPal3AssetHelper.ReleaseTransientAsset(texture);
        }

        if (_textures.Count > 0) UPal3AssetHelper.RequestTransientAssetCollection();
        _textures.Clear();
    }
}
