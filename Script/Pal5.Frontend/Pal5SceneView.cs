namespace ManagedSharpDemo;

using System.Numerics;
using System.Diagnostics;
using Pal4.Core.Formats;
using Pal5.Core.Formats;
using Pal5.Core.Game;
using UnrealSharp;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.ProceduralMeshComponent;
using UnrealSharp.SharpDemo;

/// <summary>Terrain, placed objects and skybox for one PAL5 map.</summary>
internal sealed class Pal5SceneView : IDisposable
{
    private readonly AActor _owner;
    private readonly Dictionary<long, StaticModel> _models = new();
    private readonly Dictionary<(string ModelPath, string Texture), TextureInfo> _textures = new();
    private readonly Dictionary<(string ModelPath, string Texture), UTexture2D?> _normalTextures = new();
    private readonly Dictionary<(string ModelPath, string Texture, string Variant), (UMaterialInterface Material, bool Scroll)> _materials = new();
    private readonly List<UTexture2D> _ownedTextures = new();
    private readonly List<UProceduralMeshComponent> _components = new();
    private readonly Dictionary<int, UTexture2D?> _terrainTextures = new();
    private UProceduralMeshComponent? _terrain;
    private UProceduralMeshComponent? _objects;
    private UProceduralMeshComponent? _sky;
    private AActor? _skyActor;
    private readonly List<UProceduralMeshComponent> _grassMeshes = new();
    private enum GrassStep { Patch, Upload }
    private IEnumerator<GrassStep>? _grassSteps;
    private int _grassPatchCount;
    private int _grassPatchesDone;
    private int _grassBuildFrames;
    private double _grassMaxStepMs;
    private readonly List<WaterSection> _waterSections = new();
    private float _waterLastUpdate = -1f;
    private int _terrainSections;
    private int _objectSections;

    public Pal5SceneView(AActor owner) => _owner = owner;

    public string SceneName { get; private set; } = string.Empty;

    /// <summary>Debug toggle for isolating object shadow casters.</summary>
    public void SetObjectShadows(bool enabled)
    {
        if (_objects != null) _objects.CastShadow = enabled;
    }

    /// <summary>Debug toggle for isolating terrain self-shadowing.</summary>
    public void SetTerrainShadows(bool enabled)
    {
        if (_terrain != null) _terrain.CastShadow = enabled;
    }

    /// <summary>Retail grass has a grass_shadow shader; allow A/B toggling.</summary>
    public void SetGrassShadows(bool enabled)
    {
        foreach (var mesh in _grassMeshes) mesh.CastShadow = enabled;
    }
    public int TerrainSections => _terrainSections;
    public int ObjectSections => _objectSections;

    private enum BuildPhase { Idle, Terrain, Objects, Grass, Finish }

    private BuildPhase _buildPhase;
    private Pal5GameData? _buildData;
    private Pal5Scene? _buildScene;
    private Dictionary<int, DdsImage?>? _buildDdsCache;
    private readonly List<(Pal5MapBlock Block, Pal5TerrainPatch Patch)> _buildPatches = new();
    private readonly List<Pal5Node> _buildNodes = new();
    private int _buildPatchCursor;
    private int _buildNodeCursor;
    private int _buildTerrainSection;
    private int _buildObjectSection;

    public bool BuildInProgress => _buildPhase != BuildPhase.Idle;
    public float BuildProgress { get; private set; }
    public string BuildDetail { get; private set; } = string.Empty;

    public void Build(Pal5GameData data, Pal5Scene scene)
    {
        BeginBuild(data, scene);
        while (!StepBuild(8, 16)) { }
    }

    /// <summary>
    /// Starts a frame-staged scene build. Terrain patches and NOD objects are
    /// queued; <see cref="StepBuild"/> consumes a small budget per frame so a
    /// loading widget can keep rendering and reporting progress.
    /// </summary>
    public void BeginBuild(Pal5GameData data, Pal5Scene scene)
    {
        Clear();
        SceneName = scene.Name;
        _buildData = data;
        _buildScene = scene;
        _buildDdsCache = new Dictionary<int, DdsImage?>();
        float cull = float.TryParse(Environment.GetEnvironmentVariable("PAL5_CULL_DISTANCE"),
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture,
            out float configured) && configured > 0f ? configured : 20000f;

        _grassPatchCount = 0;
        _grassPatchesDone = 0;
        _grassBuildFrames = 0;
        _grassMaxStepMs = 0;
        bool grassEnabled = Environment.GetEnvironmentVariable("PAL5_GRASS_BLADES") != "0";
        _buildPatches.Clear();
        foreach (Pal5MapBlock block in scene.Blocks)
        {
            foreach (Pal5TerrainPatch patch in block.Terrain.Patches)
            {
                if (grassEnabled && patch.Grass.Length > 0) _grassPatchCount++;
                if (patch.Heights.All(h => h == 0f) && patch.MinX == 0f && patch.MinZ == 0f) continue;
                _buildPatches.Add((block, patch));
            }
        }

        _buildNodes.Clear();
        foreach (Pal5Node node in scene.Nod.Nodes)
        {
            if (Vector3.Distance(new Vector3(node.Position.X, 0, node.Position.Z),
                    new Vector3(3000, 0, 4000)) > cull) continue;
            _buildNodes.Add(node);
        }

        _terrain = _owner.AddComponentByClass<UProceduralMeshComponent>(false, new FTransform());
        _terrain.CastShadow = false;
        _components.Add(_terrain);
        _objects = _owner.AddComponentByClass<UProceduralMeshComponent>(false, new FTransform());
        _objects.CastShadow = true;
        _components.Add(_objects);

        _buildPatchCursor = 0;
        _buildNodeCursor = 0;
        _buildTerrainSection = 0;
        _buildObjectSection = 0;
        _terrainSections = 0;
        _objectSections = 0;
        _buildPhase = BuildPhase.Terrain;
        BuildProgress = 0f;
        BuildDetail = $"场景网格 0/{_buildPatches.Count}";
    }

    /// <summary>Builds at most patchBudget terrain patches and nodeBudget nodes.</summary>
    public bool StepBuild(int patchBudget, int nodeBudget)
    {
        if (_buildPhase == BuildPhase.Idle) return true;
        if (_buildPhase == BuildPhase.Terrain)
        {
            int processed = 0;
            while (_buildPatchCursor < _buildPatches.Count && processed < Math.Max(1, patchBudget))
            {
                (Pal5MapBlock block, Pal5TerrainPatch patch) = _buildPatches[_buildPatchCursor++];
                BuildTerrainPatch(_buildData!, block, patch, _buildDdsCache!, ref _buildTerrainSection);
                processed++;
            }

            _terrainSections = _buildTerrainSection;
            BuildProgress = _buildPatches.Count == 0
                ? 0.65f
                : 0.65f * _buildPatchCursor / _buildPatches.Count;
            BuildDetail = $"场景网格 {_buildPatchCursor}/{_buildPatches.Count}";
            if (_buildPatchCursor >= _buildPatches.Count)
            {
                _buildPhase = BuildPhase.Objects;
                BuildDetail = $"场景物件 0/{_buildNodes.Count}";
            }

            return false;
        }

        if (_buildPhase == BuildPhase.Objects)
        {
            int processed = 0;
            while (_buildNodeCursor < _buildNodes.Count && processed < Math.Max(1, nodeBudget))
            {
                BuildObjectNode(_buildData!, _buildNodes[_buildNodeCursor++], ref _buildObjectSection);
                processed++;
            }

            _objectSections = _buildObjectSection;
            BuildProgress = _buildNodes.Count == 0
                ? 0.85f
                : 0.65f + 0.20f * _buildNodeCursor / _buildNodes.Count;
            BuildDetail = $"场景物件 {_buildNodeCursor}/{_buildNodes.Count}";
            if (_buildNodeCursor >= _buildNodes.Count)
            {
                if (_grassPatchCount > 0)
                {
                    _grassSteps = BuildGrass(_buildData!, _buildScene!, _buildDdsCache!).GetEnumerator();
                    _buildPhase = BuildPhase.Grass;
                }
                else _buildPhase = BuildPhase.Finish;
            }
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

                if (_grassSteps.Current == GrassStep.Upload ||
                    Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 4.0) break;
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
            int waterPlanes = BuildWaterPlanes(_buildData, _buildScene);
            if (Environment.GetEnvironmentVariable("PAL5_DISABLE_SKY") != "1")
                BuildSkybox(_buildData, _buildScene);
            UnrealSharp.Log.UnrealLogger.Log("Pal5",
                $"[pal5] scene '{_buildScene.Name}': terrain sections {_terrainSections}, " +
                $"object sections {_objectSections}, water planes {waterPlanes}, water cards {_waterSections.Count}, " +
                $"{_models.Count} model kinds, {_ownedTextures.Count} textures");
        }

        BuildProgress = 1f;
        BuildDetail = "完成";
        _buildPhase = BuildPhase.Idle;
        _buildData = null;
        _buildScene = null;
        _buildDdsCache = null;
        _buildPatches.Clear();
        _buildNodes.Clear();
    }

    private void BuildTerrainPatch(Pal5GameData data, Pal5MapBlock block,
        Pal5TerrainPatch patch, Dictionary<int, DdsImage?> ddsCache, ref int section)
    {
        UMaterialInterface? material = null;
        bool usedSplat = false;
        int[]? splatLayers = null;
        bool splat = Environment.GetEnvironmentVariable("PAL5_TERRAIN_SPLAT") != "0";
        if (splat && Pal5TerrainTexture.BuildSplat(block, patch) is { } splatData)
        {
            UTexture2D? weights = UPal3AssetHelper.CreateMippedTextureFromRgba(
                Pal5TerrainTexture.WeightSize, Pal5TerrainTexture.WeightSize, splatData.Weights);
            if (weights != null)
            {
                _ownedTextures.Add(weights);
                var layers = new UTexture2D?[4];
                for (int i = 0; i < 4; i++) layers[i] = LoadTerrainTexture(data, splatData.Layers[i], ddsCache);
                material = Pal5SurfaceMaterial.CreateTerrainSplat(layers, weights);
                usedSplat = material != null;
                splatLayers = splatData.Layers;
            }
        }

        if (material == null)
        {
            byte[] rgba = Pal5TerrainTexture.Bake(data, block, patch, ddsCache);
            UTexture2D texture = UPal3AssetHelper.CreateMippedTextureFromRgba(128, 128, rgba)
                ?? throw new InvalidDataException("Cannot upload PAL5 terrain texture");
            _ownedTextures.Add(texture);
            material = Pal5SurfaceMaterial.Create("surface", texture);
        }

        if (section == 0)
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

        UPal3DebugOverlay.CreateProceduralSection(_terrain!, section, vertices, indices, normals,
            uv, uv1, false);
        if (Environment.GetEnvironmentVariable("PAL5_TERRAIN_VCOLOR") != "0")
        {
            var colors = new List<FLinearColor>(Pal5TerrainFile.PatchVertices);
            foreach (uint packed in patch.BakedColors)
            {
                colors.Add(new FLinearColor(
                    ((packed >> 16) & 0xff) / 255f,
                    ((packed >> 8) & 0xff) / 255f,
                    (packed & 0xff) / 255f,
                    1f));
            }

            _terrain!.UpdateMeshSection(section, vertices, normals, uv, uv1,
                Array.Empty<FVector2D>(), Array.Empty<FVector2D>(), colors,
                Array.Empty<FProcMeshTangent>());
        }
        _terrain!.SetMaterial(section, material);
        section++;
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

    private UTexture2D? LoadTerrainTexture(Pal5GameData data, int textureId, Dictionary<int, DdsImage?> cache)
    {
        if (textureId < 0) return null;
        if (_terrainTextures.TryGetValue(textureId, out UTexture2D? cached)) return cached;
        UTexture2D? texture = null;
        if (Pal5TerrainTexture.LoadLayer(data, textureId, cache) is { } dds)
        {
            texture = UPal3AssetHelper.CreateMippedTextureFromRgba(dds.Width, dds.Height, dds.Pixels);
            if (texture != null) _ownedTextures.Add(texture);
            // Grass lighting reuses the decoded layer until this build finishes.
            if (_grassPatchCount == 0) cache.Remove(textureId);
        }

        _terrainTextures[textureId] = texture;
        return texture;
    }

    private static List<FProcMeshTangent> BuildTangents(List<FVector> positions,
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

        var result = new List<FProcMeshTangent>(count);
        for (int i = 0; i < count; i++)
        {
            Vector3 t = tan[i];
            if (t.LengthSquared() < 1e-10f) t = new Vector3(1f, 0f, 0f);
            else t = Vector3.Normalize(t);
            Vector3 n = i < normals.Count
                ? new Vector3((float)normals[i].X, (float)normals[i].Y, (float)normals[i].Z)
                : new Vector3(0f, 0f, 1f);
            float flip = Vector3.Dot(Vector3.Cross(n, t), bit[i]) < 0f ? 1f : -1f;
            result.Add(new FProcMeshTangent(new FVector(t.X, t.Y, t.Z), flip > 0f));
        }

        return result;
    }

    private void BuildObjectNode(Pal5GameData data, Pal5Node node, ref int section)
    {
        Pal5AssetItem? item = data.FindAsset(node.AssetId);
        if (item == null || !item.FilePath.EndsWith(".dff", StringComparison.OrdinalIgnoreCase)) return;
        StaticModel? model = LoadModel(data, node.AssetId, item.NormalizedPath);
        if (model == null) return;

        Matrix4x4 nodeMatrix = NodeMatrix(node);
        foreach (StaticSection source in model.Sections)
        {
            if (source.Triangles.Length == 0) continue;
            var vertices = new List<FVector>(source.Positions.Length);
            var normals = new List<FVector>(source.Positions.Length);
            var uv = new List<FVector2D>(source.Uv.Length);
            for (int i = 0; i < source.Positions.Length; i++)
            {
                Vector3 p = Vector3.Transform(source.Positions[i], nodeMatrix);
                Vector3 n = Vector3.TransformNormal(source.Normals[i], nodeMatrix);
                if (n.LengthSquared() > 1e-8f) n = Vector3.Normalize(n);
                vertices.Add(Pal5ToUnreal(p.X, p.Y, p.Z));
                normals.Add(Pal5ToUnreal(n.X, n.Y, n.Z));
                uv.Add(new FVector2D(source.Uv[i].X, source.Uv[i].Y));
            }

            IList<int> indices = source.Triangles;
            if (nodeMatrix.GetDeterminant() < 0f)
            {
                var flipped = new List<int>(indices);
                for (int i = 0; i < flipped.Count; i += 3)
                    (flipped[i + 1], flipped[i + 2]) = (flipped[i + 2], flipped[i + 1]);
                indices = flipped;
            }

            var (material, scroll) = Material(data, item.NormalizedPath, source);
            UPal3DebugOverlay.CreateProceduralSection(_objects!, section, vertices, indices, normals,
                uv, Array.Empty<FVector2D>(), false);
            List<FProcMeshTangent> tangents = BuildTangents(vertices, normals, uv, indices);
            _objects!.UpdateMeshSection(section, vertices, normals, uv,
                Array.Empty<FVector2D>(), Array.Empty<FVector2D>(), Array.Empty<FVector2D>(),
                Array.Empty<FLinearColor>(), tangents, false);
            _objects!.SetMaterial(section, material);
            if (scroll)
            {
                bool fast = source.Material.TextureName.Contains("pubu", StringComparison.OrdinalIgnoreCase) ||
                            source.Material.TextureName.Contains("water", StringComparison.OrdinalIgnoreCase);
                _waterSections.Add(new WaterSection
                {
                    Index = section,
                    Positions = vertices,
                    Normals = normals,
                    BaseUv = uv,
                    SpeedU = fast ? 0.06f : 0.025f,
                    SpeedV = fast ? 0.16f : 0.012f,
                });
            }

            section++;
        }
    }

    private void BuildSkybox(Pal5GameData data, Pal5Scene scene)
    {
        if (scene.Env?.SkyboxAssetId is not uint assetId) return;
        Pal5AssetItem? item = data.FindAsset(assetId);
        if (item == null || !item.FilePath.EndsWith(".dff", StringComparison.OrdinalIgnoreCase)) return;
        StaticModel? model = LoadModel(data, assetId, item.NormalizedPath);
        if (model == null) return;

        _skyActor = UObject.SpawnActor(
            actorType: new TSubclassOf<AActor>(typeof(AActor)),
            spawnTransform: default,
            spawnMethod: ESpawnActorCollisionHandlingMethod.AlwaysSpawn);
        if (_skyActor == null) return;
        _sky = _skyActor.AddComponentByClass<UProceduralMeshComponent>(false, new FTransform());
        _sky.CastShadow = false;
        int section = 0;
        foreach (StaticSection source in model.Sections)
        {
            var vertices = new List<FVector>(source.Positions.Length);
            var normals = new List<FVector>(source.Positions.Length);
            var uv = new List<FVector2D>(source.Uv.Length);
            for (int i = 0; i < source.Positions.Length; i++)
            {
                Vector3 p = source.Positions[i];
                Vector3 n = source.Normals[i];
                vertices.Add(Pal5ToUnreal(p.X, p.Y, p.Z));
                normals.Add(Pal5ToUnreal(n.X, n.Y, n.Z));
                uv.Add(new FVector2D(source.Uv[i].X, source.Uv[i].Y));
            }

            UMaterialInterface material = Material(data, item.NormalizedPath, source, "sky").Material;
            UPal3DebugOverlay.CreateProceduralSection(_sky, section, vertices, source.Triangles, normals,
                uv, Array.Empty<FVector2D>(), false);
            _sky.SetMaterial(section, material);
            section++;
        }
    }

    private int BuildWaterPlanes(Pal5GameData data, Pal5Scene scene)
    {
        if (scene.Env?.WaterPlanes is not { Length: > 0 } planes) return 0;
        const uint waterAssetId = 29001;
        if (data.FindAsset(waterAssetId) is not { } asset ||
            LoadModel(data, waterAssetId, asset.NormalizedPath) is not { Sections.Count: > 0 } model)
            return 0;

        UTexture2D? waves = null;
        const string texturePath = "/Texture/shader/wavesbump0.tga";
        if (data.Vfs.Exists(texturePath))
        {
            try { waves = UploadLinearTexture(Pal5Tga.Read(data.Vfs.ReadAllBytes(texturePath))); }
            catch (InvalidDataException error)
            {
                UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] invalid water wave texture: {error.Message}");
            }
        }

        var mesh = _owner.AddComponentByClass<UProceduralMeshComponent>(false, new FTransform());
        mesh.CastShadow = false;
        _components.Add(mesh);
        int section = 0;
        int count = 0;
        foreach (Pal5WaterPlane plane in planes)
        {
            Matrix4x4 transform = NodeMatrix(plane.Position, plane.Scale, plane.RotationDegrees);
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
                    uv.Add(new FVector2D(transformed.X * plane.WaveTiling, transformed.Z * plane.WaveTiling));
                }
                UPal3DebugOverlay.CreateProceduralSection(mesh, section, vertices, source.Triangles,
                    Array.Empty<FVector>(), uv, Array.Empty<FVector2D>(), false);
                mesh.SetMaterial(section++, material);
            }
            count++;
        }

        return count;
    }

    /// <summary>Scrolls stream and waterfall cards. Environment water planes animate in the material.</summary>
    public void UpdateWater(float time)
    {
        if (_objects == null || _waterSections.Count == 0) return;
        if (time - _waterLastUpdate < 1f / 30f) return;
        _waterLastUpdate = time;
        foreach (WaterSection section in _waterSections)
        {
            var uv = new List<FVector2D>(section.BaseUv.Count);
            float u = time * section.SpeedU;
            float v = time * section.SpeedV;
            foreach (FVector2D origin in section.BaseUv)
                uv.Add(new FVector2D(origin.X + u, origin.Y + v));
            _objects.UpdateMeshSection(section.Index, section.Positions, section.Normals, uv,
                Array.Empty<FVector2D>(), Array.Empty<FVector2D>(), Array.Empty<FVector2D>(),
                Array.Empty<FLinearColor>(), Array.Empty<FProcMeshTangent>());
        }
    }

    private static bool IsWaterCard(string name, TextureInfo info)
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

    // One step bakes a populated patch or uploads one bounded batch. Keep
    // the original per-patch seed and the shared light atlas for each block.
    private IEnumerable<GrassStep> BuildGrass(Pal5GameData data, Pal5Scene scene,
        Dictionary<int, DdsImage?> lightMapCache)
    {
        const int maxTuftsPerMesh = 2048;
        var textures = new Dictionary<int, UTexture2D?>();
        FLinearColor ambient = scene.Env is { } env
            ? new FLinearColor(env.Ambient.X, env.Ambient.Y * 1.45f, env.Ambient.Z * 0.78f, 1f)
            : new FLinearColor(0.8f, 1.13f, 0.59f, 1f);
        int sectionIndex = 0;
        int tufts = 0;
        foreach (Pal5MapBlock block in scene.Blocks)
        {
            var sections = new Dictionary<int, List<GrassSection>>();
            byte[]? lightMapRgba = null;
            foreach (Pal5TerrainPatch patch in block.Terrain.Patches)
            {
                if (patch.Grass.Length == 0) continue;
                int textureId = patch.GrassTextureId;
                if (data.Config.GrassTextures.TryGetValue(textureId, out Pal5GrassTexture? art) &&
                    !textures.ContainsKey(textureId))
                {
                    textures[textureId] = LoadGrassArt(data, art);
                    yield return GrassStep.Upload;
                }

                lightMapRgba ??= Pal5TerrainTexture.CreateLightAtlas();
                Pal5TerrainTexture.BakeGrassLightPatch(data, block, patch, lightMapCache, lightMapRgba);
                _grassPatchesDone++;
                if (art == null || textures[textureId] == null)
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

                var atlasOffset = new Vector2(patch.BlockColumn * 18f, patch.BlockRow * 18f);
                uint seed = Hash((uint)(int)patch.MinX, (uint)(int)patch.MinZ, (uint)scene.MapId);
                for (int i = 0; i < patch.Grass.Length; i++)
                {
                    Pal5GrassPlacement placement = patch.Grass[i];
                    if (placement.Frame >= art.Frames.Count) continue;
                    Pal5GrassFrame frame = art.Frames[placement.Frame];
                    if (frame.HalfWidth <= 0f || frame.Height <= 0f) continue;

                    // The original stores one tuft per entry, at a terrain vertex
                    // with +/- half a cell of horizontal jitter and a 4u root inset.
                    uint salt = Hash(seed, (uint)placement.Vertex, (uint)i);
                    const float cell = Pal5TerrainFile.CellWorldSize;
                    var local = new Vector2(
                        (placement.Vertex % Pal5TerrainFile.PatchEdge + Frac(Hash(salt, 41, 7)) - 0.5f) * cell,
                        (placement.Vertex / Pal5TerrainFile.PatchEdge + Frac(Hash(salt, 53, 11)) - 0.5f) * cell);
                    FVector root = Pal5ToUnreal(patch.MinX + local.X, patch.Heights[placement.Vertex] - 4f,
                        patch.MinZ + local.Y);
                    float yawRandom = Frac(Hash(salt, 7, 3));
                    float yaw = yawRandom * MathF.Tau;
                    float windWeight = 0.5f + 0.5f * yawRandom;
                    float height = frame.Height + 10f * Frac(Hash(salt, 5, 9));
                    for (int plane = 0; plane < 3; plane++)
                    {
                        AddBladeQuad(section, root, local, atlasOffset, frame, height,
                            yaw + plane * MathF.PI / 3f, windWeight);
                    }
                    tufts++;
                }
                yield return GrassStep.Patch;
            }

            if (sections.Count == 0 || lightMapRgba == null) continue;
            UTexture2D? lightMap = UPal3AssetHelper.CreateMippedTextureFromRgba(
                Pal5TerrainTexture.LightAtlasSize, Pal5TerrainTexture.LightAtlasSize, lightMapRgba);
            if (lightMap != null) _ownedTextures.Add(lightMap);
            yield return GrassStep.Upload;

            foreach (var (textureId, batches) in sections)
            {
                UTexture2D texture = textures[textureId]!;
                UMaterialInterface material = Pal5SurfaceMaterial.CreateGrass(texture, lightMap, ambient)
                    ?? Pal5SurfaceMaterial.Create("masked", texture);
                foreach (GrassSection section in batches)
                {
                    if (section.Vertices.Count == 0) continue;
                    // A separate component avoids rebuilding earlier batches' scene proxies.
                    var mesh = _owner.AddComponentByClass<UProceduralMeshComponent>(false, new FTransform());
                    mesh.CastShadow = Environment.GetEnvironmentVariable("PAL5_GRASS_SHADOW") != "0";
                    _components.Add(mesh);
                    _grassMeshes.Add(mesh);
                    mesh.CreateMeshSection(0, section.Vertices, section.Indices, Array.Empty<FVector>(),
                        section.Uv, section.LightUv, Array.Empty<FVector2D>(), Array.Empty<FVector2D>(),
                        section.Colors, Array.Empty<FProcMeshTangent>(), false, false);
                    mesh.SetMaterial(0, material);
                    sectionIndex++;
                    yield return GrassStep.Upload;
                }
            }
        }

        UnrealSharp.Log.UnrealLogger.Log("Pal5",
            $"[pal5] authored grass: {tufts} tufts, {sectionIndex} sections");
    }

    private UTexture2D? LoadGrassArt(Pal5GameData data, Pal5GrassTexture art)
    {
        byte[]? bytes = data.LoadGrassTexture(art);
        if (bytes == null) return null;
        try
        {
            DdsImage dds = DdsReader.Read(bytes);
            UTexture2D? texture = UPal3AssetHelper.CreateMippedTextureFromRgba(dds.Width, dds.Height, dds.Pixels);
            if (texture != null) _ownedTextures.Add(texture);
            return texture;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static void AddBladeQuad(GrassSection section, FVector root, Vector2 local, Vector2 atlasOffset,
        Pal5GrassFrame frame, float height, float yaw, float windWeight)
    {
        var side = new Vector2(MathF.Cos(yaw), MathF.Sin(yaw)) * frame.HalfWidth;
        FVector right = Pal5ToUnreal(side.X, 0f, side.Y);
        FVector up = Pal5ToUnreal(0f, height, 0f);
        int first = section.Vertices.Count;
        section.Vertices.Add(root - right);
        section.Vertices.Add(root + right);
        section.Vertices.Add(root - right + up);
        section.Vertices.Add(root + right + up);
        section.Uv.Add(new FVector2D(frame.U2, frame.V2));
        section.Uv.Add(new FVector2D(frame.U1, frame.V2));
        section.Uv.Add(new FVector2D(frame.U2, frame.V1));
        section.Uv.Add(new FVector2D(frame.U1, frame.V1));
        FVector2D leftUv = GrassLightUv(local - side, atlasOffset);
        FVector2D rightUv = GrassLightUv(local + side, atlasOffset);
        section.LightUv.Add(leftUv);
        section.LightUv.Add(rightUv);
        section.LightUv.Add(leftUv);
        section.LightUv.Add(rightUv);
        for (int i = 0; i < 4; i++)
        {
            float v = i < 2 ? frame.V2 : frame.V1;
            section.Colors.Add(new FLinearColor(v < 0.2f ? windWeight : 0f, 0f, 0f, 1f));
        }
        section.Indices.Add(first); section.Indices.Add(first + 2); section.Indices.Add(first + 1);
        section.Indices.Add(first + 1); section.Indices.Add(first + 2); section.Indices.Add(first + 3);
    }

    private static FVector2D GrassLightUv(Vector2 local, Vector2 atlasOffset)
    {
        Vector2 texel = Vector2.Clamp(local / Pal5TerrainFile.CellWorldSize + Vector2.One,
            Vector2.One, new Vector2(17.5f));
        return new FVector2D((atlasOffset.X + texel.X) / Pal5TerrainTexture.LightAtlasSize,
            (atlasOffset.Y + texel.Y) / Pal5TerrainTexture.LightAtlasSize);
    }

    private static uint Hash(uint a, uint b, uint c)
    {
        uint h = a * 73856093u ^ b * 19349663u ^ c * 83492791u;
        h ^= h >> 13;
        h *= 1274126177u;
        return h ^ (h >> 16);
    }

    private static float Frac(uint hash) => (hash & 0x00ff_ffffu) / 16777216f;

    private sealed class WaterSection
    {
        public int Index;
        public List<FVector> Positions { get; init; } = new();
        public List<FVector> Normals { get; init; } = new();
        public List<FVector2D> BaseUv { get; init; } = new();
        public float SpeedU;
        public float SpeedV;
    }

    private sealed class GrassSection
    {
        public List<FVector> Vertices { get; } = new();
        public List<int> Indices { get; } = new();
        public List<FVector2D> Uv { get; } = new();
        public List<FVector2D> LightUv { get; } = new();
        public List<FLinearColor> Colors { get; } = new();
    }

    private StaticModel? LoadModel(Pal5GameData data, uint assetId, string modelPath)
    {
        if (_models.TryGetValue(assetId, out StaticModel? cached)) return cached;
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
            foreach (DffClump clump in clumps)
            {
                foreach (DffAtomic atomic in clump.Atomics)
                {
                    DffGeometry geometry = clump.Geometries[atomic.Geometry];
                    if (geometry.Vertices.Count != geometry.VertexCount || geometry.Triangles.Count == 0) continue;
                    Matrix4x4 frame = Pal5DffUtil.FrameWorld(clump.Frames, atomic.Frame);
                    if (geometry.TexCoords.Count == 0)
                    {
                        StaticSection? foliage = BuildFoliageSection(data, geometry, frame);
                        if (foliage != null) sections.Add(foliage);
                        continue;
                    }

                    var builders = new Dictionary<(string Texture, string Mask, uint Color), SectionBuilder>();
                    foreach ((ushort a, ushort b, ushort c, ushort materialIndex) in geometry.Triangles)
                    {
                        if (materialIndex >= geometry.Materials.Count) continue;
                        DffMaterial material = geometry.Materials[materialIndex];
                        var key = (material.TextureName, material.AlphaTextureName, material.Color);
                        if (!builders.TryGetValue(key, out SectionBuilder? builder))
                        {
                            builder = new SectionBuilder(material);
                            builders.Add(key, builder);
                        }

                        builder.Add(a);
                        builder.Add(b);
                        builder.Add(c);
                    }

                    foreach (SectionBuilder builder in builders.Values)
                    {
                        sections.Add(builder.Build(geometry, frame));
                    }

                }
            }

            var merged = new Dictionary<(string Texture, string Mask, uint Color), StaticSection>();
            foreach (StaticSection section in sections)
            {
                if (section.Material.TextureName.Length == 0) continue;
                var key = (section.Material.TextureName, section.Material.AlphaTextureName, section.Material.Color);
                merged[key] = merged.TryGetValue(key, out StaticSection? existing)
                    ? Merge(existing, section) : section;
            }

            var model = new StaticModel(merged.Values.ToList());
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

    private UTexture2D? LoadNormalTexture(Pal5GameData data, string modelPath, string textureName)
    {
        if (string.IsNullOrEmpty(textureName)) return null;
        string lower = textureName.ToLowerInvariant();
        if (lower.EndsWith("_nrm") || lower.EndsWith("_n")) return null;
        var key = (modelPath, textureName);
        if (_normalTextures.TryGetValue(key, out UTexture2D? cached)) return cached;
        UTexture2D? texture = null;
        string normalized = textureName.Replace(System.IO.Path.DirectorySeparatorChar, '/');
        if (normalized.StartsWith("Texture/", StringComparison.OrdinalIgnoreCase))
            normalized = normalized[8..];
        foreach (string suffix in new[] { "_NRM", "_N" })
        {
            byte[]? bytes;
            try
            {
                bytes = data.LoadTexture(modelPath, normalized + suffix);
            }
            catch (FileNotFoundException)
            {
                continue;
            }

            if (bytes == null) continue;
            try
            {
                texture = UploadLinearTexture(DdsReader.Read(bytes));
            }
            catch (InvalidDataException)
            {
                texture = null;
            }

            if (texture != null) break;
        }

        _normalTextures[key] = texture;
        return texture;
    }

    private UTexture2D? UploadLinearTexture(DdsImage image)
    {
        // Transient RGBA textures use sRGB sampling. Pre-encode linear data so
        // the sampler recovers the original normal channels.
        var pixels = (byte[])image.Pixels.Clone();
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = LinearToSrgb(pixels[i]);
            pixels[i + 1] = LinearToSrgb(pixels[i + 1]);
            pixels[i + 2] = LinearToSrgb(pixels[i + 2]);
        }

        UTexture2D? texture = UPal3AssetHelper.CreateMippedTextureFromRgba(image.Width, image.Height, pixels);
        if (texture != null) _ownedTextures.Add(texture);
        return texture;
    }

    private static byte LinearToSrgb(byte value)
    {
        float v = value / 255f;
        float encoded = v <= 0.0031308f ? v * 12.92f : 1.055f * MathF.Pow(v, 1f / 2.4f) - 0.055f;
        return (byte)Math.Clamp(encoded * 255f + 0.5f, 0f, 255f);
    }

    private (UMaterialInterface Material, bool Scroll) Material(Pal5GameData data, string modelPath,
        StaticSection section, string? forceVariant = null)
    {
        string textureName = section.Material.TextureName;
        string cacheKey = textureName + "|" + section.Material.AlphaTextureName;
        var key = (modelPath, cacheKey, forceVariant ?? string.Empty);
        if (_materials.TryGetValue(key, out var cached)) return cached;

        TextureInfo info = default;
        if (textureName.Length > 0)
        {
            var textureKey = (modelPath, textureName);
            if (!_textures.TryGetValue(textureKey, out info))
            {
                byte[]? image = data.LoadTexture(modelPath, textureName);
                if (image != null)
                {
                    try
                    {
                        DdsImage dds = DdsReader.Read(image);
                        UTexture2D? texture = UPal3AssetHelper.CreateMippedTextureFromRgba(dds.Width, dds.Height, dds.Pixels);
                        if (texture != null) _ownedTextures.Add(texture);
                        info = new TextureInfo(texture, dds.UsesAlphaCutout, dds.UsesAlphaBlend);
                    }
                    catch (InvalidDataException)
                    {
                        info = default;
                    }
                }

                _textures[textureKey] = info;
            }
        }

        string variant = forceVariant ?? "surface";
        bool scroll = variant == "surface" && IsWaterCard(textureName, info);
        if (variant == "surface")
        {
            if (scroll) variant = "translucent";
            else if (section.Material.AlphaTextureName.Length > 0 || info.Cutout) variant = "masked";
            else if (info.Translucent) variant = "translucent";
        }

        UTexture2D? normal = variant == "surface" ? LoadNormalTexture(data, modelPath, textureName) : null;
        UMaterialInterface material = Pal5SurfaceMaterial.Create(variant, info.Texture, normal);
        _materials[key] = (material, scroll);
        return (material, scroll);
    }

    public void Clear()
    {
        foreach (UProceduralMeshComponent component in _components)
        {
            if (component.IsValid()) component.DestroyComponent(_owner);
        }

        _components.Clear();
        _terrain = null;
        _objects = null;
        if (_sky is { } sky && sky.IsValid()) sky.DestroyComponent(_skyActor!);
        _sky = null;
        if (_skyActor is { } skyActor && skyActor.IsValid()) skyActor.DestroyActor();
        _skyActor = null;
        _grassMeshes.Clear();
        _grassSteps?.Dispose();
        _grassSteps = null;
        _waterSections.Clear();
        _waterLastUpdate = -1f;
        _buildPhase = BuildPhase.Idle;
        _buildData = null;
        _buildScene = null;
        _buildDdsCache = null;
        _buildPatches.Clear();
        _buildNodes.Clear();
        _buildPatchCursor = 0;
        _buildNodeCursor = 0;
        _buildTerrainSection = 0;
        _buildObjectSection = 0;
        BuildProgress = 0f;
        BuildDetail = string.Empty;
        foreach (UTexture2D texture in _ownedTextures)
        {
            UPal3AssetHelper.ReleaseTransientAsset(texture);
        }

        _ownedTextures.Clear();
        _terrainTextures.Clear();
        _normalTextures.Clear();
        _textures.Clear();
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
            Positions = positions,
            Normals = normals,
            Uv = uv,
            Triangles = triangles,
        };
    }

    private static Matrix4x4 NodeMatrix(Pal5Node node) =>
        NodeMatrix(node.Position, node.Scale, node.RotationDegrees);

    private static Matrix4x4 NodeMatrix(Vector3 position, Vector3 scale, Vector3 rotation)
    {
        const float toRadians = MathF.PI / 180f;
        return Matrix4x4.CreateScale(scale) *
               Matrix4x4.CreateRotationZ(-rotation.X * toRadians) *
               Matrix4x4.CreateRotationY(rotation.Y * toRadians) *
               Matrix4x4.CreateRotationX(-rotation.Z * toRadians) *
               Matrix4x4.CreateTranslation(position);
    }

    // PAL5 is Y-up and faces +Z; reflect the horizontal axis for UE's Z-up basis.
    internal static FVector Pal5ToUnreal(float x, float y, float z) => new(z, -x, y);

    internal static float Pal5Yaw(float x, float z) => -MathF.Atan2(x, z);

    private sealed class StaticModel(List<StaticSection> sections)
    {
        public List<StaticSection> Sections { get; } = sections;
    }

    private sealed class StaticSection
    {
        public DffMaterial Material { get; init; } = null!;
        public Vector3[] Positions { get; init; } = [];
        public Vector3[] Normals { get; init; } = [];
        public Vector2[] Uv { get; init; } = [];
        public int[] Triangles { get; init; } = [];
        public bool AlphaBlend { get; init; }
    }

    private sealed class SectionBuilder(DffMaterial material)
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

        public StaticSection Build(DffGeometry geometry, Matrix4x4 frame)
        {
            int count = Ordered.Count;
            var positions = new Vector3[count];
            var normals = new Vector3[count];
            var uv = new Vector2[count];
            for (int offset = 0; offset < count; offset++)
            {
                ushort vertexIndex = Ordered[offset];
                Vector3 p = new(geometry.Vertices[vertexIndex].X, geometry.Vertices[vertexIndex].Y, geometry.Vertices[vertexIndex].Z);
                Vector3 n = vertexIndex < geometry.Normals.Count
                    ? new Vector3(geometry.Normals[vertexIndex].X, geometry.Normals[vertexIndex].Y, geometry.Normals[vertexIndex].Z)
                    : Vector3.UnitY;
                p = Vector3.Transform(p, frame);
                n = Vector3.TransformNormal(n, frame);
                if (n.LengthSquared() > 1e-8f) n = Vector3.Normalize(n);
                positions[offset] = p;
                normals[offset] = n;
                uv[offset] = geometry.TexCoords[0][vertexIndex];
            }

            return new StaticSection
            {
                Material = Material,
                Positions = positions,
                Normals = normals,
                Uv = uv,
                Triangles = Indices.ToArray(),
            };
        }
    }

    private readonly record struct TextureInfo(UTexture2D? Texture, bool Cutout, bool Translucent);
}
