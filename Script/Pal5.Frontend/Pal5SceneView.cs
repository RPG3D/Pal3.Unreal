namespace ManagedSharpDemo;

using System.Numerics;
using System.Diagnostics;
using Pal.SceneRuntime;
using Pal4.Core.Formats;
using Pal5.Core.Formats;
using Pal5.Core.Game;
using UnrealSharp;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.SharpDemo;
using UnrealSharp.RuntimeAssets;

/// <summary>Terrain, placed objects and skybox for one PAL5 map.</summary>
internal sealed partial class Pal5SceneView : IDisposable
{
    private readonly AActor _owner;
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
    private readonly Dictionary<byte[], UTexture2D> _weightMaps = new(new WeightComparer());
    public int WeightsReused { get; private set; }
    private readonly Dictionary<string, TreeBatch> _treeBatches = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<UStaticMeshComponent> _trees = new();
    private readonly List<UStaticMeshComponent> _objectMeshes = new();
    private readonly List<UStaticMeshComponent> _terrainMeshes = new();
    private Vector3 _shadowRight;
    private Vector3 _shadowUp;
    private Vector3 _directRay;
    private Vector3 _shadowRay;
    private Vector3 _sceneAmbient;
    private Vector3 _rigidAmbient;
    private Vector3 _sceneFill;
    private float _directStrength;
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
    private readonly List<(UStaticMeshComponent Mesh, float Yaw, float Rate)> _rotors = new();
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
    public string LoadStats => _stats.Describe() + $" budgetMs={LoadBudgetMs} tiles={_tileCount} " + StaticMeshStats;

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
        _directRay = envScene.Env?.SunRay ?? -Vector3.UnitY;
        _shadowRay = envScene.Env?.ShadowRay ?? _directRay;
        float yaw = (envScene.Env?.SunAzimuth ?? 0f) * MathF.PI / 180f;
        _shadowRight = new Vector3(MathF.Cos(yaw), 0f, -MathF.Sin(yaw));
        _shadowUp = Vector3.Cross(_shadowRay, _shadowRight);
        _directStrength = Math.Clamp(envScene.Info?.DLit ?? 0.6f, 0f, 2f);
        Vector3 ambient = envScene.Env?.Ambient ?? Vector3.One;
        float factor = Math.Clamp(envScene.Info?.Ambient ?? 0.65f, 0f, 1f);
        _sceneAmbient = ambient * factor;
        _rigidAmbient = ambient * 0.8f;
        _sceneFill = ambient * (1f - factor);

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
        BuildSkybox(data, 2023, null);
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
        _directRay = scene.Env?.SunRay ?? -Vector3.UnitY;
        _shadowRay = scene.Env?.ShadowRay ?? _directRay;
        float yaw = (scene.Env?.SunAzimuth ?? 0f) * MathF.PI / 180f;
        _shadowRight = new Vector3(MathF.Cos(yaw), 0f, -MathF.Sin(yaw));
        _shadowUp = Vector3.Cross(_shadowRay, _shadowRight);
        _directStrength = Math.Clamp(scene.Info?.DLit ?? 0.6f, 0f, 2f);
        Vector3 ambient = scene.Env?.Ambient ?? Vector3.One;
        float factor = Math.Clamp(scene.Info?.Ambient ?? 0.65f, 0f, 1f);
        float exposure = MathF.Sqrt(MathF.Max(ambientScale, 0f));
        _sceneAmbient = ambient * (factor * exposure);
        // The rigid skin draw uses 0.8 * environment RGB (13445876 c4).
        _rigidAmbient = ambient * (0.8f * exposure);
        _sceneFill = ambient * (1f - factor);
        float cull = float.TryParse(Environment.GetEnvironmentVariable("PAL5_CULL_DISTANCE"),
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture,
            out float configured) && configured > 0f ? configured : 20000f;

        _grassPatchCount = 0;
        _grassPatchesDone = 0;
        _grassBuildFrames = 0;
        _grassMaxStepMs = 0;
        bool grassEnabled = Environment.GetEnvironmentVariable("PAL5_GRASS_BLADES") != "0";
        bool terrainEnabled = Environment.GetEnvironmentVariable("PAL5_TERRAIN") != "0";
        bool objectsEnabled = Environment.GetEnvironmentVariable("PAL5_OBJECTS") != "0";
        _buildPatches.Clear();
        foreach (Pal5MapBlock block in scene.Blocks)
        {
            foreach (Pal5TerrainPatch patch in block.Terrain.Patches)
            {
                if (grassEnabled && patch.Grass.Length > 0 &&
                    !patch.Heights.All(h => h <= -4000f)) _grassPatchCount++;
                if (!terrainEnabled) continue;
                if (patch.Heights.All(h => h == 0f) && patch.MinX == 0f && patch.MinZ == 0f) continue;
                // The title shushan block stores the -5000 "empty" sentinel in
                // every vertex. Building those patches drew green slabs far
                // below the floating peaks (visible with PAL5_OBJECTS=0).
                if (patch.Heights.All(h => h <= -4000f)) continue;
                _buildPatches.Add((block, patch));
            }
        }

        _buildNodes.Clear();
        if (objectsEnabled)
        {
            foreach (Pal5Node node in scene.Nod.Nodes)
            {
                if (Vector3.Distance(new Vector3(node.Position.X, 0, node.Position.Z),
                        new Vector3(3000, 0, 4000)) > cull) continue;
                _buildNodes.Add(node);
            }
        }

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
                FinishCameraIndex();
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
            if (Environment.GetEnvironmentVariable("PAL5_DISABLE_SKY") != "1" &&
                _buildScene.Env?.SkyboxAssetId is uint skyboxId)
                BuildSkybox(_buildData, skyboxId, _buildScene.Env?.SkyHeight);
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
    private sealed class WeightComparer : IEqualityComparer<byte[]>
    {
        public bool Equals(byte[]? x, byte[]? y) => x.AsSpan().SequenceEqual(y);
        public int GetHashCode(byte[] bytes)
        {
            var hash = new HashCode();
            hash.AddBytes(bytes);
            return hash.ToHashCode();
        }
    }

    private UTexture2D? GetWeightMap(byte[] pixels)
    {
        if (_weightMaps.TryGetValue(pixels, out var cached))
        {
            WeightsReused++;
            return cached;
        }
        var texture = UPal3AssetHelper.CreateMippedTextureFromRgba(
            Pal5TerrainTexture.WeightSize, Pal5TerrainTexture.WeightSize, pixels);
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
        if (splat && Pal5TerrainTexture.BuildSplat(block, patch) is { } splatData)
        {
            UTexture2D? weights = GetWeightMap(splatData.Weights);
            if (weights != null)
            {
                // Lighting is fixed per map. UV scale and prelight live in the
                // vertices, so identical ordered layers and masks share a MID.
                var ids = splatData.Layers;
                var key = (weights, ids[0], ids[1], ids[2], ids[3]);
                if (!_splats.TryGetValue(key, out material))
                {
                    var layers = new UTexture2D?[4];
                    for (int i = 0; i < 4; i++) layers[i] = LoadTerrainTexture(data, ids[i]);
                    material = Pal5SurfaceMaterial.CreateTerrainSplat(layers, weights, _sceneAmbient, _sceneFill,
                        _directStrength, _buildScene?.Env?.SunColor ?? Vector3.One);
                    if (material != null)
                    {
                        Pal5SurfaceMaterial.ApplyDistanceFog(material, _buildScene);
                        _splats.Add(key, material);
                    }
                }
                usedSplat = material != null;
                splatLayers = splatData.Layers;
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

        bool smoothNormals = Environment.GetEnvironmentVariable("PAL5_TERRAIN_SMOOTH_NORMALS") == "1";
        var vertices = new List<FVector>(289);
        var normals = new List<FVector>(289);
        var uv = new List<FVector2D>(289);
        var uv1 = new List<FVector2D>(289);
        var lighting = new List<FVector2D>(289);
        var indices = new List<int>(16 * 16 * 6);
        for (int row = 0; row < 17; row++)
        {
            for (int col = 0; col < 17; col++)
            {
                int v = row * 17 + col;
                float x = patch.MinX + col * 20f;
                float z = patch.MinZ + row * 20f;
                vertices.Add(Pal5ToUnreal(x, patch.Heights[v], z));
                Vector3 n = smoothNormals ? SmoothNormal(patch, col, row) : patch.Normals[v];
                normals.Add(Pal5ToUnreal(n.X, n.Y, n.Z));
                // For splats pass the two cosines separately, so the shader
                // can convert display-space sunlight before UE applies shadows.
                lighting.Add(usedSplat ? new FVector2D(MathF.Max(-Vector3.Dot(n, _directRay), 0f),
                    MathF.Max(-Vector3.Dot(n, _shadowRay), 0.1f)) : LightTerms(n));
                // Retail layer UVs have swapped axes and repeat per patch.
                // The CPU-composited fallback already has that transform baked in.
                float u = col / 16f;
                float vCoord = row / 16f;
                float repeat = block.Terrain.LayerRepeat;
                uv.Add(usedSplat ? new FVector2D(vCoord * repeat, u * repeat) : new FVector2D(u, vCoord));
                const float edgeInset = 0.5f / 512f;
                uv1.Add(new FVector2D(Math.Clamp(u, edgeInset, 1f - edgeInset),
                    Math.Clamp(vCoord, edgeInset, 1f - edgeInset)));
            }
        }

        for (int row = 0; row < 16; row++)
        {
            for (int col = 0; col < 16; col++)
            {
                int tl = row * 17 + col;
                int tr = tl + 1;
                int bl = tl + 17;
                int br = bl + 1;
                indices.Add(tl); indices.Add(bl); indices.Add(tr);
                indices.Add(tr); indices.Add(bl); indices.Add(br);
            }
        }

        var colors = new List<FLinearColor>(Pal5TerrainFile.PatchVertices);
        if (Environment.GetEnvironmentVariable("PAL5_TERRAIN_VCOLOR") != "0")
        {
            foreach (uint packed in patch.BakedColors)
            {
                colors.Add(new FLinearColor(
                    ((packed >> 16) & 0xff) / 255f,
                    ((packed >> 8) & 0xff) / 255f,
                    (packed & 0xff) / 255f,
                    1f));
            }

        }
        GetTile(Layer.Terrain, patch.MinX, patch.MinZ, material)
            .Add(material, vertices, indices, uv, normals, uv1: uv1, uv2: lighting, colors: colors);
        _terrainSections++;
    }

    /// <summary>Central-difference normal from the patch heightfield (PAL5 Y-up).</summary>
    private static Vector3 SmoothNormal(Pal5TerrainPatch patch, int col, int row)
    {
        int left = Math.Max(0, col - 1), right = Math.Min(16, col + 1);
        int top = Math.Max(0, row - 1), bottom = Math.Min(16, row + 1);
        float dx = (patch.Heights[row * 17 + right] - patch.Heights[row * 17 + left]) /
                   ((right - left) * 20f);
        float dz = (patch.Heights[bottom * 17 + col] - patch.Heights[top * 17 + col]) /
                   ((bottom - top) * 20f);
        var n = new Vector3(-dx, 1f, -dz);
        return n.LengthSquared() > 1e-8f ? Vector3.Normalize(n) : new Vector3(0f, 1f, 0f);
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
        if (ButterflyFlapPath(item.NormalizedPath) != null) return true;
        StaticModel? model = LoadModel(data, node.AssetId, item.NormalizedPath);
        if (model == null) return true;

        // NOD scale is relative to the DFF root. Scaling the root itself
        // puts the banks below the waterline on downscaled rock instances.
        Matrix4x4 nodeMatrix = Pal5DffUtil.NodeMatrix(node.Position, node.Scale, node.RotationDegrees, model.Root);
        bool wood = false;
        if (model.Cards.Count > 0)
        {
            Matrix4x4 rotation = Pal5TreeCard.Rotation(node);
            if (_meshPartCursor == 0) AddTreeCards(node, model.Cards, rotation);
            // Buildings can embed leaves next to walls and waterfalls. Only
            // dedicated vegetation scales its trunk around the crown's root.
            if (item.NormalizedPath.Contains("/zhiwu/", StringComparison.OrdinalIgnoreCase))
            {
                nodeMatrix = model.Cards[0].TreeTransform(node, rotation);
                wood = true;
            }
        }

        if (!_titleBuild && _meshPartCursor == 0)
        {
            if (item.NormalizedPath.Contains("/zhiwu/", StringComparison.OrdinalIgnoreCase))
                AddCameraPlant(model, nodeMatrix);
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
            StaticSection source = model.Sections[_meshPartCursor++];
            if (source.Triangles.Length == 0) continue;
            // Beam quads are scaled along their own axes before the DFF frame.
            // Keep their frame until instancing instead of baking it into the mesh.
            Matrix4x4 transform = source.BeamFrame is { } frame
                ? Matrix4x4.CreateScale(node.Scale) * frame * Pal5TreeCard.Rotation(node) *
                  Matrix4x4.CreateTranslation(node.Position)
                : nodeMatrix;
            var vertices = new List<FVector>(source.Positions.Length);
            var normals = new List<FVector>(source.Positions.Length);
            var uv = new List<FVector2D>(source.Uv.Length);
            var lighting = new List<FVector2D>(source.Positions.Length);
            // Some DFF frames have a remote pivot. Bin whole sections by
            // transformed bounds, never by the NOD origin or a single vertex.
            Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
            for (int i = 0; i < source.Positions.Length; i++)
            {
                Vector3 p = Vector3.Transform(source.Positions[i], transform);
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
                Vector3 n = Vector3.TransformNormal(source.Normals[i], transform);
                if (n.LengthSquared() > 1e-8f) n = Vector3.Normalize(n);
                vertices.Add(Pal5ToUnreal(p.X, p.Y, p.Z));
                normals.Add(Pal5ToUnreal(n.X, n.Y, n.Z));
                lighting.Add(source.ScanUv.Length == 0 ? LightTerms(n)
                    : new FVector2D(source.ScanUv[i].X, source.ScanUv[i].Y));
                uv.Add(new FVector2D(source.Uv[i].X, source.Uv[i].Y));
            }

            IList<int> indices = source.Triangles;
            if (transform.GetDeterminant() < 0f)
            {
                var flipped = new List<int>(indices);
                for (int i = 0; i < flipped.Count; i += 3)
                    (flipped[i + 1], flipped[i + 2]) = (flipped[i + 2], flipped[i + 1]);
                indices = flipped;
            }

            var (material, scroll, opaque) = Material(data, item.NormalizedPath, source,
                source.BeamFrame.HasValue ? "beam" : null, wood: wood);
            // Keep translucent cards in their original order and sorting group.
            var center = (min + max) * 0.5f;
            var tile = !_titleBuild && opaque
                ? GetTile(wood ? Layer.Wood : Layer.Object, center.X, center.Z, material)
                : GetTile(wood ? Layer.Wood : Layer.Overlay, 0, 0, material);
            List<FVector4> tangents = BuildTangents(vertices, normals, uv, indices);
            FVector2D[] flow = [];
            FLinearColor[] colors = [];
            if (scroll)
            {
                _waterCards++;
                bool fast = source.Material.TextureName.Contains("pubu", StringComparison.OrdinalIgnoreCase) ||
                            source.Material.TextureName.Contains("water", StringComparison.OrdinalIgnoreCase);
                Vector2 speed = source.Flow ?? (fast ? new Vector2(0.06f, 0.16f) : new Vector2(0.025f, 0.012f));
                flow = new FVector2D[vertices.Count];
                Array.Fill(flow, new FVector2D(speed.X, speed.Y));
            }
            if (scroll || source.BeamFrame.HasValue)
            {
                colors = new FLinearColor[vertices.Count];
                for (int i = 0; i < colors.Length; i++)
                {
                    Vector3 tint = source.Tint.Length == 0 ? Vector3.One : source.Tint[i];
                    colors[i] = new FLinearColor(tint.X, tint.Y, tint.Z,
                        source.Alpha.Length == 0 ? 1f : source.Alpha[i] / 255f);
                }
            }
            tile.Add(material, vertices, indices, uv, normals, tangents, flow, lighting, colors: colors);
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

    private void BuildSkybox(Pal5GameData data, uint assetId, int? skyHeight)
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
            ? Vector3.UnitY * (skyHeight ?? 0) - (skyMin + skyMax) * 0.5f
            : Vector3.Zero;
        var sky = new MeshBatch();
        foreach (StaticSection source in model.Sections)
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
            foreach (StaticSection source in model.Sections)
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
        foreach (var rotor in _rotors)
            rotor.Mesh.SetWorldRotation(new FRotator(time * rotor.Rate % 360f, rotor.Yaw, 0), false, out _, true);
        UpdateButterflies(time);
        UpdateAnimatedProps(time);
    }

    private sealed record Rotor(Vector3 Pivot, float Rate, Pal5ActorSection[] Sections);
    private sealed record AnimatedProp(Pal5ActorModel Model, Pal4Animation Clip, float Speed, bool Loop, Vector3 Root);

    private static (Rotor? Rotor, AnimatedProp? Animated) ReadPropAnimation(
        Pal5GameData data, Pal5AssetItem item, byte[] bytes, Vector3 root)
    {
        if (item.PropAnimationPath is not { } path ||
            !(path.StartsWith("BuildingP5/", StringComparison.OrdinalIgnoreCase) ||
              path.StartsWith("BuildingP5W/", StringComparison.OrdinalIgnoreCase)) ||
            !data.Vfs.Exists("/Model/" + path)) return default;
        try
        {
            var clip = Pal4Animation.Read(data.Vfs.ReadAllBytes("/Model/" + path));
            var model = Pal5ActorModel.Read(bytes);
            float speed = item.PropAnimation?.Speed ?? 1f;
            if (model.TryReadRotor(clip, out var pivot, out float rate))
                return (new Rotor(pivot, rate * speed, model.Sections.Where(s => s.IsSkinned).ToArray()), null);
            if (model.Sections.Count == 0) return default;
            bool loop = item.PropAnimation?.Loop ?? true;
            model.Sample(clip, 0f);
            return (null, new AnimatedProp(model, clip, speed, loop, root));
        }
        catch (InvalidDataException) { /* Unsupported prop animation. Keep the static model. */ }
        return default;
    }

    private void BuildRotor(Pal5GameData data, Pal5Node node, string path, Rotor rotor, Matrix4x4 transform)
    {
        var batch = new MeshBatch();
        Vector3 pivot = Vector3.Transform(rotor.Pivot, transform);
        // PAL +Z becomes UE +X, so negative PAL X rotation increases UE pitch.
        bool spin = node.RotationDegrees.X == 0 && node.RotationDegrees.Z == 0 &&
                    MathF.Abs(node.Scale.Y - node.Scale.Z) < 0.0001f;
        if (spin) transform = Matrix4x4.CreateScale(node.Scale);
        foreach (Pal5ActorSection section in rotor.Sections)
        {
            var vertices = new List<FVector>(section.Positions.Length);
            var normals = new List<FVector>(section.Positions.Length);
            var uv = new List<FVector2D>(section.Positions.Length);
            for (int i = 0; i < section.Positions.Length; i++)
            {
                Vector3 p = Vector3.TransformNormal(section.Positions[i] - rotor.Pivot, transform);
                Vector3 n = Vector3.Normalize(Vector3.TransformNormal(section.Normals[i], transform));
                vertices.Add(Pal5ToUnreal(p.X, p.Y, p.Z));
                normals.Add(Pal5ToUnreal(n.X, n.Y, n.Z));
                uv.Add(new FVector2D(section.Uv[i].X, section.Uv[i].Y));
            }
            var tangents = BuildTangents(vertices, normals, uv, section.Triangles);
            var material = Material(data, path, new StaticSection { Material = section.Material, NormalMap = section.Surface.NormalMap }, rigid: true).Material;
            batch.Add(material, vertices, section.Triangles, uv, normals, tangents);
        }
        if (batch.Sections == 0) return;
        var mesh = Commit(batch, true, placement: new FTransform(FQuat.Identity, Pal5ToUnreal(pivot.X, pivot.Y, pivot.Z)));
        if (spin)
        {
            _rotors.Add((mesh, -node.RotationDegrees.Y, rotor.Rate));
            mesh.SetWorldRotation(new FRotator(0, -node.RotationDegrees.Y, 0), false, out _, true);
        }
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
        var rng = new Random((int)node.Id);
        float RandomSigned() => 2f * rng.NextSingle() - 1f;
        float scale = MathF.Abs(node.Scale.Y);
        foreach (Pal5Spray emitter in emitters)
        {
            Matrix4x4 frame = emitter.Frame * transform;
            for (int i = 0; i < emitter.Count; i++)
            {
                var offset = new Vector3(RandomSigned(), RandomSigned(), RandomSigned()) * emitter.Box * 0.5f;
                Vector3 p = Vector3.Transform(offset, frame);
                float lifetime = emitter.Life + emitter.LifeSpread * RandomSigned();
                float speed = emitter.Velocity + emitter.Spread * RandomSigned();
                float phase = rng.NextSingle();
                int first = vertices.Count;
                for (int corner = 0; corner < 4; corner++)
                {
                    int x = corner & 1, y = corner >> 1;
                    vertices.Add(new FVector(p.Z, -p.X + x - 0.5f, p.Y + 0.5f - y));
                    uv.Add(new FVector2D(x, y));
                    cycle.Add(new FVector2D(phase, lifetime));
                    // Particle widths stay in world units even on scaled NOD instances.
                    sizes.Add(new FVector2D(emitter.StartSize, emitter.EndSize));
                    motion.Add(new FVector2D(speed * scale, emitter.Gravity));
                    colors.Add(new FLinearColor(1, 1, 1, emitter.Alpha));
                }
                indices.AddRange([first, first + 1, first + 2, first + 2, first + 1, first + 3]);
            }
        }
        var section = new StaticSection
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

    private static bool IsWaterCard(string name, Pal5TextureInfo info)
    {
        // "shuiche" (waterwheel) and "tiejiangpu" (smithy) are ordinary props.
        // Require transparent artwork and a water-specific token with an optional numeric suffix.
        if (!info.Cutout && !info.Translucent) return false;
        foreach (string token in name.ToLowerInvariant().Split('_'))
        {
            int end = token.Length;
            while (end > 0 && char.IsAsciiDigit(token[end - 1])) end--;
            if (token[..end] is "pubu" or "shuilongpubu" or "shui" or "shuilongshui" or
                "water" or "liushui" or "hailang" or "bowen" or "shuibowen") return true;
        }
        return false;
    }

    public void UpdateSky(Vector3 cameraSource)
    {
        _skyActor?.SetActorLocation(Pal5ToUnreal(cameraSource.X, cameraSource.Y, cameraSource.Z));
    }

    // grass_sm samples the shared shadow texture. Its second sampler
    // is not the grass light atlas used by the non-shadow shader.
    private IEnumerable<GrassStep> BuildGrass(Pal5GameData data, Pal5Scene scene)
    {
        const int maxTuftsPerMesh = 2048;
        var atlases = new Dictionary<int, (UTexture2D? Texture, GrassSlice[] Frames)>();
        Pal5GrassRandom? grassRandom = Pal5GrassRandom.Load(data.Vfs);
        if (grassRandom == null)
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", "[pal5] grass randommap missing; using hash fallback");
        int sectionIndex = 0;
        int tufts = 0;
        float sunlight = MathF.Max(-_shadowRay.Y, 0f) * _directStrength;
        float shade = Math.Clamp(scene.Info?.Ambient ?? 0.65f, 0f, 1f);
        // Square the display-space floor. UE adds the sun term in linear space.
        float floor = shade * shade;
        float sunGain = sunlight > 0f ? (1f - floor) / sunlight : 0f;
        foreach (Pal5MapBlock block in scene.Blocks)
        {
            var sections = new Dictionary<int, List<GrassSection>>();
            foreach (Pal5TerrainPatch patch in block.Terrain.Patches)
            {
                if (patch.Grass.Length == 0) continue;
                if (patch.Heights.All(h => h <= -4000f)) continue;
                int textureId = patch.GrassTextureId;
                if (data.Config.GrassTextures.TryGetValue(textureId, out Pal5GrassTexture? art) &&
                    !atlases.ContainsKey(textureId))
                {
                    atlases[textureId] = LoadGrassArt(data, art);
                    yield return GrassStep.Upload;
                }

                _grassPatchesDone++;
                if (art == null || atlases[textureId].Texture == null)
                {
                    yield return GrassStep.Patch;
                    continue;
                }

                if (!sections.TryGetValue(textureId, out var batches))
                {
                    batches = new List<GrassSection>();
                    sections.Add(textureId, batches);
                }
                if (batches.Count == 0 || batches[^1].Vertices.Count / 12 + patch.Grass.Length > maxTuftsPerMesh)
                    batches.Add(new GrassSection());
                GrassSection section = batches[^1];

                uint seed = Hash((uint)(int)patch.MinX, (uint)(int)patch.MinZ, (uint)scene.MapId);
                for (int i = 0; i < patch.Grass.Length; i++)
                {
                    Pal5GrassPlacement placement = patch.Grass[i];
                    if (placement.Frame >= art.Frames.Count) continue;
                    Pal5GrassFrame frame = art.Frames[placement.Frame];
                    if (frame.HalfWidth <= 0f || frame.Height <= 0f) continue;

                    // Retail picks the tuft offsets from randommap.tga (alpha
                    // bytes at 4 * vertex): X/Z jitter, height and yaw. The
                    // jitter range is (rand - 0.5) * 10 (±5), not a full cell.
                    float jitterX, jitterZ, heightRandom, yawRandom;
                    if (grassRandom == null || !grassRandom.TryGet(placement.Vertex,
                            out jitterX, out jitterZ, out heightRandom, out yawRandom))
                    {
                        uint salt = Hash(seed, (uint)placement.Vertex, (uint)i);
                        jitterX = Frac(Hash(salt, 41, 7));
                        jitterZ = Frac(Hash(salt, 53, 11));
                        heightRandom = Frac(Hash(salt, 5, 9));
                        yawRandom = Frac(Hash(salt, 7, 3));
                    }
                    const float cell = Pal5TerrainFile.CellWorldSize;
                    float jitterRange = cell * 0.5f;
                    float x = patch.MinX + placement.Vertex % Pal5TerrainFile.PatchEdge * cell +
                              (jitterX - 0.5f) * jitterRange;
                    float z = patch.MinZ + placement.Vertex / Pal5TerrainFile.PatchEdge * cell +
                              (jitterZ - 0.5f) * jitterRange;
                    FVector root = Pal5ToUnreal(x, patch.Heights[placement.Vertex] - 4f, z);
                    float yaw = yawRandom * MathF.Tau;
                    float windWeight = Math.Clamp(yawRandom, 0.5f, 1f);
                    float height = frame.Height + 10f * heightRandom;
                    for (int plane = 0; plane < 3; plane++)
                    {
                        AddBladeQuad(section, root, atlases[textureId].Frames[placement.Frame], height,
                            yaw + plane * MathF.PI / 3f, windWeight);
                    }
                    tufts++;
                }
                yield return GrassStep.Patch;
            }

            foreach (var (textureId, batches) in sections)
            {
                UTexture2D texture = atlases[textureId].Texture!;
                var material = Pal5SurfaceMaterial.CreateGrass(texture, floor, sunGain, edge: false)
                    ?? Pal5SurfaceMaterial.Create("masked", texture);
                var edge = Pal5SurfaceMaterial.CreateGrass(texture, floor, sunGain, edge: true);
                Pal5SurfaceMaterial.ApplyDistanceFog(material, scene);
                if (edge != null) Pal5SurfaceMaterial.ApplyDistanceFog(edge, scene);
                foreach (GrassSection section in batches)
                {
                    if (section.Vertices.Count == 0) continue;
                    var grass = new MeshBatch();
                    grass.Add(material, section.Vertices, section.Indices, section.Uv, colors: section.Colors);
                    if (edge != null)
                        grass.Add(edge, section.Vertices, section.Indices, section.Uv, colors: section.Colors);
                    sectionIndex += grass.Sections;
                    _grassMeshes.Add(Commit(grass, Environment.GetEnvironmentVariable("PAL5_GRASS_SHADOW") != "0"));
                    yield return GrassStep.Upload;
                }
            }
        }

        UnrealSharp.Log.UnrealLogger.Log("Pal5",
            $"[pal5] authored grass: {tufts} tufts, {sectionIndex} sections");
    }

    // The source spans -HalfWidth at U2 to +HalfWidth at U1. Preserve
    // that affine map and interpolate wind from the ORIGINAL endpoints.
    private readonly record struct GrassSlice(float Left, float Right, float Bottom, float Top,
        FVector2D BottomLeft, FVector2D TopRight, float BottomWind, float TopWind)
    {
        public static GrassSlice From(Pal5GrassFrame f, FVector4 bounds)
        {
            double u1 = f.U1, v1 = f.V1, u2 = f.U2, v2 = f.V2;
            float bottom = 0, top = 1, left = -f.HalfWidth, right = f.HalfWidth;
            if (u1 < u2 && v1 < v2 && bounds.X >= u1 && bounds.Z <= u2 && bounds.X < bounds.Z &&
                bounds.Y >= v1 && bounds.W <= v2 && bounds.Y < bounds.W)
            {
                left = f.HalfWidth * (float)(2 * (u2 - bounds.Z) / (u2 - u1) - 1);
                right = f.HalfWidth * (float)(2 * (u2 - bounds.X) / (u2 - u1) - 1);
                bottom = (float)((v2 - bounds.W) / (v2 - v1));
                top = (float)((v2 - bounds.Y) / (v2 - v1));
                (u1, v1, u2, v2) = (bounds.X, bounds.Y, bounds.Z, bounds.W);
            }
            float Wind(float t) => (f.V2 < 0.2f ? 1 - t : 0) + (f.V1 < 0.2f ? t : 0);
            return new(left, right, bottom, top, new(u2, v2), new(u1, v1), Wind(bottom), Wind(top));
        }
    }

    private (UTexture2D?, GrassSlice[]) LoadGrassArt(Pal5GameData data, Pal5GrassTexture art)
    {
        var regions = art.Frames.Select(f => new FVector4(f.U1, f.V1, f.U2, f.V2)).ToArray();
        // Retail alpha test: sample * 1.5 >= 100/255. Round down conservatively.
        var texture = _textures.GetAtlas(data, data.GrassTexturePath(art), regions, 66, 2, out var bounds);
        var frames = new GrassSlice[regions.Length];
        for (int i = 0; i < frames.Length; ++i) frames[i] = GrassSlice.From(art.Frames[i], bounds[i]);
        return (texture, frames);
    }

    private static void AddBladeQuad(GrassSection section, FVector root,
        GrassSlice frame, float height, float yaw, float windWeight)
    {
        FVector side = Pal5ToUnreal(MathF.Cos(yaw), 0f, MathF.Sin(yaw));
        FVector up = Pal5ToUnreal(0f, height, 0f);
        FVector left = root + side * frame.Left, right = root + side * frame.Right;
        int first = section.Vertices.Count;
        section.Vertices.Add(left + up * frame.Bottom);
        section.Vertices.Add(right + up * frame.Bottom);
        section.Vertices.Add(left + up * frame.Top);
        section.Vertices.Add(right + up * frame.Top);
        section.Uv.Add(frame.BottomLeft);
        section.Uv.Add(new FVector2D(frame.TopRight.X, frame.BottomLeft.Y));
        section.Uv.Add(new FVector2D(frame.BottomLeft.X, frame.TopRight.Y));
        section.Uv.Add(frame.TopRight);
        for (int i = 0; i < 4; i++)
        {
            float weight = i < 2 ? frame.BottomWind : frame.TopWind;
            section.Colors.Add(new FLinearColor(weight * windWeight, 0f, 0f, 1f));
        }
        section.Indices.Add(first); section.Indices.Add(first + 2); section.Indices.Add(first + 1);
        section.Indices.Add(first + 1); section.Indices.Add(first + 2); section.Indices.Add(first + 3);
    }

    private static uint Hash(uint a, uint b, uint c)
    {
        uint h = a * 73856093u ^ b * 19349663u ^ c * 83492791u;
        h ^= h >> 13;
        h *= 1274126177u;
        return h ^ (h >> 16);
    }

    private static float Frac(uint hash) => (hash & 0x00ff_ffffu) / 16777216f;

    private sealed class GrassSection
    {
        public List<FVector> Vertices { get; } = new();
        public List<int> Indices { get; } = new();
        public List<FVector2D> Uv { get; } = new();
        public List<FLinearColor> Colors { get; } = new();
    }

    private sealed class TreeBatch
    {
        public readonly List<FVector> Vertices = new();
        public readonly List<FVector2D> Uv = new();
        public readonly List<FVector2D> Corners = new();
        public readonly List<FVector2D> Wind = new();
        public readonly List<FVector2D> CrownOffsets = new();
        public readonly List<FLinearColor> Colors = new();
        public readonly List<int> Indices = new();
    }

    private void AddTreeCards(Pal5Node node, List<Pal5TreeCard> cards, Matrix4x4 rotation)
    {
        Vector3 ambient = _buildScene?.Env?.Ambient ?? Vector3.One;
        // c16 is shared across all batches of a tree. Its Y sits 20 units
        // below the bounds center, independently of the offset in tree.vsh.
        Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        foreach (var card in cards)
        {
            Vector3 p = card.WorldCenter(node, rotation);
            min = Vector3.Min(min, p);
            max = Vector3.Max(max, p);
        }
        Vector3 crown = (min + max) * 0.5f - Vector3.UnitY * 20f;
        float phase = Frac(Hash(node.Id, node.AssetId, 17));
        foreach (var card in cards)
        {
            Pal5UvFrame art = card.Art;
            if (!_treeBatches.TryGetValue(art.Atlas, out TreeBatch? batch))
            {
                batch = new TreeBatch();
                _treeBatches.Add(art.Atlas, batch);
            }

            float half = card.HalfSize(node);
            Vector3 center = card.WorldCenter(node, rotation);
            if (!_titleBuild) _canopy.Add(new Vector4(center, half));
            Vector3 outward = center - crown + Vector3.UnitY * 20f;
            // Retail VB 11837622 quantizes the two card weights to hundredths.
            uint seed = Hash((uint)(int)center.X, (uint)(int)center.Z, node.Id);
            float weight = 0.5f + (seed % 50) * 0.01f;
            float frequency = 0.5f + (seed / 50 % 100) * 0.01f;
            float facing = outward.LengthSquared() > 1e-6f
                ? MathF.Max(0f, -Vector3.Dot(Vector3.Normalize(outward), _directRay)) : 0f;
            Vector3 tint = (ambient + new Vector3(0.6f * _directStrength * facing)) * 0.5f;
            int first = batch.Vertices.Count;
            AddVertex(-half, half, art.U0, art.V0);
            AddVertex(-half, -half, art.U0, art.V1);
            AddVertex(half, half, art.U1, art.V0);
            AddVertex(half, -half, art.U1, art.V1);
            AddVertex(0f, 0f, (art.U0 + art.U1) * 0.5f, (art.V0 + art.V1) * 0.5f);
            foreach (int index in TreeIndices) batch.Indices.Add(first + index);

            void AddVertex(float x, float y, float u, float v)
            {
                Vector3 p = center + x * _shadowRight + y * _shadowUp;
                batch.Vertices.Add(Pal5ToUnreal(p.X, p.Y, p.Z));
                batch.Uv.Add(new FVector2D(u, v));
                batch.Corners.Add(new FVector2D(x, y));
                batch.Wind.Add(new FVector2D(weight * half / 100f, frequency));
                batch.CrownOffsets.Add(new FVector2D(center.X - crown.X, center.Y - crown.Y));
                batch.Colors.Add(new FLinearColor(tint.X, tint.Y, tint.Z, phase));
            }
        }
    }

    private static readonly int[] TreeIndices = [0, 1, 4, 1, 3, 4, 3, 2, 4, 0, 4, 2];

    private void UploadTreeBatch(Pal5GameData data, string atlas, TreeBatch batch)
    {
        var texture = _textures.Get(data, data.ResolveTexturePath(string.Empty, atlas)).Texture;
        if (texture == null) return;
        var material = Pal5SurfaceMaterial.Create("tree", texture);
        Pal5SurfaceMaterial.ApplyDistanceFog(material, _buildScene);
        material.SetVectorParameterValue(new UnrealSharp.Core.FName("ToSun"), Basis(-_directRay * (0.6f * _directStrength)));
        material.SetVectorParameterValue(new UnrealSharp.Core.FName("ShadowRight"), Basis(_shadowRight));
        material.SetVectorParameterValue(new UnrealSharp.Core.FName("ShadowUp"), Basis(_shadowUp));
        var leaves = new MeshBatch();
        leaves.Add(material, batch.Vertices, batch.Indices, batch.Uv, uv1: batch.Corners,
            uv2: batch.Wind, uv3: batch.CrownOffsets, colors: batch.Colors);
        var mesh = Commit(leaves, true);
        mesh.BoundsScale = 1.25f;
        _trees.Add(mesh);
        UnrealSharp.Log.UnrealLogger.Log("Pal5", $"[pal5] canopy {atlas}: {batch.Vertices.Count / 5} cards");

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
        byte[]? bytes = data.LoadModel(assetId, out _);
        if (bytes == null)
        {
            _models[assetId] = null!;
            return null;
        }

        try
        {
            IReadOnlyList<DffClump> clumps = DffReader.Read(bytes);
            var sections = new List<StaticSection>();
            var cards = new List<Pal5TreeCard>();
            var beams = new List<StaticSection>();
            var spray = new List<Pal5Spray>();
            Pal5AssetItem item = data.FindAsset(assetId)!;
            Vector3 root = clumps.Count == 1 && clumps[0].Frames.Count > 0
                ? Pal5DffUtil.Vector(clumps[0].Frames[0].Position) : Vector3.Zero;
            Rotor? rotor = null;
            AnimatedProp? animated = null;
            if (clumps.Count == 1 && (item.PropAnimation != null ||
                    clumps[0].Geometries.Any(g => g.Extensions.Any(x => x.Type == 0x116))))
                (rotor, animated) = ReadPropAnimation(data, item, bytes, root);
            var tracks = new Dictionary<string, Vector2>();
            if (item.UvAnimationPath.Length > 0 && data.Vfs.Exists("/Model/" + item.UvAnimationPath))
            {
                try { tracks = Pal5UvAnimation.Read(data.Vfs.ReadAllBytes("/Model/" + item.UvAnimationPath)); }
                catch (InvalidDataException) { /* Keep fallback flow for unsupported UV dictionaries. */ }
            }
            foreach (DffClump clump in clumps)
            {
                foreach (DffAtomic atomic in clump.Atomics)
                {
                    DffGeometry geometry = clump.Geometries[atomic.Geometry];
                    // Rocks and fences can have textured helper hulls. Drawing
                    // the [^~] fence hull turns the open railing into a wall.
                    // [ST] prt geometry is a flat shadow decal (often a
                    // collapsed UV row); drawing it as a textured surface put
                    // a huge wood-striped disc above the waterside stones.
                    if (geometry.UserData.Any(array => array.Strings.Any(name =>
                            name.StartsWith("[^]", StringComparison.Ordinal) ||
                            name.StartsWith("[^~]", StringComparison.Ordinal) ||
                            name.StartsWith("[ST]", StringComparison.Ordinal)))) continue;
                    // AnimatedProp owns every section the actor model can
                    // render; skip only those to avoid a duplicate bind pose
                    // while keeping non-actor helper geometry static.
                    bool actorSection = geometry.Vertices.Count == geometry.VertexCount &&
                        geometry.Triangles.Count != 0 && geometry.TexCoords.Count != 0;
                    if ((rotor != null && geometry.Extensions.Any(x => x.Type == 0x116)) ||
                        (animated != null && actorSection)) continue;
                    Matrix4x4 frame = Pal5DffUtil.FrameWorld(clump.Frames, atomic.Frame);
                    foreach (var ext in atomic.Extensions)
                        if (Pal5Spray.Read(bytes, ext, frame) is { } emitter) spray.Add(emitter);
                    if (geometry.Vertices.Count != geometry.VertexCount || geometry.Triangles.Count == 0) continue;
                    if (clump.Frames.Count > 0 && Pal5TreeCard.Read(data.UvList, geometry, frame,
                            Pal5DffUtil.Vector(clump.Frames[0].Position)) is { } card)
                    {
                        cards.Add(card);
                        continue;
                    }
                    if (geometry.TexCoords.Count == 0)
                    {
                        StaticSection? foliage = BuildFoliageSection(data, geometry, frame);
                        if (foliage != null) sections.Add(foliage);
                        continue;
                    }

                    var builders = new Dictionary<ushort, SectionBuilder>();
                    foreach ((ushort a, ushort b, ushort c, ushort materialIndex) in geometry.Triangles)
                    {
                        if (materialIndex >= geometry.Materials.Count) continue;
                        DffMaterial material = geometry.Materials[materialIndex];
                        if (!builders.TryGetValue(materialIndex, out SectionBuilder? builder))
                        {
                            string? normal = Pal5DffSurface.Read(bytes, material, skinned: false).NormalMap;
                            builder = new SectionBuilder(material, normal);
                            builders.Add(materialIndex, builder);
                        }

                        builder.Add(a);
                        builder.Add(b);
                        builder.Add(c);
                    }

                    foreach (SectionBuilder builder in builders.Values)
                    {
                        // Confirmed additive light shafts. Do not infer blending from
                        // low alpha alone: many other tagged meshes are cutouts.
                        if (builder.Material.TextureName.Equals("zs_guang_01", StringComparison.OrdinalIgnoreCase))
                            beams.Add(builder.Build(geometry, Matrix4x4.Identity, null, frame));
                        else
                            sections.Add(builder.Build(geometry, frame, Pal5UvAnimation.Speed(bytes, builder.Material, tracks),
                                titleFx: _titleBuild && assetId is 8000 or 7007));
                    }

                }
            }

            var merged = new Dictionary<(string Texture, string Mask, uint Color, Vector2? Flow, string? Normal), StaticSection>();
            foreach (StaticSection section in sections)
            {
                if (section.Material.TextureName.Length == 0) continue;
                var key = (section.Material.TextureName, section.Material.AlphaTextureName, section.Material.Color, section.Flow, section.NormalMap);
                merged[key] = merged.TryGetValue(key, out StaticSection? existing)
                    ? Merge(existing, section) : section;
            }

            var model = new StaticModel([.. merged.Values, .. beams], cards, spray, rotor, animated, root);
            _models[assetId] = model;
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

    private static StaticSection? BuildFoliageSection(Pal5GameData data, DffGeometry geometry, Matrix4x4 frame)
    {
        uint? tag = null;
        float scale = 1f;
        foreach (DffUserDataArray userData in geometry.UserData)
        {
            foreach (string value in userData.Strings)
            {
                int at = value.IndexOf("{t", StringComparison.Ordinal);
                if (at >= 0)
                {
                    int end = value.IndexOf('}', at + 2);
                    if (end > at + 2 && uint.TryParse(value[(at + 2)..end], out uint id)) tag = id;
                }

                int scaleAt = value.IndexOf("{s", StringComparison.Ordinal);
                if (scaleAt >= 0)
                {
                    int end = value.IndexOf('}', scaleAt + 2);
                    if (end > scaleAt + 2 && float.TryParse(value[(scaleAt + 2)..end],
                            System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out float pct))
                    {
                        scale = Math.Clamp(pct / 100f, 0.05f, 4f);
                    }
                }
            }
        }

        if (tag is not uint cardId) return null;
        Pal5UvFrame? card = data.UvList.ResolveCard(cardId);
        if (card == null) return null;

        int count = geometry.Vertices.Count;
        var positions = new Vector3[count];
        var normals = new Vector3[count];
        var uv = new Vector2[count];
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var vertex in geometry.Vertices)
        {
            var p = new Vector3(vertex.X, vertex.Y, vertex.Z);
            min = Vector3.Min(min, p);
            max = Vector3.Max(max, p);
        }

        Vector3 extent = max - min;
        int uAxis = extent.X >= extent.Y && extent.X >= extent.Z ? 0 : extent.Y >= extent.Z ? 1 : 2;
        int vAxis = uAxis == 0 ? (extent.Y >= extent.Z ? 1 : 2) : uAxis == 1 ? (extent.X >= extent.Z ? 0 : 2) : (extent.X >= extent.Y ? 0 : 1);
        Vector3 center = (min + max) * 0.5f;
        for (int i = 0; i < count; i++)
        {
            var p = new Vector3(geometry.Vertices[i].X, geometry.Vertices[i].Y, geometry.Vertices[i].Z);
            Vector3 relative = (p - center) * scale;
            p = center + relative;
            Vector3 n = i < geometry.Normals.Count
                ? new Vector3(geometry.Normals[i].X, geometry.Normals[i].Y, geometry.Normals[i].Z)
                : Vector3.UnitY;
            positions[i] = Vector3.Transform(p, frame);
            n = Vector3.TransformNormal(n, frame);
            normals[i] = n.LengthSquared() > 1e-8f ? Vector3.Normalize(n) : Vector3.UnitY;
            float u = (p[uAxis] - min[uAxis]) / MathF.Max(0.0001f, max[uAxis] - min[uAxis]);
            float v = (p[vAxis] - min[vAxis]) / MathF.Max(0.0001f, max[vAxis] - min[vAxis]);
            uv[i] = new Vector2(card.U0 + (card.U1 - card.U0) * u, card.V0 + (card.V1 - card.V0) * v);
        }

        var triangles = new int[geometry.Triangles.Count * 3];
        for (int i = 0; i < geometry.Triangles.Count; i++)
        {
            triangles[i * 3] = geometry.Triangles[i].A;
            triangles[i * 3 + 1] = geometry.Triangles[i].B;
            triangles[i * 3 + 2] = geometry.Triangles[i].C;
        }

        return new StaticSection
        {
            Material = new DffMaterial(0xff888888, card.Atlas, string.Empty, string.Empty, Array.Empty<RwbsChunk>()),
            Positions = positions,
            Normals = normals,
            Uv = uv,
            Triangles = triangles,
        };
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
        StaticSection section, string? forceVariant = null, bool wood = false, bool rigid = false)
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
        bool scroll = variant == "surface" && (titleFlow || IsWaterCard(textureName, info));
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
        _plants.Clear();
        _plantIndex = null;
        _canopy.Clear();
        _canopyIndex = null;
        ResetCameraArm();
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
        _textures.Dispose();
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

    public void Dispose() => Clear();

    private static StaticSection Merge(StaticSection a, StaticSection b)
    {
        if (a.Positions.Length == 0) return b;
        if (b.Positions.Length == 0) return a;
        var positions = new Vector3[a.Positions.Length + b.Positions.Length];
        var normals = new Vector3[positions.Length];
        var uv = new Vector2[positions.Length];
        a.Positions.CopyTo(positions, 0);
        b.Positions.CopyTo(positions, a.Positions.Length);
        a.Normals.CopyTo(normals, 0);
        b.Normals.CopyTo(normals, a.Normals.Length);
        a.Uv.CopyTo(uv, 0);
        b.Uv.CopyTo(uv, a.Uv.Length);
        var triangles = new int[a.Triangles.Length + b.Triangles.Length];
        a.Triangles.CopyTo(triangles, 0);
        for (int i = 0; i < b.Triangles.Length; i++) triangles[a.Triangles.Length + i] = b.Triangles[i] + a.Positions.Length;
        return new StaticSection
        {
            Material = a.Material,
            NormalMap = a.NormalMap,
            Flow = a.Flow,
            Alpha = [.. a.Alpha, .. b.Alpha],
            ScanUv = [.. a.ScanUv, .. b.ScanUv],
            Tint = [.. a.Tint, .. b.Tint],
            Positions = positions,
            Normals = normals,
            Uv = uv,
            Triangles = triangles,
        };
    }

    // PAL5 is Y-up and faces +Z; reflect the horizontal axis for UE's Z-up basis.
    internal static FVector Pal5ToUnreal(float x, float y, float z) => new(z, -x, y);

    internal static float Pal5Yaw(float x, float z) => -MathF.Atan2(x, z) * (180f / MathF.PI);

    private sealed class StaticModel(List<StaticSection> sections, List<Pal5TreeCard> cards,
        List<Pal5Spray> spray, Rotor? rotor, AnimatedProp? animated, Vector3 root)
    {
        public Plant? CameraPlant { get; set; }
        public Vector3 Root { get; } = root;
        public List<StaticSection> Sections { get; } = sections;
        public List<Pal5TreeCard> Cards { get; } = cards;
        public List<Pal5Spray> Spray { get; } = spray;
        public Rotor? Rotor { get; } = rotor;
        public AnimatedProp? AnimatedProp { get; } = animated;
    }

    private sealed class StaticSection
    {
        public DffMaterial Material { get; init; } = null!;
        public string? NormalMap { get; init; }
        public Vector3[] Positions { get; init; } = [];
        public Vector3[] Normals { get; init; } = [];
        public Vector2[] Uv { get; init; } = [];
        public int[] Triangles { get; init; } = [];
        public byte[] Alpha { get; init; } = [];
        public Vector2? Flow { get; init; }
        public Vector2[] ScanUv { get; init; } = [];
        public Vector3[] Tint { get; init; } = [];
        public Matrix4x4? BeamFrame { get; init; }
    }

    private sealed class SectionBuilder(DffMaterial material, string? normalMap)
    {
        public DffMaterial Material { get; } = material;
        public Dictionary<ushort, int> Offsets { get; } = new();
        public List<ushort> Ordered { get; } = new();
        public List<int> Indices { get; } = new();

        public void Add(ushort index)
        {
            if (!Offsets.TryGetValue(index, out int offset))
            {
                offset = Ordered.Count;
                Offsets.Add(index, offset);
                Ordered.Add(index);
            }

            Indices.Add(offset);
        }

        public StaticSection Build(DffGeometry geometry, Matrix4x4 frame, Vector2? flow,
            Matrix4x4? beamFrame = null, bool titleFx = false)
        {
            int count = Ordered.Count;
            bool scan = titleFx && geometry.TexCoords.Count > 1 &&
                Material.TextureName.Equals("saomiaoguang", StringComparison.OrdinalIgnoreCase);
            Vector2[] scanUv = scan ? new Vector2[count] : [];
            Vector3[] tint = titleFx && flow.HasValue ? new Vector3[count] : [];
            byte[] alpha = flow.HasValue || beamFrame.HasValue ? new byte[count] : [];
            var positions = new Vector3[count];
            var normals = new Vector3[count];
            var uv = new Vector2[count];
            for (int offset = 0; offset < count; offset++)
            {
                ushort vertexIndex = Ordered[offset];
                if (alpha.Length > 0)
                    alpha[offset] = vertexIndex < geometry.VertexColors.Count
                        ? (byte)(geometry.VertexColors[vertexIndex] >> 24) : (byte)255;
                Vector3 p = new(geometry.Vertices[vertexIndex].X, geometry.Vertices[vertexIndex].Y, geometry.Vertices[vertexIndex].Z);
                Vector3 n = vertexIndex < geometry.Normals.Count
                    ? new Vector3(geometry.Normals[vertexIndex].X, geometry.Normals[vertexIndex].Y, geometry.Normals[vertexIndex].Z)
                    : Vector3.UnitY;
                p = Vector3.Transform(p, frame);
                n = Vector3.TransformNormal(n, frame);
                if (n.LengthSquared() > 1e-8f) n = Vector3.Normalize(n);
                if (scan) scanUv[offset] = geometry.TexCoords[1][vertexIndex];
                if (tint.Length > 0)
                {
                    // D3D9 fixed-function cards modulate by prelight. The dual-UV
                    // disc uses the retail light constants from call 7543 instead.
                    uint rgba = vertexIndex < geometry.VertexColors.Count ? geometry.VertexColors[vertexIndex] : uint.MaxValue;
                    Vector3 rgb = new(rgba & 255, (rgba >> 8) & 255, (rgba >> 16) & 255);
                    rgb /= 255f;
                    if (scan)
                    {
                        float sun = Math.Max(0, Vector3.Dot(n, new Vector3(0.1660457f, 0.601815f, 0.7811835f)));
                        rgb = Vector3.Min(Vector3.One, new Vector3(0.4705882f) + sun * new Vector3(0.729412f, 0.694118f, 0.717647f));
                    }
                    tint[offset] = rgb * rgb;
                }
                positions[offset] = p;
                normals[offset] = n;
                uv[offset] = geometry.TexCoords[0][vertexIndex];
            }

            return new StaticSection
            {
                Material = Material,
                NormalMap = normalMap,
                Alpha = alpha,
                Flow = flow,
                BeamFrame = beamFrame,
                ScanUv = scanUv,
                Tint = tint,
                Positions = positions,
                Normals = normals,
                Uv = uv,
                Triangles = Indices.ToArray(),
            };
        }
    }

}
