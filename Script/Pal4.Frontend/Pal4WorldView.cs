using Pal4.Core.Formats;
using Pal4.Core.Game;
using System.Numerics;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp;
using UnrealSharp.RuntimeAssets;
using UnrealSharp.SharpDemo;

namespace ManagedSharpDemo;

/// <summary>Uploads a BSP's material sections and owns their transient UE resources.</summary>
internal sealed class Pal4WorldView(AActor owner) : IDisposable
{
    private readonly Dictionary<(string Name, bool GenerateMips, bool LegacyLakeBlend),
        TextureBinding?> _textures = new();
    private readonly List<UStaticMeshComponent> _meshes = new();
    private readonly List<TStrongObjectPtr<UMaterialInterface>> _pendingMaterials = new();
    private MeshBatch? _batch;
    private int _uploadErrors;
    private readonly List<(UMaterialInstanceDynamic Material, Pal4UvAnimation Animation)> _water = new();
    private readonly List<FlipbookWater> _flipbookWater = new();
    private readonly Dictionary<(string Texture, bool Lake, Pal4UvAnimation? Clip), UMaterialInstanceDynamic>
        _waterMaterials = new();
    private readonly Dictionary<bool, IReadOnlyList<UTexture2D>> _waterFlipbooks = new();
    private readonly List<Action> _uploadSteps = new();
    private readonly List<string> _uploadLabels = new();
    private int _uploadCursor;
    private float _waterElapsed;
    private float _waterTick;
    private int _flipbookStep = -1;

    public bool HasSky { get; private set; }

    /// <summary>Linear scene fog from the block's <c>_fog</c> file.</summary>
    public Pal4FogSettings Fog { get; private set; } = Pal4FogSettings.None;

    /// <summary>Total staged upload items (BSP/background/water sections).</summary>
    public int UploadTotal => _uploadSteps.Count;

    /// <summary>Number of staged upload items already applied.</summary>
    public int UploadDone => _uploadCursor;

    /// <summary>Human-readable item currently being uploaded (loading HUD).</summary>
    public string CurrentTask { get; private set; } = string.Empty;

    public bool UploadComplete => _uploadCursor >= _uploadSteps.Count;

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
        Fog = withWater ? assets.ReadFog() : Pal4FogSettings.None;
        HasSky = false;

        IReadOnlyList<BspDrawSection> sections = assets.BuildSections();
        for (int i = 0; i < sections.Count; i++)
        {
            BspDrawSection section = sections[i];
            // BSP material names are unreliable (SHUI* is tree bark, CHUAN is
            // a wooden pier), so only the explicit <block>_water.dff below is
            // treated as water. Animating BSP names turned tree trunks and
            // wooden structures translucent.
            _uploadSteps.Add(() => UploadMaterialSection(assets, section));
            _uploadLabels.Add($"场景网格 {i + 1}/{sections.Count}");
        }

        EndLayer();
        int bspSteps = _uploadSteps.Count;
        bool skyDisabled = System.Environment.GetEnvironmentVariable("PAL4_DISABLE_SKY") == "1";
        string? clipMode = System.Environment.GetEnvironmentVariable("PAL4_RENDER_CLIP");
        foreach (Pal4Background background in assets.ReadBackgrounds(clipMode))
        {
            // Count the sky before the diagnostic skip so the follow camera
            // stays in its outdoor pose and A/B comparisons keep one framing.
            HasSky |= background.IsSky;
            if (skyDisabled && background.IsSky) continue;
            if (!background.IsSky)
            {
                UnrealSharp.Log.UnrealLogger.Log("Pal4",
                    $"[pal4] vegetation layer '{background.Path}' sections={background.Sections.Count}");
            }
            foreach (BspDrawSection section in background.Sections)
            {
                // The sky dome spans the whole horizon and is fetched from
                // inside; M_Pal4Surface_Sky is unlit and two-sided so it stays
                // visible without a lightmap and is not tinted by scene fog.
                bool sky = background.IsSky;
                _uploadSteps.Add(() => UploadMaterialSection(assets, section, sky));
                _uploadLabels.Add(background.IsSky ? "天空穹顶" : "场景背景");
            }
            EndLayer();
        }

        if (withWater)
        {
            PrepareWaterSteps(assets);
            EndLayer();
        }
        UnrealSharp.Log.UnrealLogger.Log("Pal4",
            $"[pal4] BSP '{assets.Path}' staged {sections.Count} sections, " +
            $"{_uploadSteps.Count - bspSteps} background/water steps");
    }

    /// <summary>Applies at most <paramref name="maxSteps"/> queued upload items.</summary>
    public int StepUpload(int maxSteps)
    {
        int applied = 0;
        while (_uploadCursor < _uploadSteps.Count && applied < maxSteps)
        {
            if (_uploadCursor < _uploadLabels.Count) CurrentTask = _uploadLabels[_uploadCursor];
            // A broken DDS/material must not throw out of the driver tick or
            // strand the cursor on the same step forever: log it, move on.
            try
            {
                _uploadSteps[_uploadCursor]();
            }
            catch (Exception error)
            {
                _uploadErrors++;
                UnrealSharp.Log.UnrealLogger.LogError("Pal4",
                    $"[pal4] world upload step {_uploadCursor} failed: {error}");
            }

            _uploadCursor++;
            applied++;
        }

        return applied;
    }

    /// <summary>Releases the staged closures once the block is fully uploaded.</summary>
    public void FinishUpload()
    {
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
        // Some blocks split still water from moving water: <block>_shui.dff
        // is the lake/pond surface (Q08's lake, Q06Q's lotus pond) and
        // <block>_water.dff holds the animated streams/waterfalls. Rendering
        // only the latter left the main water body missing.
        var sources = new List<(BspDrawSection Section, bool LakeSurface)>();
        if (SafeRead(assets.ReadWaterSections, "water overlay") is { Count: > 0 } waterSections)
        {
            foreach (BspDrawSection section in waterSections)
            {
                sources.Add((section, false));
            }
        }

        bool shuiDisabled = System.Environment.GetEnvironmentVariable("PAL4_DISABLE_SHUI") == "1";
        if (!shuiDisabled &&
            SafeRead(assets.ReadWaterSurfaceSections, "shui surface") is { Count: > 0 } surfaceSections)
        {
            foreach (BspDrawSection section in surfaceSections) sources.Add((section, true));
        }

        if (sources.Count == 0) return;

        var animations = new Dictionary<string, Pal4UvAnimation>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (assets.ReadWaterUva() is { } uva)
            {
                foreach (Pal4UvAnimation animation in UvaFile.Read(uva))
                {
                    animations[animation.Name] = animation;
                }
            }
        }
        catch (Exception error) when (error is InvalidDataException or IOException)
        {
            // A malformed optional UVA file must not abort the whole block.
            UnrealSharp.Log.UnrealLogger.LogError("Pal4",
                $"[pal4] {assets.Path}: water UVA: {error.Message}");
        }

        for (int i = 0; i < sources.Count; i++)
        {
            (BspDrawSection section, bool lakeSurface) = sources[i];
            Pal4UvAnimation? animation = null;
            if (!lakeSurface) animations.TryGetValue(section.Material.Name, out animation);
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
                    bool flipbook = animation == null && IsFlipbookWater(section.Material.Diffuse);
                    // A shared atlas can drive multiple independent UVA clips.
                    var materialKey = (section.Material.Diffuse, lakeSurface, animation);
                    if (!_waterMaterials.TryGetValue(materialKey, out UMaterialInstanceDynamic? material))
                    {
                        material = Pal4SurfaceMaterial.Create(
                            masked: false, diffuse: diffuse.Texture, lightmap: null,
                            lighting: assets.Lighting, translucent: true, twoSidedTranslucency: true);
                        _waterMaterials.Add(materialKey, material);
                        if (animation != null) _water.Add((material, animation));
                        // PAL3 drives w0001 water as a 30-frame flipbook at
                        // 20 fps (PolyModelRenderer.AnimateWaterTextureAsync).
                        // PAL4 ships the same w0001..w0030 sequence; use it
                        // when the section has no authored UVA clip.
                        if (flipbook)
                        {
                            IReadOnlyList<UTexture2D> frames = ReadWaterFlipbook(assets, lakeSurface);
                            if (frames.Count > 1)
                            {
                                _flipbookWater.Add(new FlipbookWater(material, frames));
                                UnrealSharp.Log.UnrealLogger.Log("Pal4",
                                    $"[pal4] water flipbook {section.Material.Diffuse}: {frames.Count} frames @ 20 fps");
                            }
                        }
                    }

                    QueueSection(section, material);
                }
            });
            _uploadLabels.Add($"水面 {i + 1}/{sources.Count}");
        }

        UnrealSharp.Log.UnrealLogger.Log("Pal4",
            $"[pal4] water '{assets.WaterOverlayPath ?? "-"}' + '{assets.WaterSurfacePath ?? "-"}' " +
            $"staged {sources.Count} sections, animations={animations.Count}");

        IReadOnlyList<BspDrawSection>? SafeRead(
            Func<IReadOnlyList<BspDrawSection>?> read, string label)
        {
            try
            {
                return read();
            }
            catch (Exception error) when (error is InvalidDataException or IOException)
            {
                UnrealSharp.Log.UnrealLogger.LogError("Pal4",
                    $"[pal4] {assets.Path}: {label}: {error.Message}");
                return null;
            }
        }
    }

    /// <summary>Advance UVA material parameters at the original 15 Hz.</summary>
    public void Tick(float deltaTime)
    {
        if (_water.Count == 0 && _flipbookWater.Count == 0) return;
        _waterElapsed += deltaTime;
        TickFlipbooks(_waterElapsed);
        _waterTick -= deltaTime;
        if (_waterTick > 0f) return;
        _waterTick = 1f / 15f;
        foreach (var (material, animation) in _water) Pal4SurfaceMaterial.SetUv(material, animation.Sample(_waterElapsed));
    }

    /// <summary>
    /// PAL3's water flow: cycle w0001..w0030 at 20 fps. PAL4 ships the same
    /// 30-frame sequence, so static water surfaces (the `_shui.dff` ponds and
    /// lakes) animate even though their .uva dictionary has no clip.
    /// </summary>
    private void TickFlipbooks(float elapsed)
    {
        int step = (int)(elapsed * 20f);
        if (step == _flipbookStep) return;
        _flipbookStep = step;
        foreach (FlipbookWater flipbook in _flipbookWater)
        {
            UTexture2D texture = flipbook.Frames[step % flipbook.Frames.Count];
            Pal4SurfaceMaterial.SetDiffuse(flipbook.Material, texture);
        }
    }

    /// <summary>
    /// PAL3's flipbook starts at the canonical w0001 texture. Restrict the
    /// fallback to it: W0002..W0030 are frames, not independent surfaces.
    /// </summary>
    private static bool IsFlipbookWater(string name) =>
        name.Equals("W0001", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Loads all available w0001..w0030 frames once per block. Missing frames
    /// are skipped; the original sequence is contiguous on shipped data.
    /// </summary>
    private IReadOnlyList<UTexture2D> ReadWaterFlipbook(Pal4WorldAssets assets, bool legacyLakeBlend)
    {
        if (_waterFlipbooks.TryGetValue(legacyLakeBlend, out IReadOnlyList<UTexture2D>? cached)) return cached;

        var frames = new List<UTexture2D>(30);
        for (int frame = 1; frame <= 30; frame++)
        {
            string texture = $"W{frame:0000}";
            if (ReadTexture(assets, texture,
                generateMips: true, legacyLakeBlend: legacyLakeBlend) is { } binding)
            {
                frames.Add(binding.Texture);
            }
        }

        _waterFlipbooks.Add(legacyLakeBlend, frames);
        return frames;
    }

    private void UploadMaterialSection(Pal4WorldAssets assets, BspDrawSection section, bool sky = false)
    {
        TextureBinding? diffuse = ReadTexture(assets, section.Material.Diffuse);
        TextureBinding? lightmap = sky ? null : ReadTexture(assets, section.Material.Lightmap);
        float insetU = lightmap != null ? 0.5f / lightmap.Width : 0;
        float insetV = lightmap != null ? 0.5f / lightmap.Height : 0;
        UMaterialInterface material = Pal4SurfaceMaterial.Create(diffuse?.UsesAlphaCutout == true,
            diffuse?.Texture, lightmap?.Texture,
            sky ? default : assets.Lighting, translucent: !sky && diffuse?.UsesAlphaBlend == true, sky: sky);
        QueueSection(section, material, insetU, insetV);
    }

    private TextureBinding? ReadTexture(Pal4WorldAssets assets, string name,
        bool generateMips = false, bool legacyLakeBlend = false)
    {
        if (name.Length == 0)
        {
            return null;
        }

        var key = (name.Replace('\\', '/').ToUpperInvariant(), generateMips, legacyLakeBlend);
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
                Pal4DiffuseTexture image = Pal4DiffuseTexture.Upload(bytes, generateMips, legacyLakeBlend);
                result = new TextureBinding(image.Texture, image.Texture.SizeX, image.Texture.SizeY, image.Cutout, image.Translucent);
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

    // Keep the section-by-section texture budget. Once sealed, a batch is
    // submitted only once and never rebuilt when the next material arrives.
    private void QueueSection(BspDrawSection section, UMaterialInterface material, float insetU = 0, float insetV = 0)
    {
        if (_batch != null && (_batch.Sections >= 128 || _batch.Vertices + section.Vertices.Count > 64000))
            Flush();
        _batch ??= new MeshBatch();
        _pendingMaterials.Add(new(material));
        AddSection(_batch, section, material, insetU, insetV);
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
        return $"static={_meshes.Count} slots={slots} uva={_water.Count} flipbooks={_flipbookWater.Count} " +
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

            if (!float.IsFinite(position.LengthSquared()))
                throw new InvalidDataException($"Invalid vertex in {section.Material.Diffuse}");
            if (!float.IsFinite(normal.LengthSquared())) normal = Vector3.UnitY;
            vertices.Add(ToUnreal(position.X, position.Y, position.Z));
            normals.Add(ToUnreal(normal.X, normal.Y, normal.Z));
            // Retail Q03S and Q08 contain isolated NaNs in UV0. Preserve
            // the other coordinate and avoid rejecting an entire mesh batch.
            uv0.Add(new FVector2D(FiniteUv(vertex.Uv0.X), FiniteUv(vertex.Uv0.Y)));
            // Keep UV1 on the atlas edge texels with the shared texture sampler.
            uv1.Add(new FVector2D(Math.Clamp(FiniteUv(vertex.Uv1.X), insetU, 1 - insetU),
                Math.Clamp(FiniteUv(vertex.Uv1.Y), insetV, 1 - insetV)));
        }

        batch.Add(material, vertices, Triangles(section, localTransform), uv0, normals, uv1: uv1);
    }

    internal static float FiniteUv(float value) => float.IsFinite(value) ? value : 0f;

    internal static IList<int> Triangles(BspDrawSection section, Matrix4x4? localTransform)
    {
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

        return indices;
    }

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
        _water.Clear();
        _flipbookWater.Clear();
        _waterMaterials.Clear();
        _waterFlipbooks.Clear();
        _waterElapsed = 0f;
        _waterTick = 0f;
        _flipbookStep = -1;
        foreach (var mesh in _meshes)
            if (mesh.IsValid()) mesh.DestroyComponent(owner);
        _meshes.Clear();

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

    public void Dispose() => Clear();

    private sealed record FlipbookWater(UMaterialInstanceDynamic Material, IReadOnlyList<UTexture2D> Frames);

    private sealed record TextureBinding(UTexture2D Texture, int Width, int Height, bool UsesAlphaCutout, bool UsesAlphaBlend);
}
