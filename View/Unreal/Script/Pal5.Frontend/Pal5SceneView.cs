using Pal5.Rendering;
using Pal.Rendering;
using ManagedPalUnreal.Rendering;
namespace ManagedPalUnreal;

using System.Numerics;
using System.Diagnostics;
using Pal.SceneRuntime;
using Pal4.Core.Formats;
using Pal5.Core.Formats;
using Pal5.Core.Game;
using UnrealSharp;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.PalUnreal;
using UnrealSharp.RuntimeAssets;

/// <summary>Terrain, placed objects and skybox for one PAL5 map.</summary>
internal sealed partial class Pal5SceneView : IDisposable
{
    private readonly AActor _owner;
    public Pal5SkinCache? Skins { get; set; }
    private readonly Dictionary<uint, StaticModel> _models = new();
    // Many buildings share the same DDS. Cache the resolved file, keeping
    // normal maps separate because their upload uses a different color space.
    private readonly Pal5DdsBatch _textures = new();
    public Pal5TextureCache CreateActorCache(Pal5Scene scene) => new(_textures, scene);
    private readonly Dictionary<string, UTexture2D?> _normalTextures = new(StringComparer.OrdinalIgnoreCase);
    public int SurfaceTextureCount => _textures.Count;
    public int CompressedCount => _textures.Compressed;
    private int TotalTextures => _ownedTextures.Count + _textures.Count;
    public int NormalTextureCount => _normalTextures.Count;
    private readonly Dictionary<(string ModelPath, string Texture, string Variant, string? Normal), (UMaterialInterface Material, bool Scroll, bool Opaque)> _materials = new();
    private readonly List<UTexture2D> _ownedTextures = new();
    private readonly Dictionary<int, UTexture2D?> _terrainTextures = new();
    private readonly Dictionary<(UTexture2D Weights, int A, int B, int C, int D), UMaterialInterface> _splats = new();
    private readonly Dictionary<Pal5TerrainWeights, UTexture2D> _weightMaps = new();
    public int WeightsReused { get; private set; }
    private readonly Dictionary<string, VegetationMesh> _treeBatches = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<UStaticMeshComponent> _trees = new();
    private readonly List<UStaticMeshComponent> _objectMeshes = new();
    private readonly List<UStaticMeshComponent> _terrainMeshes = new();
    private Pal5Environment _environment = Pal5Environment.Empty;
    private Vector3 _shadowRight => _environment.Frame.ShadowRight;
    private Vector3 _shadowUp => _environment.Frame.ShadowUp;
    private Vector3 _directRay => _environment.Frame.DirectRay;
    private Vector3 _shadowRay => _environment.Frame.ShadowRay;
    private Vector3 _sceneAmbient => _environment.Frame.Ambient;
    private Vector3 _rigidAmbient => _environment.RigidAmbient;
    private Vector3 _sceneFill => _environment.Frame.Fill;
    private float _directStrength => _environment.Frame.DirectStrength;
    // UE culls an entire procedural component, not its individual sections.
    // Keep nearby geometry together without introducing an actor per patch.
    private enum Layer { Terrain, Object, Wood, Overlay }
    private const float TileSize = 4 * Pal5TerrainFile.PatchWorldSize;

    private AActor? _skyActor;
    private readonly List<UStaticMeshComponent> _grassMeshes = new();
    private enum GrassStep { Patch, Upload }
    private IEnumerator<GrassStep>? _grassSteps;
    private int _grassPatchCount;
    private int _grassPatchesDone;
    private int _grassBuildFrames;
    private double _grassMaxStepMs;
    private readonly Pal5Rotors<UStaticMeshComponent> _rotors = new(
        static (target, change) => UnrealInstances.SetTransform(target, change.Transform));
    private int _waterCards;
    private int _sprayCount;
    private int _terrainSections;
    private int _objectSections;

    public Pal5SceneView(AActor owner) => _owner = owner;

    public string SceneName { get; private set; } = string.Empty;

    /// <summary>Debug toggle for isolating object shadow casters.</summary>
    public void SetObjectShadows(bool enabled)
    {
        foreach (var mesh in _objectMeshes) mesh.CastShadow = enabled;
        SetTreeShadows(enabled);
    }

    public void SetTreeShadows(bool enabled)
    {
        foreach (var mesh in _trees) mesh.CastShadow = enabled;
    }

    /// <summary>Debug toggle for isolating terrain self-shadowing.</summary>
    public void SetTerrainShadows(bool enabled)
    {
        foreach (var mesh in _terrainMeshes) mesh.CastShadow = enabled;
    }

    /// <summary>Retail grass has a grass_shadow shader; allow A/B toggling.</summary>
    public void SetGrassShadows(bool enabled)
    {
        foreach (var mesh in _grassMeshes) mesh.CastShadow = enabled;
    }
    public int TerrainSections => _terrainSections;
    public int ObjectSections => _objectSections;

    private enum BuildPhase { Idle, Terrain, Objects, Trees, Grass, Finish }

    // Only applies during staged loading. One model read, section or UE
    // upload can run longer. Never spin waiting for an asynchronous texture.
    internal const int LoadBudgetMs = 16;
    internal const int UploadBudget = 4;
    internal static bool BudgetSpent(long start) => Stopwatch.GetElapsedTime(start).TotalMilliseconds >= LoadBudgetMs;

    private BuildPhase _buildPhase;
    public Pal5LoadProfile Profile { get; } = new();
    private readonly BuildStats _stats = new();
    public string LoadStats => _stats.Describe() + $" budgetMs={LoadBudgetMs} tiles={_tileCount} " +
        StaticMeshStats + " " + AnimatedPropStats;

    // Logical scene geometry including instances, excluding actors.
    private sealed class BuildStats
    {
        private long _start, _end, _ticks, _peak, _submit, _vertices, _indices;
        private int _steps;
        public long ModelTicks, MaxModelTicks;

        public void Reset()
        {
            _start = Stopwatch.GetTimestamp();
            _end = _ticks = _peak = _submit = _vertices = _indices = ModelTicks = MaxModelTicks = _steps = 0;
        }

        public void Submitted(long start, int vertices, int indices, int staticPlacements = 0)
        {
            _submit += Stopwatch.GetTimestamp() - start;
            _vertices += (long)vertices * Math.Max(1, staticPlacements);
            _indices += (long)indices * Math.Max(1, staticPlacements);
        }

        public void Step(long start)
        {
            _end = Stopwatch.GetTimestamp();
            long elapsed = _end - start;
            _ticks += elapsed;
            _peak = Math.Max(_peak, elapsed);
            _steps++;
        }

        public string Describe()
        {
            static double Ms(long ticks) => ticks * 1000d / Stopwatch.Frequency;
            return $"steps={_steps} wallMs={Ms(Math.Max(0, _end - _start)):F0} " +
                   $"activeMs={Ms(_ticks):F1} maxStepMs={Ms(_peak):F1} modelsMs={Ms(ModelTicks):F1} maxModelMs={Ms(MaxModelTicks):F1} " +
                   $"submitMs={Ms(_submit):F1} verts={_vertices} indices={_indices}";
        }
    }

    // Retail title draw calls are all alpha-blended; keep that policy for the
    // load/jiemian* models so their cloud/scan sheets stay translucent.
    private bool _titleBuild;
    private Pal5GameData? _buildData;
    private Pal5Scene? _buildScene;
    private URuntimeTextureMixer? _tileMixer;
    private readonly List<(Pal5MapBlock Block, Pal5TerrainPatch Patch)> _buildPatches = new();
    private readonly List<Pal5Node> _buildNodes = new();
    private int _buildPatchCursor;
    private int _buildNodeCursor;
    private int _buildPartCursor;
    private int _meshPartCursor;

    public bool BuildInProgress => _buildPhase != BuildPhase.Idle;
    public float BuildProgress { get; private set; }
    public string BuildDetail { get; private set; } = string.Empty;

    public void Build(Pal5GameData data, Pal5Scene scene)
    {
        BeginBuild(data, scene);
        while (!StepBuild(8, 16)) { }
    }

    /// <summary>
    /// Retail title backdrop, decoded from the original apitrace capture:
    /// it is not map 29 but the dedicated <c>Model/load</c> interface scene
    /// (jiemian.dff + cranes + flying wisps + scan effect + its own skybox).
    /// </summary>
    public IEnumerator<(float Progress, string Detail)> BuildTitle(Pal5GameData data, Pal5Scene envScene)
    {
        Clear();
        Profile.Reset();
        _stats.Reset();
        using var steps = BuildTitleModels(data, envScene);
        while (true)
        {
            long start = Stopwatch.GetTimestamp();
            bool more;
            using (Profile.Activate()) more = steps.MoveNext();
            _stats.Step(start);
            if (!more) yield break;
            yield return steps.Current;
        }
    }

    private IEnumerator<(float, string)> BuildTitleModels(Pal5GameData data, Pal5Scene envScene)
    {
        // Let Slate paint the loading screen before decoding the first DFF.
        yield return (0f, "正在准备场景");
        _titleBuild = true;
        SceneName = "title";
        _environment = Pal5Environment.FromScene(envScene);

        // Static retail instance table (PAL5_RETAIL_REFERENCE #title-matrices):
        // one 7001 main scene at +100/+200/+300, two 8000 cloud layers
        // (second at half scale, offset from its own root) and the 7007 scan
        // ring at (410,2090,-250). Absolute targets subtract the model root so
        // NodeMatrix's scale-around-root keeps the baked frame hierarchy.
        // Draw every atomic; the reference table's Frame column identifies the
        // instance root used for the world matrix, not a per-atomic filter.
        var instances = new (uint AssetId, float Scale, Func<StaticModel, Vector3> Position)[]
        {
            (7001, 1f, m => new Vector3(100f, 200f, 300f) - m.Root),
            (8000, 1f, m => new Vector3(100f, 210f, 320f) - m.Root),
            (8000, 0.5f, _ => new Vector3(2500f, 1000f, 2500f)),
            (7007, 1f, m => new Vector3(410f, 2090f, -250f) - m.Root),
            (7002, 1f, _ => Vector3.Zero),
            (7003, 1f, _ => Vector3.Zero),
        };
        string skip = Environment.GetEnvironmentVariable("PAL5_TITLE_SKIP") ?? string.Empty;
        for (int index = 0; index < instances.Length; index++)
        {
            var (assetId, scale, position) = instances[index];
            yield return ((index + 1f) / (instances.Length + 2), "正在加载场景模型");
            if (skip.Split(',', StringSplitOptions.RemoveEmptyEntries).Contains(assetId.ToString()))
                continue;
            if (data.FindAsset(assetId) is not { } item) continue;
            StaticModel? model = LoadModel(data, assetId, item.NormalizedPath);
            if (model == null) continue;
            // Spread the large main model's DDS decoding across ticks. The
            // normal section upload reuses these cached materials.
            if (assetId == 7001)
            {
                for (int i = 0; i < model.Sections.Count; i++)
                {
                    var part = model.Sections[i];
                    Material(data, item.NormalizedPath, part, part.BeamFrame.HasValue ? "beam" : null);
                    if ((i + 1) % 4 == 0)
                        yield return ((1f + (i + 1f) / model.Sections.Count) / (instances.Length + 2), "正在加载场景模型");
                }
            }
            var node = new Pal5Node
            {
                Name = item.NormalizedPath,
                Position = position(model),
                Scale = new Vector3(scale),
                RotationDegrees = Vector3.Zero,
                AssetId = assetId,
            };
            while (!BuildObjectNode(data, node, Stopwatch.GetTimestamp()))
                yield return ((index + 2f) / (instances.Length + 2), "正在准备场景模型");
        }

        while (!ShowTiles()) yield return (0.87f, "正在准备场景模型");
        yield return (0.88f, "正在加载天空");

        // The title model carries tree cards (island pines); the staged build
        // normally uploads them in the Trees phase, which BuildTitle skips.
        while (_treeBatches.Count > 0)
        {
            var pair = _treeBatches.First();
            _treeBatches.Remove(pair.Key);
            UploadTreeBatch(data, pair.Key, pair.Value);
        }

        // The title has its own sky sheet: _skybox_jiemian.dff (asset 2023).
        BuildSkybox(data, 2023);
        yield return (0.95f, "正在准备菜单");

        _terrainSections = 0;
        BuildProgress = 1f;
        BuildDetail = "完成";
        _buildPhase = BuildPhase.Idle;
        UnrealSharp.Log.UnrealLogger.Log("Pal5",
            $"[pal5] title models: object sections {_objectSections}, {_models.Count} model kinds, {TotalTextures} textures ({CompressedCount} BC)");
        _models.Clear();
    }

    /// <summary>
    /// Starts a frame-staged scene build. Terrain patches and NOD objects are
    /// queued; <see cref="StepBuild"/> consumes a small budget per frame so a
    /// loading widget can keep rendering and reporting progress.
    /// </summary>
    public void BeginBuild(Pal5GameData data, Pal5Scene scene, float ambientScale = 1f)
    {
        Clear();
        Profile.Reset();
        _stats.Reset();
        _titleBuild = false;
        SceneName = scene.Name;
        _buildData = data;
        _buildScene = scene;
        _environment = Pal5Environment.FromScene(scene, ambientScale);
        var selection = Pal5WorldPlan.Collect(scene, _buildPatches, _buildNodes);
        _grassPatchCount = selection.GrassPatches;
        _grassPatchesDone = 0;
        _grassBuildFrames = 0;
        _grassMaxStepMs = 0;
        GroupStaticPlacements();
        _buildPatchCursor = 0;
        _buildNodeCursor = 0;
        _terrainSections = 0;
        _objectSections = 0;
        _buildPhase = BuildPhase.Terrain;
        BuildProgress = 0f;
        BuildDetail = $"场景网格 0/{_buildPatches.Count}";
    }

    /// <summary>Builds at most patchBudget terrain patches and nodeBudget nodes.</summary>
    public bool StepBuild(int patchBudget = 96, int nodeBudget = 24)
    {
        if (_buildPhase == BuildPhase.Idle) return true;
        long start = Stopwatch.GetTimestamp();
        var phase = _buildPhase;
        using var active = Profile.Activate();
        bool done = StepPhase(patchBudget, nodeBudget);
        _stats.Step(start);
        if (phase != _buildPhase)
            UnrealSharp.Log.UnrealLogger.Log("Pal5", $"[pal5] build {SceneName} {phase}: {LoadStats}");
        return done;
    }

    private bool StepPhase(int patchBudget, int nodeBudget)
    {
        if (_buildPhase == BuildPhase.Terrain)
        {
            int processed = 0;
            long start = Stopwatch.GetTimestamp();
            while (_buildPatchCursor < _buildPatches.Count && processed < Math.Max(1, patchBudget))
            {
                (Pal5MapBlock block, Pal5TerrainPatch patch) = _buildPatches[_buildPatchCursor++];
                BuildTerrainPatch(_buildData!, block, patch);
                processed++;
                if (BudgetSpent(start)) break;
            }

            BuildProgress = _buildPatches.Count == 0
                ? 0.65f
                : 0.65f * _buildPatchCursor / _buildPatches.Count;
            BuildDetail = $"场景网格 {_buildPatchCursor}/{_buildPatches.Count}";
            if (_buildPatchCursor >= _buildPatches.Count)
            {
                _splats.Clear();
                _weightMaps.Clear(); // Release CPU keys as soon as terrain uploads finish.
                _buildPhase = BuildPhase.Objects;
                BuildDetail = $"场景物件 0/{_buildNodes.Count}";
            }

            return false;
        }

        if (_buildPhase == BuildPhase.Objects)
        {
            int processed = 0;
            int uploadsBefore = TotalTextures;
            long start = Stopwatch.GetTimestamp();
            while (_buildNodeCursor < _buildNodes.Count && processed < Math.Max(1, nodeBudget))
            {
                var node = _buildNodes[_buildNodeCursor];
                if (!PrepareObjectMaterials(_buildData!, node, uploadsBefore, start)) break;
                if (!BuildObjectNode(_buildData!, node, start)) break;
                _buildPartCursor = 0;
                _buildNodeCursor++;
                processed++;
                if (BudgetSpent(start)) break;
            }

            BuildProgress = _buildNodes.Count == 0
                ? 0.85f
                : 0.65f + 0.20f * _buildNodeCursor / _buildNodes.Count;
            BuildDetail = $"场景物件 {_buildNodeCursor}/{_buildNodes.Count}";
            if (_buildNodeCursor >= _buildNodes.Count)
            {
                BuildButterflies(_buildData!);
                BuildAnimatedProps(_buildData!);
                _placements.Clear();
                FollowCamera.BuildIndex();
                _buildPhase = BuildPhase.Trees;
            }
            return false;
        }

        if (_buildPhase == BuildPhase.Trees)
        {
            if (!ShowTiles())
            {
                BuildDetail = $"正在准备场景网格 {_tileCount - _pendingTiles.Count}/{_tileCount}";
                return false;
            }
            if (_treeBatches.Count > 0)
            {
                var (atlas, batch) = _treeBatches.First();
                _treeBatches.Remove(atlas);
                UploadTreeBatch(_buildData!, atlas, batch);
                BuildDetail = "场景树冠";
                return false;
            }
            if (_grassPatchCount > 0)
            {
                _grassSteps = BuildGrass(_buildData!, _buildScene!).GetEnumerator();
                _buildPhase = BuildPhase.Grass;
            }
            else _buildPhase = BuildPhase.Finish;
            return false;
        }

        if (_buildPhase == BuildPhase.Grass)
        {
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < Math.Max(1, patchBudget); i++)
            {
                if (!_grassSteps!.MoveNext())
                {
                    _grassSteps.Dispose();
                    _grassSteps = null;
                    _buildPhase = BuildPhase.Finish;
                    break;
                }

                if (_grassSteps.Current == GrassStep.Upload || BudgetSpent(start)) break;
            }
            _grassBuildFrames++;
            _grassMaxStepMs = Math.Max(_grassMaxStepMs, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            if (_buildPhase == BuildPhase.Finish)
                UnrealSharp.Log.UnrealLogger.Log("Pal5",
                    $"[pal5] grass build: {_grassBuildFrames} steps, max {_grassMaxStepMs:0.00} ms");
            BuildProgress = 0.85f + 0.14f * _grassPatchesDone / _grassPatchCount;
            BuildDetail = $"场景植被 {_grassPatchesDone}/{_grassPatchCount}";
            return false;
        }

        if (!FinishAnimatedProps())
        {
            BuildProgress = 0.99f;
            BuildDetail = "正在准备场景动画";
            return false;
        }
        FinishBuild();
        return true;
    }

    private void FinishBuild()
    {
        if (_buildData != null && _buildScene != null)
        {
            int waterPlanes = Environment.GetEnvironmentVariable("PAL5_WATER") == "0"
                ? 0
                : BuildWaterPlanes(_buildData, _buildScene);
            if (_environment.SkyboxId is uint skyboxId)
                BuildSkybox(_buildData, skyboxId);
            UnrealSharp.Log.UnrealLogger.Log("Pal5",
                $"[pal5] scene '{_buildScene.Name}': terrain sections {_terrainSections}, " +
                $"object sections {_objectSections}, water planes {waterPlanes}, water cards {_waterCards}, spray {_sprayCount}, rotors {_rotors.Count}, " +
                $"{_models.Count} model kinds, {TotalTextures} textures ({CompressedCount} BC)");
        }

        BuildProgress = 1f;
        BuildDetail = "完成";
        // Sections have been copied into UE. Animated components retain
        // their own data and never consult the construction cache again.
        _models.Clear();
        _buildPhase = BuildPhase.Idle;
        _buildData = null;
        _buildScene = null;
        _tileMixer?.ReleaseMixer();
        _tileMixer = null;
        _buildPatches.Clear();
        _buildNodes.Clear();
    }

    // All splat weights have the same dimensions, encoding and mip policy.
    // Layer textures remain per patch. Hash collisions must never mix masks.
    private UTexture2D? GetWeightMap(Pal5TerrainWeights pixels)
    {
        if (_weightMaps.TryGetValue(pixels, out var cached))
        {
            WeightsReused++;
            return cached;
        }
        var texture = UnrealTextureBackend.Instance.Upload(new RgbaTexture(
            Pal5TerrainWeights.Size, Pal5TerrainWeights.Size, pixels.Bytes, mipmaps: true));
        if (texture != null)
        {
            _weightMaps.Add(pixels, texture);
            _ownedTextures.Add(texture);
        }
        return texture;
    }

    private void BuildTerrainPatch(Pal5GameData data, Pal5MapBlock block,
        Pal5TerrainPatch patch)
    {
        using var measure = Pal5LoadProfile.Measure("Pal5.Load.TerrainPatch");
        UMaterialInterface? material = null;
        bool usedSplat = false;
        int[]? splatLayers = null;
        bool splat = Environment.GetEnvironmentVariable("PAL5_TERRAIN_SPLAT") != "0";
        var ids = Pal5TerrainWeights.Layers(block, patch);
        if (splat && ids.Any(static id => id >= 0))
        {
            UTexture2D? weights = GetWeightMap(Pal5TerrainWeights.Build(block, patch, ids));
            if (weights != null)
            {
                // Lighting is fixed per map. UV scale and prelight live in the
                // vertices, so identical ordered layers and masks share a MID.
                var key = (weights, ids[0], ids[1], ids[2], ids[3]);
                if (!_splats.TryGetValue(key, out material))
                {
                    var layers = new UTexture2D?[4];
                    for (int i = 0; i < 4; i++) layers[i] = LoadTerrainTexture(data, ids[i]);
                    material = Pal5SurfaceMaterial.CreateTerrainSplat(layers, weights, _sceneAmbient, _sceneFill,
                        _directStrength, _environment.Frame.SunColor);
                    if (material != null)
                    {
                        Pal5SurfaceMaterial.ApplyDistanceFog(material, _buildScene);
                        _splats.Add(key, material);
                    }
                }
                usedSplat = material != null;
                splatLayers = ids;
            }
        }

        if (material == null)
        {
            var texture = Pal5TerrainTexture.Bake(data, block, patch, ref _tileMixer);
            _ownedTextures.Add(texture);
            material = Pal5SurfaceMaterial.Create("surface", texture);
            Pal5SurfaceMaterial.ApplySceneLight(material, _sceneAmbient, _sceneFill);
            Pal5SurfaceMaterial.ApplyDistanceFog(material, _buildScene);
        }

        if (_terrainSections == 0)
        {
            UnrealSharp.Log.UnrealLogger.Log("Pal5",
                $"[pal5] terrain first patch splat={usedSplat} layers=[{(splatLayers == null ? "" : string.Join(",", splatLayers))}] " +
                "prelit=mp");
        }

        var geometry = new Pal5TerrainMesh(patch, block.Terrain.LayerRepeat, baked: !usedSplat,
            smooth: Environment.GetEnvironmentVariable("PAL5_TERRAIN_SMOOTH_NORMALS") == "1",
            colors: Environment.GetEnvironmentVariable("PAL5_TERRAIN_VCOLOR") != "0");
        var buffers = UnrealMeshBackend.Prepare(geometry);
        // The UE terrain shader consumes a third UV stream for lighting.
        var lighting = new List<FVector2D>(geometry.VertexCount);
        for (int i = 0; i < geometry.VertexCount; i++)
        {
            var n = geometry.Normal(i);
            lighting.Add(usedSplat ? new FVector2D(MathF.Max(-Vector3.Dot(n, _directRay), 0f),
                MathF.Max(-Vector3.Dot(n, _shadowRay), 0.1f)) : LightTerms(n));
        }
        GetTile(Layer.Terrain, patch.MinX, patch.MinZ, material)
            .Add(material, buffers.Positions, Pal5TerrainMesh.Indices, buffers.Uv, buffers.Normals,
                uv1: buffers.Secondary, uv2: lighting, colors: buffers.Colors);
        _terrainSections++;
    }

    private UTexture2D? LoadTerrainTexture(Pal5GameData data, int textureId)
    {
        if (textureId < 0) return null;
        if (_terrainTextures.TryGetValue(textureId, out var cached)) return cached;
        return _terrainTextures[textureId] = _textures.Get(data, data.TerrainTexturePath(textureId)).Texture;
    }

    internal static List<FVector4> BuildTangents(List<FVector> positions,
        List<FVector> normals, List<FVector2D> uv, IList<int> indices)
    {
        int count = positions.Count;
        var tan = new Vector3[count];
        var bit = new Vector3[count];
        for (int i = 0; i + 2 < indices.Count; i += 3)
        {
            int i0 = indices[i], i1 = indices[i + 1], i2 = indices[i + 2];
            if (i0 < 0 || i1 < 0 || i2 < 0 || i0 >= count || i1 >= count || i2 >= count) continue;
            Vector3 p0 = new((float)positions[i0].X, (float)positions[i0].Y, (float)positions[i0].Z);
            Vector3 p1 = new((float)positions[i1].X, (float)positions[i1].Y, (float)positions[i1].Z);
            Vector3 p2 = new((float)positions[i2].X, (float)positions[i2].Y, (float)positions[i2].Z);
            Vector2 u0 = new((float)uv[i0].X, (float)uv[i0].Y);
            Vector2 u1 = new((float)uv[i1].X, (float)uv[i1].Y);
            Vector2 u2 = new((float)uv[i2].X, (float)uv[i2].Y);
            Vector3 e1 = p1 - p0;
            Vector3 e2 = p2 - p0;
            Vector2 d1 = u1 - u0;
            Vector2 d2 = u2 - u0;
            float det = d1.X * d2.Y - d2.X * d1.Y;
            if (MathF.Abs(det) < 1e-8f) continue;
            Vector3 sdir = (d2.Y * e1 - d1.Y * e2) / det;
            Vector3 tdir = (-d2.X * e1 + d1.X * e2) / det;
            tan[i0] += sdir; tan[i1] += sdir; tan[i2] += sdir;
            bit[i0] += tdir; bit[i1] += tdir; bit[i2] += tdir;
        }

        var result = new List<FVector4>(count);
        for (int i = 0; i < count; i++)
        {
            Vector3 t = tan[i];
            if (t.LengthSquared() < 1e-10f) t = new Vector3(1f, 0f, 0f);
            else t = Vector3.Normalize(t);
            Vector3 n = i < normals.Count
                ? new Vector3((float)normals[i].X, (float)normals[i].Y, (float)normals[i].Z)
                : new Vector3(0f, 0f, 1f);
            float flip = Vector3.Dot(Vector3.Cross(n, t), bit[i]) < 0f ? 1f : -1f;
            result.Add(new FVector4(new FVector(t.X, t.Y, t.Z), flip > 0f ? -1 : 1));
        }

        return result;
    }

    private FVector2D LightTerms(Vector3 normal)
    {
        // UE computes visibility and Lambert shading with the projection ray.
        // Correct that term to the authored sun and add the grazing-angle fill.
        // Store the delta from 1 so meshes without UV2 keep their usual response.
        float diffuse = Math.Clamp(-Vector3.Dot(normal, _directRay), 0f, 1f);
        float projected = MathF.Max(-Vector3.Dot(normal, _shadowRay), 0.1f);
        return new FVector2D(diffuse / projected - 1f,
            MathF.Min(5f * diffuse, 1f) / (projected * MathF.Max(_directStrength, 0.1f)));
    }

    // A single indoor node can reference dozens of 1024x1024 DDS files.
    // Budget actual uploads across all nodes in this tick. Finish one
    // material atomically, then yield before the next upload burst. Build
    // the mesh only once, avoiding a full proxy rebuild for every material.
    private bool PrepareObjectMaterials(Pal5GameData data, Pal5Node node, int uploadsBefore, long start)
    {
        using var measure = Pal5LoadProfile.Measure("Pal5.Load.PrepareObject", node.Name);
        if (data.FindAsset(node.AssetId) is not { } item ||
            !item.FilePath.EndsWith(".dff", StringComparison.OrdinalIgnoreCase) ||
            LoadModel(data, node.AssetId, item.NormalizedPath) is not { } model) return true;
        bool wood = model.Cards.Count > 0 && item.NormalizedPath.Contains("/zhiwu/", StringComparison.OrdinalIgnoreCase);
        while (_buildPartCursor < model.Sections.Count)
        {
            var part = model.Sections[_buildPartCursor];
            if (part.Triangles.Length == 0) { _buildPartCursor++; continue; }
            var path = SurfacePath(data, item.NormalizedPath, part.Material.TextureName);
            _textures.Prefetch(data, path);
            if (_textures.Pending < 2 && _buildPartCursor + 1 < model.Sections.Count)
            {
                var next = model.Sections[_buildPartCursor + 1];
                if (next.Triangles.Length > 0)
                    _textures.Prefetch(data, SurfacePath(data, item.NormalizedPath, next.Material.TextureName));
            }
            if (!_textures.Ready(path)) return false;
            _buildPartCursor++;
            Material(data, item.NormalizedPath, part, part.BeamFrame.HasValue ? "beam" : null, wood: wood);
            if (TotalTextures - uploadsBefore >= UploadBudget || BudgetSpent(start)) return false;
        }
        return true;
    }

    private bool BuildObjectNode(Pal5GameData data, Pal5Node node, long start)
    {
        using var measure = Pal5LoadProfile.Measure("Pal5.Load.PlaceObject", node.Name);
        Pal5AssetItem? item = data.FindAsset(node.AssetId);
        if (item == null || !item.FilePath.EndsWith(".dff", StringComparison.OrdinalIgnoreCase)) return true;
        // Butterflies are rebuilt at the end of the object phase as animated
        // deforming meshes; skipping them here avoids a frozen static copy.
        if (Pal5ButterflyGroup.FlapPath(item.NormalizedPath) != null) return true;
        StaticModel? model = LoadModel(data, node.AssetId, item.NormalizedPath);
        if (model == null) return true;

        // NOD scale is relative to the DFF root. Scaling the root itself
        // puts the banks below the waterline on downscaled rock instances.
        var (nodeMatrix, rotation, wood, plant) = Pal5MeshView.PlaceNode(node, item.NormalizedPath, model.Root, model.Cards);
        if (_meshPartCursor == 0)
            Pal5Vegetation.AddCanopy(_treeBatches, node, model.Cards, rotation, _environment,
                _titleBuild ? null : FollowCamera);
        if (!_titleBuild && _meshPartCursor == 0)
        {
            if (plant)
                FollowCamera.AddPlant(node.AssetId, model.Sections, nodeMatrix);
            if (TryPlaceStatic(data, node, item.NormalizedPath, model)) return true;
        }

        // A single DFF may describe a whole street. Resume at a section boundary
        // without repeating node-level effects or changing section order.
        if (_meshPartCursor == 0)
        {
            if (model.Rotor is { } rotor) BuildRotor(data, node, item.NormalizedPath, rotor, nodeMatrix);
            if (model.Spray.Count != 0) BuildSpray(data, node, item.NormalizedPath, model.Spray, nodeMatrix);
        }
        while (_meshPartCursor < model.Sections.Count)
        {
            if (_meshPartCursor > 0 && BudgetSpent(start)) return false;
            Pal5StaticSection source = model.Sections[_meshPartCursor++];
            if (source.Triangles.Length == 0) continue;
            // Beam quads are scaled along their own axes before the DFF frame.
            // Keep their frame until instancing instead of baking it into the mesh.
            var transform = Pal5MeshView.Placement(node, source, nodeMatrix);
            var (material, scroll, opaque) = Material(data, item.NormalizedPath, source,
                source.BeamFrame.HasValue ? "beam" : null, wood: wood);
            var geometry = new Pal5MeshView(source, transform, scroll || source.BeamFrame.HasValue);
            var buffers = UnrealMeshBackend.Prepare(geometry, secondaryFromNormal: LightTerms);
            var indices = geometry.Indices;
            var center = buffers.Center;
            var tile = !_titleBuild && opaque
                ? GetTile(wood ? Layer.Wood : Layer.Object, center.X, center.Z, material)
                : GetTile(wood ? Layer.Wood : Layer.Overlay, 0, 0, material);
            var tangents = BuildTangents(buffers.Positions, buffers.Normals, buffers.Uv, indices);
            FVector2D[] flow = [];
            if (scroll)
            {
                _waterCards++;
                var speed = Pal5MaterialRules.FlowSpeed(source.Flow, source.Material.TextureName);
                flow = new FVector2D[geometry.VertexCount];
                Array.Fill(flow, new FVector2D(speed.X, speed.Y));
            }
            tile.Add(material, buffers.Positions, indices, buffers.Uv, buffers.Normals, tangents, flow,
                buffers.Secondary, colors: buffers.Colors);
            if (!wood) _objectSections++;
        }
        _meshPartCursor = 0;
        return true;
    }

    /// <summary>Bind the disc and the five retail glare textures once per scene.</summary>
    public bool BindSunTextures(Pal5GameData data, UMaterialInstanceDynamic material)
    {
        // Keep these uploads in the normal scene lifetime, including partial
        // failures. Never let an unbound white texture become a full-screen quad.
        foreach (var (parameter, path) in new[]
        {
            ("SunDisc", "/Texture/BuildingP5/ZhuangShi/yd_taiyang_A.dds"),
            ("Glow", "/Texture/sun/flare0.dds"),
            ("Halo", "/Texture/sun/flare2.dds"),
            ("RingA", "/Texture/sun/LensFlare_01.dds"),
            ("RingB", "/Texture/sun/LensFlare_02.dds"),
            ("RingC", "/Texture/sun/LensFlare_03.dds"),
        })
        {
            if (!data.Vfs.Exists(path)) return false;
            try
            {
                var texture = UploadLinearTexture(data, path);
                if (texture == null) return false;
                material.SetTextureParameterValue(new UnrealSharp.Core.FName(parameter), texture);
            }
            catch (IOException error)
            {
                UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] sun texture {path}: {error.Message}");
                return false;
            }
            catch (InvalidDataException error)
            {
                UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] invalid sun texture {path}: {error.Message}");
                return false;
            }
        }
        return true;
    }

    private void BuildSkybox(Pal5GameData data, uint assetId)
    {
        using var measure = Pal5LoadProfile.Measure("Pal5.Load.Sky");
        if (Environment.GetEnvironmentVariable("PAL5_SKYBOX") == "0") return;
        Pal5AssetItem? item = data.FindAsset(assetId);
        if (item == null || !item.FilePath.EndsWith(".dff", StringComparison.OrdinalIgnoreCase)) return;
        StaticModel? model = LoadModel(data, assetId, item.NormalizedPath);
        if (model == null) return;

        _skyActor = UObject.SpawnActor(
            actorType: new TSubclassOf<AActor>(typeof(AActor)),
            spawnTransform: default,
            spawnMethod: ESpawnActorCollisionHandlingMethod.AlwaysSpawn);
        if (_skyActor == null) return;
        // The sky dome follows the eye by its bounds center. The signed
        // environment offset also aligns the background of the scatter pass;
        // the title dome has no env entry, so centre it on the eye.
        Vector3 skyMin = new(float.PositiveInfinity), skyMax = new(float.NegativeInfinity);
        foreach (var part in model.Sections)
        foreach (var vertex in part.Positions)
        {
            skyMin = Vector3.Min(skyMin, vertex);
            skyMax = Vector3.Max(skyMax, vertex);
        }
        Vector3 offset = float.IsFinite(skyMin.X)
            ? (_titleBuild ? -(skyMin + skyMax) * .5f : _environment.Frame.SkyOffset(skyMin, skyMax))
            : Vector3.Zero;
        var sky = new MeshBatch();
        foreach (Pal5StaticSection source in model.Sections)
        {
            var vertices = new List<FVector>(source.Positions.Length);
            var normals = new List<FVector>(source.Positions.Length);
            var uv = new List<FVector2D>(source.Uv.Length);
            for (int i = 0; i < source.Positions.Length; i++)
            {
                Vector3 p = source.Positions[i] + offset;
                Vector3 n = source.Normals[i];
                vertices.Add(Pal5ToUnreal(p.X, p.Y, p.Z));
                normals.Add(Pal5ToUnreal(n.X, n.Y, n.Z));
                uv.Add(new FVector2D(source.Uv[i].X, source.Uv[i].Y));
            }

            UMaterialInterface material = Material(data, item.NormalizedPath, source, "sky").Material;
            sky.Add(material, vertices, source.Triangles, uv, normals);
        }
        if (sky.Sections > 0) Commit(sky, false, _skyActor);
    }

    private int BuildWaterPlanes(Pal5GameData data, Pal5Scene scene)
    {
        using var measure = Pal5LoadProfile.Measure("Pal5.Load.Water");
        if (scene.Env?.WaterPlanes is not { Length: > 0 } planes) return 0;

        UTexture2D? waves = null;
        const string texturePath = "/Texture/shader/wavesbump0.tga";
        if (data.Vfs.Exists(texturePath))
        {
            try { waves = UploadLinearTexture(data, texturePath); }
            catch (InvalidDataException error)
            {
                UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] invalid water wave texture: {error.Message}");
            }
        }

        var water = new MeshBatch();
        int count = 0;
        foreach (Pal5WaterPlane plane in planes)
        {
            if (data.FindAsset(plane.ModelId) is not { } asset ||
                LoadModel(data, plane.ModelId, asset.NormalizedPath) is not { Sections.Count: > 0 } model)
                continue;
            Matrix4x4 transform = plane.Transform(model.Root);
            UMaterialInterface? material = Pal5SurfaceMaterial.CreateWaterPlane(plane, waves);
            if (material == null) continue;
            foreach (Pal5StaticSection source in model.Sections)
            {
                var vertices = new List<FVector>(source.Positions.Length);
                var uv = new List<FVector2D>(source.Positions.Length);
                foreach (Vector3 position in source.Positions)
                {
                    Vector3 transformed = Vector3.Transform(position, transform);
                    vertices.Add(Pal5ToUnreal(transformed.X, transformed.Y, transformed.Z));
                    uv.Add(new FVector2D(position.X * plane.WaveTiling, position.Z * plane.WaveTiling));
                }
                water.Add(material, vertices, source.Triangles, uv);
            }
            count++;
        }
        if (water.Sections > 0) Commit(water, false).TranslucencySortPriority = -1;
        return count;
    }

    public void UpdateSceneMotion(float time)
    {
        _rotors.Update(time);
        UpdateButterflies(time);
        UpdateAnimatedProps(time);
    }

    private void BuildRotor(Pal5GameData data, Pal5Node node, string path, RotorModel rotor, Matrix4x4 transform)
    {
        var batch = new MeshBatch();
        var motion = new Pal5RotorPlacement(node, rotor, transform);
        foreach (Pal5ActorSection section in rotor.Sections)
        {
            if (section.Triangles.Length == 0) continue;
            var source = motion.Geometry(section);
            var buffers = UnrealMeshBackend.Prepare(source);
            var indices = source.Indices;
            var tangents = BuildTangents(buffers.Positions, buffers.Normals, buffers.Uv, indices);
            var material = Material(data, path, new Pal5StaticSection { Material = section.Material, NormalMap = section.Surface.NormalMap }, rigid: true).Material;
            batch.Add(material, buffers.Positions, indices, buffers.Uv, buffers.Normals, tangents);
        }
        if (batch.Sections > 0) _rotors.Attach(Commit(batch, true), motion);
    }

    // Static emitter data only. Time, billboard orientation, size and motion
    // are evaluated by M_Pal5Spray without uploading a new mesh every frame.
    private void BuildSpray(Pal5GameData data, Pal5Node node, string path, List<Pal5Spray> emitters,
        Matrix4x4 transform)
    {
        var vertices = new List<FVector>();
        var indices = new List<int>();
        var uv = new List<FVector2D>();
        var cycle = new List<FVector2D>();
        var sizes = new List<FVector2D>();
        var motion = new List<FVector2D>();
        var colors = new List<FLinearColor>();
        foreach (var drop in Pal5Spray.Sample(node, emitters, transform))
        {
            int first = vertices.Count;
            var p = drop.Position;
            for (int corner = 0; corner < 4; corner++)
            {
                int x = corner & 1, y = corner >> 1;
                vertices.Add(new FVector(p.Z, -p.X + x - 0.5f, p.Y + 0.5f - y));
                uv.Add(new FVector2D(x, y));
                cycle.Add(new FVector2D(drop.Phase, drop.Lifetime));
                sizes.Add(new FVector2D(drop.StartSize, drop.EndSize));
                motion.Add(new FVector2D(drop.Speed, drop.Gravity));
                colors.Add(new FLinearColor(1, 1, 1, drop.Alpha));
            }
            indices.AddRange([first, first + 1, first + 2, first + 2, first + 1, first + 3]);
        }
        var section = new Pal5StaticSection
        {
            Material = new DffMaterial(uint.MaxValue, emitters[0].Texture, "", "", Array.Empty<RwbsChunk>()),
        };
        var material = Material(data, path, section, "spray").Material;
        var spray = new MeshBatch();
        spray.Add(material, vertices, indices, uv, uv1: cycle, uv2: sizes, uv3: motion, colors: colors);
        var mesh = Commit(spray, false);
        mesh.BoundsScale = 3f;
        mesh.TranslucencySortPriority = 2;
        _sprayCount += vertices.Count / 4;
    }

    public void UpdateSky(Vector3 cameraSource)
    {
        _skyActor?.SetActorLocation(Pal5ToUnreal(cameraSource.X, cameraSource.Y, cameraSource.Z));
    }

    // grass_sm samples the shared shadow texture. Its second sampler
    // is not the grass light atlas used by the non-shadow shader.
    private IEnumerable<GrassStep> BuildGrass(Pal5GameData data, Pal5Scene scene)
    {
        var atlases = new Dictionary<int, UTexture2D>();
        float[]? Load(int id, string path, float[] regions)
        {
            var input = new FVector4[regions.Length / 4];
            for (int i = 0; i < input.Length; ++i)
                input[i] = new FVector4(regions[i*4], regions[i*4+1], regions[i*4+2], regions[i*4+3]);
            var texture = _textures.GetAtlas(data, path, input, Pal5Vegetation.MinAlpha,
                Pal5Vegetation.Padding, out var bounds);
            if (texture == null) return null;
            atlases.Add(id, texture);
            for (int i = 0; i < input.Length; ++i)
            {
                regions[i*4] = (float)bounds[i].X;
                regions[i*4+1] = (float)bounds[i].Y;
                regions[i*4+2] = (float)bounds[i].Z;
                regions[i*4+3] = (float)bounds[i].W;
            }
            return regions;
        }

        int sectionIndex = 0, tufts = 0;
        var materials = new Dictionary<int, (UMaterialInterface Solid, UMaterialInterface? Edge)>();
        foreach (var step in Pal5Vegetation.Grass(data, scene, Load,
            warning => UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", warning)))
        {
            if (step.Stage == GrassStage.Patch)
            {
                ++_grassPatchesDone;
                yield return GrassStep.Patch;
                continue;
            }
            if (step.Mesh is { } batch)
            {
                int id = step.TextureId;
                if (!materials.TryGetValue(id, out var pair))
                {
                    var texture = atlases[id];
                    float shade = _environment.GrassShade;
                    var sun = _environment.GrassSun;
                    pair.Solid = Pal5SurfaceMaterial.CreateGrass(texture, shade, sun, edge: false)
                        ?? Pal5SurfaceMaterial.Create("masked", texture);
                    pair.Edge = Pal5SurfaceMaterial.CreateGrass(texture, shade, sun, edge: true);
                    Pal5SurfaceMaterial.ApplyDistanceFog(pair.Solid, scene);
                    if (pair.Edge != null) Pal5SurfaceMaterial.ApplyDistanceFog(pair.Edge, scene);
                    materials.Add(id, pair);
                }
                var grass = UnrealMeshBackend.Vegetation(batch, pair.Solid, pair.Edge);
                sectionIndex += grass.Sections;
                tufts += batch.Count / 3;
                _grassMeshes.Add(Commit(grass, Environment.GetEnvironmentVariable("PAL5_GRASS_SHADOWS") != "0"));
            }
            yield return GrassStep.Upload;
        }
        UnrealSharp.Log.UnrealLogger.Log("Pal5", $"[pal5] authored grass: {tufts} tufts, {sectionIndex} sections");
    }

    private void UploadTreeBatch(Pal5GameData data, string atlas, VegetationMesh batch)
    {
        var texture = _textures.Get(data, data.ResolveTexturePath(string.Empty, atlas)).Texture;
        if (texture == null) return;
        var material = Pal5SurfaceMaterial.Create("tree", texture);
        Pal5SurfaceMaterial.ApplyDistanceFog(material, _buildScene);
        material.SetVectorParameterValue(new UnrealSharp.Core.FName("ToSun"), Basis(_environment.TreeSun));
        material.SetVectorParameterValue(new UnrealSharp.Core.FName("ShadowRight"), Basis(_shadowRight));
        material.SetVectorParameterValue(new UnrealSharp.Core.FName("ShadowUp"), Basis(_shadowUp));
        var leaves = UnrealMeshBackend.Vegetation(batch, material);
        var mesh = Commit(leaves, true);
        mesh.BoundsScale = 1.25f;
        _trees.Add(mesh);
        UnrealSharp.Log.UnrealLogger.Log("Pal5", $"[pal5] canopy {atlas}: {batch.Count} cards");

        static FLinearColor Basis(Vector3 v) => new(v.Z, -v.X, v.Y, 0f);
    }

    private StaticModel? LoadModel(Pal5GameData data, uint assetId, string modelPath)
    {
        if (_models.TryGetValue(assetId, out StaticModel? cached)) return cached;
        long start = Stopwatch.GetTimestamp();
        try { return ReadModel(data, assetId, modelPath); }
        finally
        {
            long elapsed = Stopwatch.GetTimestamp() - start;
            _stats.ModelTicks += elapsed;
            _stats.MaxModelTicks = Math.Max(_stats.MaxModelTicks, elapsed);
        }
    }

    private StaticModel? ReadModel(Pal5GameData data, uint assetId, string modelPath)
    {
        using var measure = Pal5LoadProfile.Measure("Pal5.Load.Dff", modelPath);
        try
        {
            var source = Pal5ModelReader.Read(data, assetId, _titleBuild);
            var model = source == null ? null : new StaticModel(source);
            _models[assetId] = model!;
            return model;
        }
        catch (Exception error)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5",
                $"[pal5] cannot parse model {assetId} '{modelPath}': {error.Message}");
            _models[assetId] = null!;
            return null;
        }
    }

    private UTexture2D? LoadNormalTexture(Pal5GameData data, string modelPath, string textureName, string? declared)
    {
        if (declared != null) return Lookup(declared);
        if (string.IsNullOrEmpty(textureName)) return null;
        string lower = textureName.ToLowerInvariant();
        if (lower.EndsWith("_nrm") || lower.EndsWith("_n")) return null;
        string normalized = textureName.Replace('\\', '/');
        if (normalized.StartsWith("Texture/", StringComparison.OrdinalIgnoreCase))
            normalized = normalized[8..];
        // A material may intentionally use another atlas's normal map.
        // Only try legacy suffixes if there is no MatFX binding.
        return Lookup(normalized + "_NRM") ?? Lookup(normalized + "_N");

        UTexture2D? Lookup(string candidate)
        {
            string? path;
            using (Pal5LoadProfile.Measure("Pal5.Load.NormalPath", candidate))
                path = data.ResolveTexturePath(modelPath, candidate);
            if (path == null) return null;
            if (!_normalTextures.TryGetValue(path, out var texture))
            {
                try { texture = UploadLinearTexture(data, path); }
                catch (Exception error) when (error is InvalidDataException or FileNotFoundException)
                {
                    texture = null;
                }
                _normalTextures[path] = texture;
            }
            return texture;
        }
    }

    private UTexture2D? UploadLinearTexture(Pal5GameData data, string path)
    {
        using var measure = Pal5LoadProfile.Measure("Pal5.Load.LinearTexture", path);
        var texture = Pal5NativeTexture.Load(data, path, out _, new() { EncodeLinear = true });
        if (texture != null) _ownedTextures.Add(texture);
        return texture;
    }

    private string? SurfacePath(Pal5GameData data, string modelPath, string textureName)
    {
        using var measure = Pal5LoadProfile.Measure("Pal5.Load.SurfacePath", textureName);
        if (textureName.Length == 0) return null;
        if (_titleBuild)
        {
            string title = $"/Texture/load/xianjianwu/{textureName}.dds";
            if (data.Vfs.Exists(title)) return title;
        }
        return data.ResolveTexturePath(modelPath, textureName);
    }

    private Pal5TextureInfo LoadSurfaceTexture(Pal5GameData data, string modelPath, string textureName) =>
        _textures.Get(data, SurfacePath(data, modelPath, textureName));

    private (UMaterialInterface Material, bool Scroll, bool Opaque) Material(Pal5GameData data, string modelPath,
        Pal5StaticSection section, string? forceVariant = null, bool wood = false, bool rigid = false)
    {
        using var measure = Pal5LoadProfile.Measure("Pal5.Load.Material", modelPath);
        string textureName = section.Material.TextureName;
        string cacheKey = textureName + "|" + section.Material.AlphaTextureName + (section.Tint.Length > 0 ? "|uv" : "");
        var key = (modelPath, cacheKey, forceVariant ?? (wood ? "wood" : rigid ? "rigid" : string.Empty), section.NormalMap);
        // A prepared MID may not yet be bound to a component when UE GC runs.
        if (_materials.TryGetValue(key, out var cached) && cached.Material.IsValid()) return cached;

        Pal5TextureInfo info = LoadSurfaceTexture(data, modelPath, textureName);
        string variant = forceVariant ?? "surface";
        bool titleFlow = section.Tint.Length != 0;
        bool scroll = variant == "surface" && (titleFlow || Pal5MaterialRules.IsWaterCard(textureName, info.Cutout, info.Translucent));
        // Effect meshes (Effect/... .dff) use continuous alpha for glows,
        // scans and rune rings. The native decoder flags any texel below 128 as a
        // cutout, which turned e.g. shushan's saomiaoguang disc into a hard
        // white ring instead of a translucent halo. Prefer alpha blending
        // for effect textures that carry real alpha.
        bool isEffect = modelPath.Contains("Effect/", StringComparison.OrdinalIgnoreCase) ||
                        modelPath.Contains("Effect\\", StringComparison.OrdinalIgnoreCase) ||
                        modelPath.Contains("jiemiantexiao", StringComparison.OrdinalIgnoreCase);
        if (variant == "surface")
        {
            if (titleFlow) variant = section.ScanUv.Length > 0 ? "titleScan" : "titleFlow";
            else if (scroll) variant = "falls";
            else if (isEffect && info.Texture != null && info.Cutout) variant = "translucent";
            else if (_titleBuild && info.Texture != null && info.Cutout) variant = "translucent";
            else if (section.Material.AlphaTextureName.Length > 0 || info.Cutout) variant = "masked";
            else if (info.Translucent) variant = "translucent";
        }

        UTexture2D? normal = variant == "surface" || (variant == "masked" && section.NormalMap != null)
            ? LoadNormalTexture(data, modelPath, textureName, section.NormalMap) : null;
        var material = Pal5SurfaceMaterial.Create(variant, info.Texture, normal);
        if (variant == "titleScan" && LoadSurfaceTexture(data, modelPath, "xingxiangtu").Texture is { } stars)
            material.SetTextureParameterValue(new UnrealSharp.Core.FName("Stars"), stars);
        if (variant is "surface" or "masked")
        {
            // The canopy darkens the trunk almost everywhere. Use a softer
            // display-to-linear conversion for bark than for the ground.
            Vector3 ambient = wood
                ? Vector3.Lerp(_sceneAmbient, Vector3.SquareRoot(Vector3.Max(_sceneAmbient, Vector3.Zero)), 0.4f)
                : _sceneAmbient;
            Pal5SurfaceMaterial.ApplySceneLight(material, rigid ? _rigidAmbient : ambient, rigid ? Vector3.Zero : _sceneFill);
            Pal5SurfaceMaterial.ApplyDistanceFog(material, _buildScene);
        }
        return _materials[key] = (material, scroll, variant is "surface" or "masked");
    }

    public void Clear()
    {
        ClearStaticMeshes();
        FollowCamera.Clear();
        _objectMeshes.Clear();
        _terrainMeshes.Clear();
        _tileCount = 0;
        ReleasePendingMaterials();
        _tiles.Clear();
        _pendingTiles.Clear();
        if (_skyActor is { } skyActor && skyActor.IsValid()) skyActor.DestroyActor();
        _skyActor = null;
        _grassMeshes.Clear();
        _trees.Clear();
        _treeBatches.Clear();
        _environment = Pal5Environment.Empty;
        _grassSteps?.Dispose();
        _grassSteps = null;
        _rotors.Clear();
        ClearButterflies();
        ClearAnimatedProps();
        _waterCards = _sprayCount = 0;
        _buildPhase = BuildPhase.Idle;
        _buildData = null;
        _buildScene = null;
        _tileMixer?.ReleaseMixer();
        _tileMixer = null;
        _buildPatches.Clear();
        _buildNodes.Clear();
        _buildPatchCursor = 0;
        _buildNodeCursor = 0;
        _buildPartCursor = 0;
        _meshPartCursor = 0;
        BuildProgress = 0f;
        BuildDetail = string.Empty;
        foreach (UTexture2D texture in _ownedTextures)
        {
            UPal3AssetHelper.ReleaseTransientAsset(texture);
        }

        // Retire after the native render fence, before the next map has
        // accumulated another full set of uncompressed textures.
        bool collect = TotalTextures != 0;
        _textures.Clear();
        if (collect) UPal3AssetHelper.RequestTransientAssetCollection();
        _ownedTextures.Clear();
        _splats.Clear();
        _weightMaps.Clear();
        WeightsReused = 0;
        _terrainTextures.Clear();
        _normalTextures.Clear();
        _materials.Clear();
        _models.Clear();
        _terrainSections = 0;
        _objectSections = 0;
    }

    public void Dispose()
    {
        Clear();
        _textures.Dispose();
    }

    // PAL5 is Y-up and faces +Z; reflect the horizontal axis for UE's Z-up basis.
    internal static FVector Pal5ToUnreal(float x, float y, float z) => new(z, -x, y);

    internal static float Pal5Yaw(float x, float z) => -MathF.Atan2(x, z) * (180f / MathF.PI);

    private sealed class StaticModel(Pal5StaticModel data)
    {
        public Vector3 Root => data.Root;
        public List<Pal5StaticSection> Sections => data.Sections;
        public List<Pal5TreeCard> Cards => data.Cards;
        public List<Pal5Spray> Spray => data.Spray;
        public RotorModel? Rotor => data.Rotor;
        public AnimatedPropModel? AnimatedProp => data.AnimatedProp;
    }
}
