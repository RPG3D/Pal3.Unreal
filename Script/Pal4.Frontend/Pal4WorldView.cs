using Pal4.Core.Formats;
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
    private readonly Dictionary<(string Name, bool IsLightmap, bool GenerateMips), TextureBinding?> _textures = new();
    private UProceduralMeshComponent? _mesh;
    private UProceduralMeshComponent? _waterMesh;
    private readonly List<AnimatedWater> _water = new();
    private readonly List<FlipbookWater> _flipbookWater = new();
    private readonly Dictionary<string, UMaterialInstanceDynamic> _waterMaterials =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<UTexture2D>> _waterFlipbooks =
        new(StringComparer.OrdinalIgnoreCase);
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
        _uploadSteps.Clear();
        _uploadLabels.Clear();
        _uploadCursor = 0;
        CurrentTask = string.Empty;
        _mesh ??= owner.AddComponentByClass<UProceduralMeshComponent>(false, new FTransform());
        _mesh.CastShadow = false; // Original lightmaps are composed by an unlit material.
        Fog = withWater ? assets.ReadFog() : Pal4FogSettings.None;
        HasSky = false;

        IReadOnlyList<BspDrawSection> sections = assets.BuildSections();
        for (int i = 0; i < sections.Count; i++)
        {
            int index = i;
            BspDrawSection section = sections[i];
            // BSP material names are unreliable (SHUI* is tree bark, CHUAN is
            // a wooden pier), so only the explicit <block>_water.dff below is
            // treated as water. Animating BSP names turned tree trunks and
            // wooden structures translucent.
            _uploadSteps.Add(() => UploadMaterialSection(assets, section, index));
            _uploadLabels.Add($"场景网格 {i + 1}/{sections.Count}");
        }

        int backgroundIndex = sections.Count;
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
                int index = backgroundIndex++;
                // The sky dome spans the whole horizon and is fetched from
                // inside; M_Pal4Surface_Sky is unlit and two-sided so it stays
                // visible without a lightmap and is not tinted by scene fog.
                bool sky = background.IsSky;
                _uploadSteps.Add(() => UploadMaterialSection(assets, section, index,
                    sky: sky));
                _uploadLabels.Add(background.IsSky ? "天空穹顶" : "场景背景");
            }
        }

        if (withWater)
        {
            PrepareWaterSteps(assets);
        }
        UnrealSharp.Log.UnrealLogger.Log("Pal4",
            $"[pal4] BSP '{assets.Path}' staged {sections.Count} sections, " +
            $"{_uploadSteps.Count - sections.Count} background/water steps");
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
    /// entries matching a section's material user-data name animate; the
    /// authored DDS colour/alpha is used unchanged.
    /// </summary>
    private void PrepareWaterSteps(Pal4WorldAssets assets)
    {
        // Some blocks split still water from moving water: <block>_shui.dff
        // is the lake/pond surface (Q08's lake, Q06Q's lotus pond) and
        // <block>_water.dff holds the animated streams/waterfalls. Rendering
        // only the latter left the main water body missing.
        var sources = new List<(BspDrawSection Section, bool Animated)>();
        // Mist belongs to the animated stream/waterfall overlay; a `_shui`
        // lake must not stretch the mist card across the whole map.
        var mistSections = new List<BspDrawSection>();
        if (SafeRead(assets.ReadWaterSections, "water overlay") is { Count: > 0 } waterSections)
        {
            foreach (BspDrawSection section in waterSections)
            {
                sources.Add((section, true));
                mistSections.Add(section);
            }
        }

        bool shuiDisabled = System.Environment.GetEnvironmentVariable("PAL4_DISABLE_SHUI") == "1";
        if (!shuiDisabled &&
            SafeRead(assets.ReadWaterSurfaceSections, "shui surface") is { Count: > 0 } surfaceSections)
        {
            foreach (BspDrawSection section in surfaceSections) sources.Add((section, false));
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

        _waterMesh ??= owner.AddComponentByClass<UProceduralMeshComponent>(false, new FTransform());
        _waterMesh.CastShadow = false;
        for (int i = 0; i < sources.Count; i++)
        {
            int index = i;
            (BspDrawSection section, bool animated) = sources[i];
            Pal4UvAnimation? animation = null;
            if (animated) animations.TryGetValue(section.Material.Name, out animation);
            _uploadSteps.Add(() =>
            {
                UploadSection(_waterMesh!, section, index, 0, 0, null, out SectionGeometry geometry);
                // Use the authored DDS colour/alpha. PAL4 water textures are
                // already graded (w0001 alpha 0.43, pb01 0.19, pb02 0.69);
                // tinting or reducing opacity again turns waterfalls and pond
                // surfaces into flat translucent sheets. Motion comes from the
                // authored UVA clip, or the w0001 flipbook below.
                TextureBinding? diffuse = ReadTexture(assets, section.Material.Diffuse,
                    isLightmap: false, generateMips: true);
                if (diffuse != null)
                {
                    // Sections that differ only by mesh share one material, so
                    // the 20 Hz flipbook parameter update runs once per block
                    // instead of once per section.
                    bool flipbook = animation == null && IsFlipbookWater(section.Material.Diffuse);
                    string materialKey = flipbook
                        ? section.Material.Diffuse + "#flip"
                        : section.Material.Diffuse;
                    if (!_waterMaterials.TryGetValue(materialKey, out UMaterialInstanceDynamic? material))
                    {
                        material = Pal4SurfaceMaterial.Create(
                            masked: false, diffuse: diffuse.Texture, lightmap: null,
                            lighting: assets.Lighting, translucent: true);
                        _waterMaterials.Add(materialKey, material);
                        // PAL3 drives w0001 water as a 30-frame flipbook at
                        // 20 fps (PolyModelRenderer.AnimateWaterTextureAsync).
                        // PAL4 ships the same w0001..w0030 sequence; use it
                        // when the section has no authored UVA clip.
                        if (flipbook)
                        {
                            IReadOnlyList<UTexture2D> frames = ReadWaterFlipbook(assets, section.Material.Diffuse);
                            if (frames.Count > 1)
                            {
                                _flipbookWater.Add(new FlipbookWater(material, frames));
                                UnrealSharp.Log.UnrealLogger.Log("Pal4",
                                    $"[pal4] water flipbook {section.Material.Diffuse}: {frames.Count} frames @ 20 fps");
                            }
                        }
                    }

                    _waterMesh.SetMaterial(index, material);
                }

                _water.Add(new AnimatedWater(_waterMesh, index, geometry, section, animation));
            });
            _uploadLabels.Add($"水面 {i + 1}/{sources.Count}");
        }

        // Mist quads are appended after every water source. `_shui` is an
        // extra section beyond the animated `_water` overlay, so using the
        // overlay count here would reuse (and overwrite) the still-water
        // section index, making the lotus pond/lake surface disappear.
        _uploadSteps.Add(() => AddWaterMist(assets, mistSections, sources.Count));
        _uploadLabels.Add("水面雾气");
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

    /// <summary>
    /// Adds low translucent mist quads over the water/waterfall base. The
    /// original keeps this local to the water; the scene-wide fog is separate.
    /// </summary>
    private void AddWaterMist(Pal4WorldAssets assets, IReadOnlyList<BspDrawSection> sections,
        int firstSectionIndex)
    {
        if (System.Environment.GetEnvironmentVariable("PAL4_DISABLE_WATER_MIST") == "1") return;
        float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
        float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
        string? mistTexture = null;
        foreach (BspDrawSection section in sections)
        {
            float sx = float.MinValue, sz = float.MinValue;
            float bx = float.MaxValue, bz = float.MaxValue;
            float sy0 = float.MaxValue, sy1 = float.MinValue;
            foreach (BspDrawVertex vertex in section.Vertices)
            {
                bx = MathF.Min(bx, vertex.Position.X);
                bz = MathF.Min(bz, vertex.Position.Z);
                sx = MathF.Max(sx, vertex.Position.X);
                sz = MathF.Max(sz, vertex.Position.Z);
                sy0 = MathF.Min(sy0, vertex.Position.Y);
                sy1 = MathF.Max(sy1, vertex.Position.Y);
            }

            // Skip the huge flat cloud sea (bai) and the abyssal continuation
            // of the waterfall when taking the surface bbox for the mist.
            if (sx - bx > 10000f || sz - bz > 10000f || sy1 - sy0 > 3000f) continue;
            foreach (BspDrawVertex vertex in section.Vertices)
            {
                minX = MathF.Min(minX, vertex.Position.X);
                minY = MathF.Min(minY, vertex.Position.Y);
                minZ = MathF.Min(minZ, vertex.Position.Z);
                maxX = MathF.Max(maxX, vertex.Position.X);
                maxY = MathF.Max(maxY, vertex.Position.Y);
                maxZ = MathF.Max(maxZ, vertex.Position.Z);
            }

            if (mistTexture == null &&
                section.Material.Diffuse.StartsWith("BAI", StringComparison.OrdinalIgnoreCase))
            {
                mistTexture = section.Material.Diffuse;
            }
        }

        if (minX > maxX) return;
        if (mistTexture == null)
        {
            foreach (BspDrawSection section in sections)
            {
                if (Pal4WorldAssets.IsWaterTexture(section.Material.Diffuse))
                {
                    mistTexture = section.Material.Diffuse;
                    break;
                }
            }
        }

        if (mistTexture == null) return;
        byte[]? bytes = assets.ReadTextureData(mistTexture);
        if (bytes == null) return;
        Pal4DiffuseTexture mist = Pal4DiffuseTexture.Upload(bytes, 0.85f, 0.92f, 1f, 0.38f);
        _textures.Add((mistTexture + "#mist", false, false),
            new TextureBinding(mist.Texture, mist.Texture.SizeX, mist.Texture.SizeY, mist.Cutout));

        float cx = (minX + maxX) * 0.5f;
        float cz = (minZ + maxZ) * 0.5f;
        float hx = Math.Clamp((maxX - minX) * 0.5f, 250f, 1400f);
        float hz = Math.Clamp((maxZ - minZ) * 0.5f, 250f, 1400f);
        float baseY = minY + 25f;
        int first = firstSectionIndex;
        for (int layer = 0; layer < 3; layer++)
        {
            float scale = 1f + layer * 0.35f;
            BspDrawSection quad = BspDrawSection.CreateHorizontalQuad(
                new Vector3(cx, baseY + layer * 45f, cz), hx * scale, hz * scale, 2f, 2f);
            int index = first + layer;
            UploadSection(_waterMesh!, quad, index, 0, 0, null, out SectionGeometry geometry);
            UMaterialInterface? material = Pal4SurfaceMaterial.Create(
                masked: false, diffuse: mist.Texture, lightmap: null, lighting: assets.Lighting,
                translucent: true);
            if (material != null) _waterMesh!.SetMaterial(index, material);
            _water.Add(new AnimatedWater(_waterMesh!, index, geometry, quad, animation: null));
        }
    }

    /// <summary>Advances water UV animation. Buffers update at 15 Hz, not per frame.</summary>
    public void Tick(float deltaTime)
    {
        if (_water.Count == 0 && _flipbookWater.Count == 0) return;
        _waterElapsed += deltaTime;
        TickFlipbooks(_waterElapsed);
        _waterTick -= deltaTime;
        if (_waterTick > 0f) return;
        _waterTick = 1f / 15f;
        foreach (AnimatedWater water in _water) water.Apply(_waterElapsed);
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
    private IReadOnlyList<UTexture2D> ReadWaterFlipbook(Pal4WorldAssets assets, string name)
    {
        if (_waterFlipbooks.TryGetValue(name, out IReadOnlyList<UTexture2D>? cached)) return cached;

        var frames = new List<UTexture2D>(30);
        for (int frame = 1; frame <= 30; frame++)
        {
            string texture = $"W{frame:0000}";
            if (ReadTexture(assets, texture, isLightmap: false, generateMips: true) is { } binding)
            {
                frames.Add(binding.Texture);
            }
        }

        _waterFlipbooks.Add(name, frames);
        return frames;
    }

    private void UploadMaterialSection(Pal4WorldAssets assets, BspDrawSection section, int index,
        bool sky = false)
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
            diffuse?.Texture, sky ? null : lightmap?.Texture,
            sky ? default : assets.Lighting, sky: sky);
        _mesh!.SetMaterial(index, material);
    }

    private TextureBinding? ReadTexture(Pal4WorldAssets assets, string name, bool isLightmap,
        bool generateMips = false)
    {
        if (name.Length == 0)
        {
            return null;
        }

        var key = (name, isLightmap, generateMips);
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
                Pal4DiffuseTexture image = Pal4DiffuseTexture.Upload(bytes, generateMips);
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
        UploadSection(mesh, section, index, insetU, insetV, localTransform, out _);
    }

    internal static void UploadSection(UProceduralMeshComponent mesh, BspDrawSection section, int index,
        float insetU, float insetV, Matrix4x4? localTransform, out SectionGeometry geometry)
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

        geometry = new SectionGeometry(vertices, normals, uv0, uv1, indices);
        UPal3DebugOverlay.CreateProceduralSection(mesh, index, vertices, indices, normals, uv0, uv1, false);
    }

    // PAL4 is Y-up and faces +Z at zero yaw. Reflect the horizontal axis
    // to preserve the view's right direction in UE's Z-up basis.
    internal static FVector ToUnreal(float x, float y, float z) => new(z, -x, y);

    internal static float ToUnrealYaw(float yaw) => -yaw;

    public void Clear()
    {
        HasSky = false;
        Fog = Pal4FogSettings.None;
        _uploadSteps.Clear();
        _uploadCursor = 0;
        _water.Clear();
        _flipbookWater.Clear();
        _waterMaterials.Clear();
        _waterFlipbooks.Clear();
        _waterElapsed = 0f;
        _waterTick = 0f;
        _flipbookStep = -1;
        if (_mesh is { } mesh && mesh.IsValid())
        {
            mesh.ClearAllMeshSections();
            mesh.OverrideMaterials = new List<UMaterialInterface>();
        }

        if (_waterMesh is { } waterMesh && waterMesh.IsValid())
        {
            waterMesh.ClearAllMeshSections();
            waterMesh.OverrideMaterials = new List<UMaterialInterface>();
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

        if (_waterMesh is { } waterMesh && waterMesh.IsValid())
        {
            waterMesh.DestroyComponent(owner);
        }

        _mesh = null;
        _waterMesh = null;
    }

    internal sealed record SectionGeometry(
        List<FVector> Vertices, List<FVector> Normals, List<FVector2D> Uv0,
        List<FVector2D> Uv1, IList<int> Indices);

    private sealed record FlipbookWater(UMaterialInstanceDynamic Material, IReadOnlyList<UTexture2D> Frames);

    /// <summary>One water section whose UV0 is re-uploaded as the flow advances.</summary>
    private sealed class AnimatedWater
    {
        private readonly UProceduralMeshComponent _mesh;
        private readonly int _index;
        private readonly SectionGeometry _geometry;
        private readonly List<Vector2> _baseUv = new();
        private readonly Pal4UvAnimation? _animation;

        public AnimatedWater(UProceduralMeshComponent mesh, int index, SectionGeometry geometry,
            BspDrawSection section, Pal4UvAnimation? animation)
        {
            _mesh = mesh;
            _index = index;
            _geometry = geometry;
            _animation = animation;
            foreach (BspDrawVertex vertex in section.Vertices)
            {
                _baseUv.Add(new Vector2(vertex.Uv0.X, vertex.Uv0.Y));
            }
        }

        public void Apply(float elapsed)
        {
            // Only the authored UVA keyframes animate. Water DFFs that ship no
            // UVA entry (e.g. Q06Q's pond w0001) stay static, as in the
            // original and OpenPAL3; the old synthetic scroll exceeded the
            // sampler range and collapsed those surfaces to an edge colour.
            if (_animation is not { } animation) return;
            var uv0 = new List<FVector2D>(_baseUv.Count);
            Pal4UvKey key = animation.Sample(elapsed);
            foreach (Vector2 uv in _baseUv)
            {
                uv0.Add(new FVector2D(uv.X * key.ScaleX + key.OffsetX,
                    uv.Y * key.ScaleY + key.OffsetY));
            }

            _mesh.UpdateMeshSection(_index, _geometry.Vertices, _geometry.Normals, uv0, _geometry.Uv1,
                Array.Empty<FVector2D>(), Array.Empty<FVector2D>(),
                Array.Empty<FLinearColor>(), Array.Empty<FProcMeshTangent>());
        }
    }

    private sealed record TextureBinding(UTexture2D Texture, int Width, int Height, bool UsesAlphaCutout);
}
