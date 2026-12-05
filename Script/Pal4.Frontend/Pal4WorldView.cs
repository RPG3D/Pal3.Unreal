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
    private readonly Dictionary<(string Name, bool IsLightmap), TextureBinding?> _textures = new();
    private UProceduralMeshComponent? _mesh;
    private UProceduralMeshComponent? _waterMesh;
    private readonly List<AnimatedWater> _water = new();
    private readonly List<Action> _uploadSteps = new();
    private readonly List<string> _uploadLabels = new();
    private int _uploadCursor;
    private float _waterElapsed;
    private float _waterTick;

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
        foreach (Pal4Background background in assets.ReadBackgrounds())
        {
            HasSky |= background.IsSky;
            foreach (BspDrawSection section in background.Sections)
            {
                int index = backgroundIndex++;
                // The sky dome is authored for an inside view; the opaque
                // material culls its backfaces and leaves black holes. The
                // translucent material is two-sided and the sky textures are
                // fully opaque, so it renders the dome without sorting issues.
                bool translucent = background.IsSky;
                _uploadSteps.Add(() => UploadMaterialSection(assets, section, index, translucent));
                _uploadLabels.Add(background.IsSky ? "天空穹顶" : "场景背景");
            }
        }

        if (withWater) PrepareWaterSteps(assets);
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
    /// Stages the block's <c>&lt;block&gt;_water.dff</c> as translucent
    /// surfaces: the UVA dictionary scrolls matching material names, water
    /// textures without a clip scroll gently on their own.
    /// </summary>
    private void PrepareWaterSteps(Pal4WorldAssets assets)
    {
        IReadOnlyList<BspDrawSection>? sections = assets.ReadWaterSections();
        if (sections == null || sections.Count == 0) return;

        var animations = new Dictionary<string, Pal4UvAnimation>(StringComparer.OrdinalIgnoreCase);
        if (assets.ReadWaterUva() is { } uva)
        {
            foreach (Pal4UvAnimation animation in UvaFile.Read(uva))
            {
                animations[animation.Name] = animation;
            }
        }

        _waterMesh ??= owner.AddComponentByClass<UProceduralMeshComponent>(false, new FTransform());
        _waterMesh.CastShadow = false;
        for (int i = 0; i < sections.Count; i++)
        {
            int index = i;
            BspDrawSection section = sections[i];
            animations.TryGetValue(section.Material.Name, out Pal4UvAnimation? animation);
            bool scroll = animation == null && Pal4WorldAssets.IsWaterTexture(section.Material.Diffuse);
            // Give the sheets real depth: waterfalls wave along their normal,
            // rivers ripple gently. Without this the scrolling texture is a
            // flat card in 3D space.
            float displacement = section.Material.Diffuse.StartsWith("PB", StringComparison.OrdinalIgnoreCase)
                ? 30f
                : Pal4WorldAssets.IsWaterTexture(section.Material.Diffuse) ? 10f : 0f;
            _uploadSteps.Add(() =>
            {
                UploadSection(_waterMesh!, section, index, 0, 0, null, out SectionGeometry geometry);
                // PAL4's water textures are white; apply the cool tint and
                // softer opacity here (per-section texture instance) so the
                // waterfall reads as water instead of a flat white curtain.
                TextureBinding? diffuse = ReadWaterTexture(assets, section.Material.Diffuse);
                if (diffuse != null)
                {
                    UMaterialInterface? material = Pal4SurfaceMaterial.Create(
                        masked: false, diffuse: diffuse.Texture, lightmap: null,
                        lighting: assets.Lighting, translucent: true);
                    if (material != null) _waterMesh.SetMaterial(index, material);
                }

                _water.Add(new AnimatedWater(_waterMesh, index, geometry, section, animation,
                    scrollU: scroll ? 0.03f : 0f, scrollV: scroll ? 0.20f : 0f,
                    displacement: displacement));
            });
            _uploadLabels.Add($"水面 {i + 1}/{sections.Count}");
        }

        _uploadSteps.Add(() => AddWaterMist(assets, sections));
        _uploadLabels.Add("水面雾气");
        UnrealSharp.Log.UnrealLogger.Log("Pal4",
            $"[pal4] water '{assets.WaterOverlayPath}' staged {sections.Count} sections, " +
            $"animations={animations.Count}");
    }

    /// <summary>
    /// Adds low translucent mist quads over the water/waterfall base. The
    /// original keeps this local to the water; the scene-wide fog is separate.
    /// </summary>
    private void AddWaterMist(Pal4WorldAssets assets, IReadOnlyList<BspDrawSection> sections)
    {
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
        _textures.Add((mistTexture + "#mist", false),
            new TextureBinding(mist.Texture, mist.Texture.SizeX, mist.Texture.SizeY, mist.Cutout));

        float cx = (minX + maxX) * 0.5f;
        float cz = (minZ + maxZ) * 0.5f;
        float hx = Math.Clamp((maxX - minX) * 0.5f, 250f, 1400f);
        float hz = Math.Clamp((maxZ - minZ) * 0.5f, 250f, 1400f);
        float baseY = minY + 25f;
        int first = sections.Count;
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
            _water.Add(new AnimatedWater(_waterMesh!, index, geometry, quad, animation: null,
                scrollU: 0.01f + layer * 0.008f, scrollV: 0.035f + layer * 0.02f,
                displacement: 0f));
        }
    }

    /// <summary>Advances water UV animation. Buffers update at 15 Hz, not per frame.</summary>
    public void Tick(float deltaTime)
    {
        if (_water.Count == 0) return;
        _waterElapsed += deltaTime;
        _waterTick -= deltaTime;
        if (_waterTick > 0f) return;
        _waterTick = 1f / 15f;
        foreach (AnimatedWater water in _water) water.Apply(_waterElapsed);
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

    /// <summary>
    /// Water-overlay texture: the same DDS tinted cool and made more
    /// transparent (PAL4's water textures are pure white + alpha).
    /// </summary>
    private TextureBinding? ReadWaterTexture(Pal4WorldAssets assets, string name)
    {
        if (name.Length == 0)
        {
            return null;
        }

        var key = (name + "#water", false);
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
                Pal4DiffuseTexture image = Pal4DiffuseTexture.Upload(bytes, 0.72f, 0.85f, 1f, 0.75f);
                result = new TextureBinding(image.Texture, image.Texture.SizeX, image.Texture.SizeY, image.Cutout);
            }
        }
        catch (Exception error) when (error is InvalidDataException or IOException)
        {
            UnrealSharp.Log.UnrealLogger.LogError("Pal4", $"[pal4] {assets.Path}: water {name}: {error.Message}");
        }

        _textures.Add(key, result);
        if (result == null)
        {
            UnrealSharp.Log.UnrealLogger.Log("Pal4", $"[pal4] {assets.Path}: water texture {name} unavailable");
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
        _waterElapsed = 0f;
        _waterTick = 0f;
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

    /// <summary>One water section whose UV0 is re-uploaded as the flow advances.</summary>
    private sealed class AnimatedWater
    {
        private readonly UProceduralMeshComponent _mesh;
        private readonly int _index;
        private readonly SectionGeometry _geometry;
        private readonly List<Vector2> _baseUv = new();
        private readonly Pal4UvAnimation? _animation;
        private readonly float _scrollU;
        private readonly float _scrollV;
        private readonly float _displacement;

        public AnimatedWater(UProceduralMeshComponent mesh, int index, SectionGeometry geometry,
            BspDrawSection section, Pal4UvAnimation? animation, float scrollU, float scrollV,
            float displacement)
        {
            _mesh = mesh;
            _index = index;
            _geometry = geometry;
            _animation = animation;
            _scrollU = scrollU;
            _scrollV = scrollV;
            _displacement = displacement;
            foreach (BspDrawVertex vertex in section.Vertices)
            {
                _baseUv.Add(new Vector2(vertex.Uv0.X, vertex.Uv0.Y));
            }
        }

        public void Apply(float elapsed)
        {
            var uv0 = new List<FVector2D>(_baseUv.Count);
            if (_animation is { } animation)
            {
                // Use the authored UVA timing: Q01's waterfall scrolls 25 UV
                // units over 33.3s, which reads as flowing water without
                // blurring the white foam texture into a solid sheet.
                Pal4UvKey key = animation.Sample(elapsed);
                foreach (Vector2 uv in _baseUv)
                {
                    uv0.Add(new FVector2D(uv.X * key.ScaleX + key.OffsetX,
                        uv.Y * key.ScaleY + key.OffsetY));
                }
            }
            else
            {
                foreach (Vector2 uv in _baseUv)
                {
                    uv0.Add(new FVector2D(uv.X + _scrollU * elapsed, uv.Y + _scrollV * elapsed));
                }
            }

            // Travelling wave along the surface normal: a flat scrolling card
            // gets a real 3D swell, which is what separates the ported water
            // from a simple animated texture.
            var positions = new List<FVector>(_geometry.Vertices.Count);
            for (int i = 0; i < _geometry.Vertices.Count; i++)
            {
                FVector position = _geometry.Vertices[i];
                if (_displacement > 0f)
                {
                    FVector normal = _geometry.Normals[i];
                    float phase = elapsed * 1.3f +
                                  (float)position.X * 0.004f + (float)position.Y * 0.003f +
                                  (float)position.Z * 0.005f;
                    float offset = _displacement * MathF.Sin(phase);
                    position = new FVector(
                        position.X + normal.X * offset,
                        position.Y + normal.Y * offset,
                        position.Z + normal.Z * offset);
                }

                positions.Add(position);
            }

            _mesh.UpdateMeshSection(_index, positions, _geometry.Normals, uv0, _geometry.Uv1,
                Array.Empty<FVector2D>(), Array.Empty<FVector2D>(),
                Array.Empty<FLinearColor>(), Array.Empty<FProcMeshTangent>());
        }
    }

    private sealed record TextureBinding(UTexture2D Texture, int Width, int Height, bool UsesAlphaCutout);
}
