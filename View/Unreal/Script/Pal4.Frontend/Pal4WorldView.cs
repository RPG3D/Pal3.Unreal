using ManagedPalUnreal.Rendering;
using Pal.Rendering;
using Pal4.Rendering;
using Pal4.Core.Formats;
using Pal4.Core.Game;
using System.Numerics;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp;
using UnrealSharp.RuntimeAssets;

namespace ManagedPalUnreal;

/// <summary>Uploads a BSP's material sections and owns their transient UE resources.</summary>
internal sealed class Pal4WorldView(AActor owner) : IDisposable
{
    private readonly TextureCache<TextureBinding?> _textures = new(
        binding => binding != null, binding => UnrealTextureBackend.Release(binding!.Texture));
    private readonly List<UStaticMeshComponent> _meshes = new();
    private readonly List<TStrongObjectPtr<UMaterialInterface>> _pendingMaterials = new();
    private MeshBatch? _batch;
    private int _uploadErrors;
    private readonly MaterialTimeline<UMaterialInstanceDynamic, UTexture2D> _timeline = new(
        (material, key) => Pal4SurfaceMaterial.SetUv(material,
            new Pal4UvKey(key.ScaleX, key.ScaleY, key.OffsetX, key.OffsetY)), Pal4SurfaceMaterial.SetDiffuse);
    private readonly Dictionary<RenderSurface, UMaterialInstanceDynamic> _waterMaterials = new();
    private readonly Dictionary<bool, IReadOnlyList<UTexture2D>> _waterFlipbooks = new();
    private readonly List<Action> _uploadSteps = new();
    private readonly List<string> _uploadLabels = new();
    private RenderUpload? _staticUpload;
    private int _uploadCursor;

    public bool HasSky { get; private set; }

    /// <summary>Linear scene fog from the block's <c>_fog</c> file.</summary>
    public Pal4FogSettings Fog { get; private set; } = Pal4FogSettings.None;

    /// <summary>Total staged upload items (BSP/background/water sections).</summary>
    public int UploadTotal => (_staticUpload?.Total ?? 0) + _uploadSteps.Count;

    /// <summary>Number of staged upload items already applied.</summary>
    public int UploadDone => (_staticUpload?.Done ?? 0) + _uploadCursor;

    /// <summary>Human-readable item currently being uploaded (loading HUD).</summary>
    public string CurrentTask { get; private set; } = string.Empty;

    public bool UploadComplete => UploadDone >= UploadTotal;

    /// <summary>Uploads a whole block synchronously (title/menu backdrops).</summary>
    public void Upload(Pal4WorldAssets assets, bool withWater = true)
    {
        BeginUpload(assets, withWater);
        while (!UploadComplete) StepUpload(int.MaxValue);
        FinishUpload();
    }

    /// <summary>
    /// Prepares a block upload as small steps. The driver applies a few steps
    /// per frame so a large BSP does not stall one frame behind the loading
    /// screen.
    /// </summary>
    public void BeginUpload(Pal4WorldAssets assets, bool withWater = true)
    {
        Clear();
        var world = Pal4StaticWorld.Prepare(assets, withWater,
            message =>
            {
                _uploadErrors++;
                UnrealSharp.Log.UnrealLogger.LogError("Pal4", $"[pal4] {message}");
            },
            hideSky: System.Environment.GetEnvironmentVariable("PAL4_DISABLE_SKY") == "1",
            vegetation: System.Environment.GetEnvironmentVariable("PAL4_RENDER_CLIP"));
        Fog = world.Fog;
        HasSky = world.HasSky;
        // Preserve the one-step flush at each original BSP / DFF boundary.
        _staticUpload = world.Scene.BeginUpload(draw => UploadMaterialSection(assets, draw), Flush);

        if (withWater)
        {
            PrepareWaterSteps(assets);
            EndLayer();
        }
        UnrealSharp.Log.UnrealLogger.Log("Pal4",
            $"[pal4] BSP '{assets.Path}' staged {world.Scene.DrawCount} static sections, " +
            $"{world.Scene.VertexCount} vertices, {world.Scene.TriangleCount} triangles, {_uploadSteps.Count} water steps");
    }

    public int StepUpload(int maxSteps)
    {
        int applied = 0;
        while (!UploadComplete && applied < maxSteps)
        {
            int step = UploadDone;
            // A broken DDS/material must not throw out of the driver tick or
            // strand the cursor on the same step forever: log it, move on.
            try
            {
                if (_staticUpload is { Complete: false } upload)
                {
                    CurrentTask = upload.NextLabel;
                    upload.Step();
                }
                else
                {
                    CurrentTask = _uploadLabels[_uploadCursor];
                    _uploadSteps[_uploadCursor++]();
                }
            }
            catch (Exception error)
            {
                _uploadErrors++;
                UnrealSharp.Log.UnrealLogger.LogError("Pal4",
                    $"[pal4] world upload step {step} failed: {error}");
            }

            applied++;
        }

        return applied;
    }

    /// <summary>Releases the staged closures once the block is fully uploaded.</summary>
    public void FinishUpload()
    {
        _staticUpload?.Dispose();
        _staticUpload = null;
        _uploadSteps.Clear();
        _uploadLabels.Clear();
        _uploadCursor = 0;
        CurrentTask = string.Empty;
    }

    /// <summary>
    /// Stages the block's water overlays as translucent surfaces:
    /// <c>&lt;block&gt;_shui.dff</c> still water (lake/pond) and
    /// <c>&lt;block&gt;_water.dff</c> animated streams/waterfalls. Only UVA
    /// entries matching a section's material user-data name animate. Lakes
    /// use a legacy blend approximation with their authored alpha.
    /// </summary>
    private void PrepareWaterSteps(Pal4WorldAssets assets)
    {
        var sources = Pal4MaterialMotion.Water(assets,
            message => UnrealSharp.Log.UnrealLogger.LogError("Pal4", $"[pal4] {message}"));
        for (int i = 0; i < sources.Count; i++)
        {
            var source = sources[i];
            var section = source.Section;
            bool lakeSurface = source.Lake;
            _uploadSteps.Add(() =>
            {
                // Keep the authored alpha on both layers. Use the lake blend
                // for the `_shui` texture and each of its flipbook frames.
                TextureBinding? diffuse = ReadTexture(assets, section.Material.Diffuse,
                    generateMips: true, legacyLakeBlend: lakeSurface);
                if (diffuse != null)
                {
                    // Sections that differ only by mesh share one material, so
                    // the 20 Hz flipbook parameter update runs once per block
                    // instead of once per section.
                    var materialKey = source.Surface;
                    if (!_waterMaterials.TryGetValue(materialKey, out UMaterialInstanceDynamic? material))
                    {
                        material = Pal4SurfaceMaterial.Create(
                            masked: false, diffuse: diffuse.Texture, lightmap: null,
                            lighting: assets.Lighting, translucent: true, twoSidedTranslucency: true);
                        _waterMaterials.Add(materialKey, material);
                        _timeline.Bind(material, source.Surface.UvAnimation);
                        if (source.Flipbook)
                            _timeline.BindFrames(material, ReadWaterFlipbook(assets, lakeSurface),
                                Pal4MaterialMotion.FramesPerSecond);
                    }

                    QueueSection(new Pal4MeshView(section), material, Vector2.Zero);
                }
            });
            _uploadLabels.Add($"水面 {i + 1}/{sources.Count}");
        }

        UnrealSharp.Log.UnrealLogger.Log("Pal4",
            $"[pal4] water '{assets.WaterOverlayPath ?? "-"}' + '{assets.WaterSurfacePath ?? "-"}' " +
            $"staged {sources.Count} sections");
    }

    public void Tick(float deltaTime) => _timeline.Advance(deltaTime);

    private IReadOnlyList<UTexture2D> ReadWaterFlipbook(Pal4WorldAssets assets, bool legacyLakeBlend)
    {
        if (_waterFlipbooks.TryGetValue(legacyLakeBlend, out IReadOnlyList<UTexture2D>? cached)) return cached;

        var frames = new List<UTexture2D>(30);
        for (int frame = 1; frame <= Pal4MaterialMotion.FrameCount; frame++)
        {
            string texture = Pal4MaterialMotion.FrameName(frame);
            if (ReadTexture(assets, texture,
                generateMips: true, legacyLakeBlend: legacyLakeBlend) is { } binding)
            {
                frames.Add(binding.Texture);
            }
        }

        _waterFlipbooks.Add(legacyLakeBlend, frames);
        return frames;
    }

    private void UploadMaterialSection(Pal4WorldAssets assets, StaticDraw draw)
    {
        var surface = draw.Surface;
        var diffuse = ReadTexture(assets, surface.Diffuse);
        var lightmap = ReadTexture(assets, surface.Lightmap);
        var inset = surface.LightmapInset(lightmap?.Width ?? 0, lightmap?.Height ?? 0);
        var mode = surface.Resolve(diffuse?.UsesAlphaCutout == true, diffuse?.UsesAlphaBlend == true);
        var material = Pal4SurfaceMaterial.Create(mode == SurfaceMode.Cutout, diffuse?.Texture, lightmap?.Texture,
            new BspLightmapSettings(surface.Tint, surface.Brightness),
            translucent: mode == SurfaceMode.Translucent, sky: mode == SurfaceMode.Sky);
        _timeline.Bind(material, surface.UvAnimation);
        QueueSection(new Pal4MeshView(draw.Mesh), material, inset);
    }

    private TextureBinding? ReadTexture(Pal4WorldAssets assets, string name,
        bool generateMips = false, bool legacyLakeBlend = false)
    {
        if (name.Length == 0)
        {
            return null;
        }

        var key = new TextureKey(name.Replace('\\', '/'), generateMips, Variant: legacyLakeBlend ? "lake" : null);
        if (_textures.TryGet(key, out var cached)) return cached;
        var request = _textures.Begin(key);
        TextureBinding? result = null;
        try
        {
            byte[]? bytes = assets.ReadTextureData(name);
            if (bytes != null)
            {
                Pal4DiffuseTexture image = Pal4DiffuseTexture.Upload(bytes, generateMips, legacyLakeBlend);
                result = new TextureBinding(image.Texture, image.Texture.SizeX, image.Texture.SizeY, image.Cutout, image.Translucent);
            }
        }
        catch (Exception error) when (error is InvalidDataException or IOException)
        {
            UnrealSharp.Log.UnrealLogger.LogError("Pal4", $"[pal4] {assets.Path}: {name}: {error.Message}");
        }

        result = request.Publish(result);
        if (result == null)
        {
            UnrealSharp.Log.UnrealLogger.Log("Pal4", $"[pal4] {assets.Path}: texture {name} unavailable");
        }

        return result;
    }

    // Keep the section-by-section texture budget. Once sealed, a batch is
    // submitted only once and never rebuilt when the next material arrives.
    private void QueueSection(Pal4MeshView source, UMaterialInterface material, Vector2 inset)
    {
        if (_batch != null && (_batch.Sections >= 128 || _batch.Vertices + source.VertexCount > 64000))
            Flush();
        _batch ??= new MeshBatch();
        _pendingMaterials.Add(new(material));
        AddMesh(_batch, source, material, inset);
    }

    private void EndLayer()
    {
        if (_uploadSteps.Count == 0 || _uploadSteps[^1] == Flush) return;
        _uploadSteps.Add(Flush);
        _uploadLabels.Add("场景网格");
    }

    private void Flush()
    {
        try
        {
            if (_batch is { Sections: > 0 }) _meshes.Add(Attach(owner, _batch.Build()));
        }
        finally { DiscardBatch(); }
    }

    private void DiscardBatch()
    {
        _batch = null;
        foreach (var material in _pendingMaterials) material.Dispose();
        _pendingMaterials.Clear();
    }

    public string CheckMeshes()
    {
        int invalid = _meshes.Count(m => !ValidMesh(m));
        int slots = _meshes.Where(m => m.IsValid()).Sum(m => m.NumMaterials);
        return $"static={_meshes.Count} slots={slots} uva={_timeline.UvCount} flipbooks={_timeline.SequenceCount} " +
               $"invalid={invalid} errors={_uploadErrors} valid={_meshes.Count > 0 && UploadComplete && _batch == null && invalid == 0 && _uploadErrors == 0}";
    }

    internal static bool ValidMesh(UStaticMeshComponent mesh)
    {
        if (!mesh.IsValid() || mesh.StaticMesh is not { } asset || !asset.IsValid() || mesh.NumMaterials == 0) return false;
        for (int i = 0; i < mesh.NumMaterials; i++)
            if (mesh.GetMaterial(i) is not { } material || !material.IsValid()) return false;
        return true;
    }

    internal static UStaticMeshComponent Attach(AActor owner, UStaticMesh mesh) =>
        URuntimeStaticMeshLibrary.AttachStaticMesh(owner, mesh, new[] { new FTransform() }, false)
        ?? throw new InvalidOperationException("Could not attach PAL4 static mesh");

    internal static void AddSection(MeshBatch batch, BspDrawSection section, UMaterialInterface material,
        float insetU = 0, float insetV = 0, Matrix4x4? localTransform = null) =>
        AddMesh(batch, new Pal4MeshView(section, localTransform), material, new Vector2(insetU, insetV));

    private static void AddMesh(MeshBatch batch, Pal4MeshView source, UMaterialInterface material, Vector2 inset)
    {
        var buffers = UnrealMeshBackend.Prepare(source, inset);
        batch.Add(material, buffers.Positions, source.Indices, buffers.Uv, buffers.Normals, uv1: buffers.Secondary);
    }

    internal static float FiniteUv(float value) => float.IsFinite(value) ? value : 0f;

    internal static IList<int> Triangles(BspDrawSection section, Matrix4x4? localTransform) =>
        new Pal4MeshView(section, localTransform).Indices;

    // PAL4 is Y-up and faces +Z at zero yaw. Reflect the horizontal axis
    // to preserve the view's right direction in UE's Z-up basis.
    internal static FVector ToUnreal(float x, float y, float z) => new(z, -x, y);

    internal static float ToUnrealYaw(float yaw) => -yaw;

    public void Clear()
    {
        HasSky = false;
        Fog = Pal4FogSettings.None;
        FinishUpload();
        DiscardBatch();
        _uploadErrors = 0;
        _timeline.Clear();
        _waterMaterials.Clear();
        _waterFlipbooks.Clear();
        foreach (var mesh in _meshes)
            if (mesh.IsValid()) mesh.DestroyComponent(owner);
        _meshes.Clear();

        bool collect = _textures.Loaded > 0;
        _textures.Clear();
        if (collect) UnrealTextureBackend.RequestCollection();
    }

    public void Dispose() => Clear();


    private sealed record TextureBinding(UTexture2D Texture, int Width, int Height, bool UsesAlphaCutout, bool UsesAlphaBlend);
}
