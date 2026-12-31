using System.Numerics;
using System.Text;
using Pal.Rendering;
using Pal3.Core;
using Pal3.Core.Contract.Constants;
using Pal3.Core.DataReader;
using Pal3.Core.DataReader.Bmp;
using Pal3.Core.DataReader.Cpk;
using Pal3.Core.DataReader.Cvd;
using Pal3.Core.DataReader.Pol;
using Pal3.Core.DataReader.Tga;
using Pal3.Core.FileSystem;
using Pal3.Rendering;
using Pal3.Runtime;
using Pal4.Core.Formats;
using Pal4.Core.Game;
using Pal4.Rendering;
using Pal5.Core.Formats;
using Pal5.Core.Game;
using Pal5.Rendering;

namespace DotNetPal.Cli;

internal sealed record SceneSource(RenderScene Scene, Func<string, RgbaTexture?> Texture, Action? Close = null,
    Action<RenderInstances, int, float>? Advance = null, Func<int, float, CameraFrame>? Camera = null,
    SceneEnvironment? Environment = null) : IDisposable
{
    public void Dispose() => Close?.Invoke();
}

// Only this composition root knows about installed games. The recording
// backend consumes plain RenderScene data and a scene-local image resolver.
internal static class SceneSources
{
    public static Func<string, SceneSource> For(string game, string? root, bool playback, CameraProbe? camera,
        bool terrain, bool vegetation, bool environment)
    {
        if (game == "demo") return id => Demo(id, camera);
        string variable = game switch
        {
            "pal3" => "PAL3_DATA_PATH", "pal3a" => "PAL3A_DATA_PATH", "pal4" => "PAL4_DATA_PATH",
            "pal5" => "PAL5_DATA", "pal5q" => "PAL5Q_DATA",
            _ => throw new ArgumentException($"Unknown game {game}")
        };
        root ??= Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            throw new ArgumentException($"Set {variable} or pass --data pointing to the installation");
        if (game is "pal3" or "pal3a")
            return OpenPol(root, game == "pal3" ? Pal3Profile.Original : Pal3Profile.SideStory, playback, camera);
        if (game == "pal4")
        {
            if (Directory.Exists(Path.Combine(root, "gamedata"))) root = Path.Combine(root, "gamedata");
            return id => OpenBsp(root, id, playback, camera, environment);
        }
        var data = Pal5GameData.Load(root);
        if ((data.Profile == Pal5Profile.Prequel) != (game == "pal5q"))
            throw new ArgumentException("Selected game and data edition do not match");
        return id => OpenMap(data, id, playback, camera, terrain, vegetation, environment);
    }

    private static SceneSource Demo(string id, CameraProbe? camera)
    {
        if (id != "triangle") throw new ArgumentException("The demo scene is triangle");
        var mesh = new RenderMesh([
            new(Vector3.Zero, Vector3.UnitZ, Vector2.Zero, default),
            new(Vector3.UnitX, Vector3.UnitZ, Vector2.UnitX, default),
            new(Vector3.UnitY, Vector3.UnitZ, Vector2.UnitY, default)
        ], [0, 1, 2], hasSecondaryUv: false);
        var surface = new RenderSurface("white", "", Vector3.One, 1, false);
        var scene = new RenderScene([
            new(RenderLayer.World, "base", [new StaticDraw(mesh, surface)]),
            new(RenderLayer.Object, "tinted", [new StaticDraw(mesh, surface with { Tint = Vector3.UnitX })])
        ]);
        InstanceHandle moving = default;
        void Advance(RenderInstances instances, int frame, float delta)
        {
            switch (frame)
            {
                case 0:
                    instances.Create(0, Matrix4x4.Identity);
                    moving = instances.Create(1, Matrix4x4.Identity);
                    break;
                case 1:
                    instances.SetTransform(moving, Matrix4x4.CreateTranslation(delta, 0, 0));
                    instances.SetTransform(moving, Matrix4x4.CreateTranslation(2 * delta, 0, 0));
                    break;
                case 3: instances.SetVisible(moving, false); break;
                case 4:
                    instances.SetTransform(moving, Matrix4x4.Identity);
                    instances.SetVisible(moving, true);
                    break;
                case 5: instances.Destroy(moving); break;
                case 6: moving = instances.Create(1, Matrix4x4.Identity); break;
            }
        }
        return new(scene, _ => new RgbaTexture(1, 1, [255, 255, 255, 255], false), Advance: Advance,
            Camera: camera == null ? null : camera.Demo);
    }

    private static (string Archive, string Entry) Split(string id, string extension)
    {
        string[] parts = id.Replace('\\', '/').Split('/');
        if (parts.Length < 2 || parts.Any(p => string.IsNullOrWhiteSpace(p) || p is "." or ".." || p.Contains(':')))
            throw new ArgumentException($"Invalid archive/block: {id}");
        var archive = parts[0].EndsWith(".cpk", StringComparison.OrdinalIgnoreCase) ? parts[0] : parts[0] + ".cpk";
        string entry = string.Join('/', parts.Skip(1));
        if (!entry.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            entry = parts.Length == 2 ? entry + "/" + entry + extension : entry + extension;
        return (archive, entry);
    }

    private static SceneSource OpenBsp(string root, string id, bool playback, CameraProbe? camera, bool environment)
    {
        var (archive, entry) = Split(id, ".bsp");
        var assets = Pal4WorldAssets.Open(Path.Combine(root, "PALWorld", archive), entry)
            ?? throw new FileNotFoundException($"BSP not found: {id}");
        try
        {
            var prepared = Pal4StaticWorld.Prepare(assets, true);
            var world = prepared.Scene;
            var settings = environment ? Pal4Environment.FromWorld(prepared) : null;
            if (!playback) return new(world, name => Decode(assets.ReadTextureData(name)), assets.Dispose, Environment: settings);

            string scene = Path.GetFileNameWithoutExtension(archive);
            string block = Path.GetFileNameWithoutExtension(entry);
            var objects = new Pal4ObjectAssets(root);
            try
            {
                var placements = new Pal4SceneData(Path.Combine(root, "scenedata.cpk"));
                try
                {
                    var population = placements.GetPopulation(scene, block, block);
                    var props = Pal4PropPlan.Prepare(world, objects, population.Objects);
                    return new(props.Scene, name => Decode(props.ReadTexture(name) ?? assets.ReadTextureData(name)),
                        () => { placements.Dispose(); objects.Dispose(); assets.Dispose(); }, props.Advance,
                        camera?.Pal4(placements, scene, block, prepared.HasSky), settings);
                }
                catch { placements.Dispose(); throw; }
            }
            catch { objects.Dispose(); throw; }
        }
        catch { assets.Dispose(); throw; }
    }

    private static Func<string, SceneSource> OpenPol(string root, Pal3Profile profile, bool playback, CameraProbe? camera)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        int codepage = int.TryParse(Environment.GetEnvironmentVariable(profile.IsPal3A ? "PAL3A_CODEPAGE" : "PAL3_CODEPAGE"),
            out int cp) && cp > 0 ? cp : 936;
        var crc = new Crc32Hash();
        crc.Init();
        var files = new CpkFileSystem(root, crc, codepage);
        var readers = new Pal3Readers(profile);
        return id =>
        {
            bool standalone = id.EndsWith(".cvd", StringComparison.OrdinalIgnoreCase);
            var (archive, entry) = Split(id, standalone ? ".cvd" : ".pol");
            string relative = archive.Equals("basedata.cpk", StringComparison.OrdinalIgnoreCase)
                ? FileConstants.BaseDataCpkFileRelativePath : FileConstants.GetSceneCpkFileRelativePath(archive);
            files.Mount(relative, codepage);
            var path = archive.ToLowerInvariant() + "\\" + entry.Replace('/', '\\');
            string folder = path[..(path.LastIndexOf('\\') + 1)];
            string Resolve(string name)
            {
                if (string.IsNullOrEmpty(name)) return "";
                var full = folder + name.Replace('/', '\\');
                string dds = Pal3TexturePath.ReplaceExtension(full, ".dds");
                return files.FileExists(dds) ? dds : full;
            }
            var draws = new List<StaticDraw>();
            if (!standalone)
            {
                var model = readers.Get<PolFile>().Read(files.ReadAllBytes(path), codepage);
                foreach (var section in Pal3PolSection.Sections(model, name => files.FileExists(Resolve(name))))
                {
                    if (!section.Valid) throw new InvalidDataException($"Invalid POL section {section.Name}");
                    var surface = new RenderSurface(Resolve(section.Diffuse), Resolve(section.Lightmap), Vector3.One, 1, false)
                        { Technique = section.Blend.ToString() };
                    draws.Add(new StaticDraw(RenderMesh.Capture(section), surface));
                }
            }

            var batches = new List<RenderBatch> { new(RenderLayer.World, path, draws) };
            var cvdPath = standalone ? path : Pal3TexturePath.ReplaceExtension(path, ".cvd");
            Pal3CvdPlayer? player = null;
            if (standalone || playback && files.FileExists(cvdPath))
            {
                player = new Pal3CvdPlayer(readers.Get<CvdFile>().Read(files.ReadAllBytes(cvdPath), codepage));
                var parts = player.Sections.Select(part => new StaticDraw(RenderMesh.Capture(part.Mesh.View),
                    new RenderSurface(Resolve(part.Texture), "", Vector3.One, 1, false)
                    { Technique = part.Blend.ToString() })).ToArray();
                batches.Add(new RenderBatch(RenderLayer.Object, cvdPath, parts));
            }

            void Advance(RenderInstances instances, int frame, float dt)
            {
                if (frame == 0)
                {
                    for (int i = 0; i < draws.Count; i++) instances.Create(i, Matrix4x4.Identity);
                    player!.Bind(instances, draws.Count);
                    player.Play(instances, loop: !standalone, speed: standalone ? 1f : Pal3CvdPlayer.SceneSpeed);
                }
                player!.Tick(instances, dt);
            }
            return new SceneSource(new RenderScene(batches),
                name => files.FileExists(name) ? Decode(files.ReadAllBytes(name), name) : null,
                Advance: player == null ? null : Advance, Camera: camera?.Pal3());
        };
    }

    private static SceneSource OpenMap(Pal5GameData data, string id, bool playback, CameraProbe? camera,
        bool terrain, bool vegetation, bool environment)
    {
        if (!int.TryParse(id, out int mapId) || mapId < 0) throw new ArgumentException("Expected a numeric PAL5 map ID");
        var scene = Pal5Scene.Load(data, mapId);
        var arm = camera == null ? null : new Pal5FollowCamera();
        var lighting = environment || vegetation ? Pal5Environment.FromScene(scene) : null;
        var trees = new Dictionary<string, VegetationMesh>(StringComparer.OrdinalIgnoreCase);
        var plants = new List<StaticDraw>();
        var masks = new Dictionary<string, RgbaTexture>(StringComparer.Ordinal);
        var ground = new List<StaticDraw>();
        if (terrain)
        {
            string Layer(int layer) => layer < 0 ? "" : data.TerrainTexturePath(layer) ?? $"missing-terrain-{layer}";
            foreach (var block in scene.Blocks)
            foreach (var patch in block.Terrain.Patches)
            {
                if (!Pal5TerrainMesh.Visible(patch)) continue;
                var ids = Pal5TerrainWeights.Layers(block, patch);
                var weights = Pal5TerrainWeights.Build(block, patch, ids);
                string mask = "generated/terrain/" + Convert.ToHexString(
                    System.Security.Cryptography.SHA256.HashData(weights.Bytes));
                if (!masks.ContainsKey(mask))
                    masks.Add(mask, new RgbaTexture(Pal5TerrainWeights.Size, Pal5TerrainWeights.Size, weights.Bytes, true));
                var surface = new RenderSurface("", "", Vector3.One, 1, false)
                {
                    Technique = "terrain",
                    Blend = new RenderBlend(mask, Layer(ids[0]), Layer(ids[1]), Layer(ids[2]), Layer(ids[3]))
                };
                var mesh = new Pal5TerrainMesh(patch, block.Terrain.LayerRepeat);
                ground.Add(new StaticDraw(RenderMesh.Capture(mesh), surface));
            }
        }

        var models = new Dictionary<uint, Pal5StaticModel?>();
        var draws = new List<StaticDraw>();
        var rotors = new List<(Pal5RotorPlacement Motion, StaticDraw Draw)>();
        foreach (var node in vegetation ? Pal5WorldPlan.Objects(scene) : scene.Nod.Nodes)
        {
            var item = data.FindAsset(node.AssetId);
            if (item == null || !item.FilePath.EndsWith(".dff", StringComparison.OrdinalIgnoreCase) ||
                Pal5ButterflyGroup.FlapPath(item.NormalizedPath) != null ||
                item.NormalizedPath.EndsWith("Effect/YF/EXY_HJ_hoqx01.dff", StringComparison.OrdinalIgnoreCase)) continue;
            if (!models.TryGetValue(node.AssetId, out var model))
                models[node.AssetId] = model = Pal5ModelReader.Read(data, node.AssetId);
            if (model == null) continue;
            var (transform, rotation, _, plant) = Pal5MeshView.PlaceNode(node, item.NormalizedPath, model.Root, model.Cards);
            if (plant) arm?.AddPlant(node.AssetId, model.Sections, transform);
            if (vegetation)
                Pal5Vegetation.AddCanopy(trees, node, model.Cards, rotation, lighting!, arm);
            else if (arm != null)
                foreach (var card in model.Cards) arm.AddCanopy(card.WorldCenter(node, rotation), card.HalfSize(node));
            if (playback && model.Rotor is { } rotor)
            {
                var motion = new Pal5RotorPlacement(node, rotor, transform);
                foreach (var part in rotor.Sections)
                {
                    if (part.Triangles.Length == 0) continue;
                    string name = part.Material.TextureName;
                    string path = name.Length == 0 ? "" : data.ResolveTexturePath(item.NormalizedPath, name) ?? name;
                    var surface = new RenderSurface(path, "", Vector3.One, 1, false) { Technique = "rigid" };
                    rotors.Add((motion, new StaticDraw(RenderMesh.Capture(motion.Geometry(part)), surface)));
                }
            }
            foreach (var part in model.Sections)
            {
                if (part.Triangles.Length == 0) continue;
                var view = new Pal5MeshView(part, Pal5MeshView.Placement(node, part, transform), part.Tint.Length > 0 || part.BeamFrame.HasValue);
                string name = part.Material.TextureName;
                string path = name.Length == 0 ? "" : data.ResolveTexturePath(item.NormalizedPath, name) ?? name;
                var surface = new RenderSurface(path, "", Vector3.One, 1, false)
                    { Technique = part.BeamFrame.HasValue ? "beam" : "surface", Flow = part.Flow };
                draws.Add(new StaticDraw(RenderMesh.Capture(view), surface));
            }
        }
        if (vegetation)
        {
            foreach (var (atlas, batch) in trees)
            {
                string path = data.ResolveTexturePath(string.Empty, atlas) ?? atlas;
                plants.Add(new StaticDraw(RenderMesh.Capture(batch),
                    new RenderSurface(path, "", Vector3.One, 1, false) { Technique = "canopy" }));
            }
            trees.Clear();
            var atlases = new Dictionary<int, string>();
            float[]? Load(int key, string path, float[] regions)
            {
                atlases.Add(key, path);
                var image = DdsReader.Read(data.Vfs.ReadAllBytes(path));
                return Pal5Atlas.Measure(image, regions, Pal5Vegetation.MinAlpha, Pal5Vegetation.Padding);
            }
            var grass = Pal5WorldPlan.GrassEnabled ? Pal5Vegetation.Grass(data, scene, Load) : Enumerable.Empty<GrassBuildStep>();
            foreach (var step in grass)
            {
                if (step.Mesh == null) continue;
                var mesh = RenderMesh.Capture(step.Mesh);
                var surface = new RenderSurface(atlases[step.TextureId], "", lighting!.GrassSun, lighting.GrassShade, false);
                plants.Add(new StaticDraw(mesh, surface with { Technique = "grass-solid" }));
                plants.Add(new StaticDraw(mesh, surface with { Technique = "grass-edge" }));
            }
        }
        arm?.BuildIndex();
        int first = ground.Count + plants.Count + draws.Count;
        draws.AddRange(rotors.Select(r => r.Draw));
        var handles = new InstanceHandle[rotors.Count];
        void Advance(RenderInstances instances, int frame, float dt)
        {
            if (frame == 0)
                for (int i = 0; i < first; i++) instances.Create(i, Matrix4x4.Identity);
            for (int i = 0; i < rotors.Count; i++)
            {
                var pose = rotors[i].Motion.Sample((double)frame * dt);
                if (frame == 0) handles[i] = instances.Create(first + i, pose);
                else instances.SetTransform(handles[i], pose);
            }
        }
        return new(new RenderScene([new(RenderLayer.World, id, ground), new(RenderLayer.Vegetation, id, plants),
                new(RenderLayer.Object, id, draws)]),
            path => masks.TryGetValue(path, out var mask) ? mask :
                data.Vfs.Exists(path) ? Decode(data.Vfs.ReadAllBytes(path), path) : null,
            Advance: rotors.Count == 0 ? null : Advance, Camera: camera?.Pal5(scene, arm!),
            Environment: lighting?.Frame);
    }

    private static RgbaTexture? Decode(byte[]? bytes, string? path = null)
    {
        if (bytes == null) return null;
        if (bytes.AsSpan().StartsWith(PngTexture.Signature)) return PngTexture.Read(bytes);
        if (bytes.AsSpan().StartsWith("DDS "u8))
        {
            var image = DdsReader.Read(bytes);
            return new RgbaTexture(image.Width, image.Height, image.Pixels, true);
        }
        if (path?.EndsWith(".tga", StringComparison.OrdinalIgnoreCase) == true &&
            TgaDecoder.TryDecodeRgba32TopLeft(bytes, out int w, out int h, out byte[] pixels))
            return new RgbaTexture(w, h, pixels, true);
        if (bytes.AsSpan().StartsWith("BM"u8) && BmpFileReader.TryDecodeRgba32TopLeft(bytes, out w, out h, out pixels))
            return new RgbaTexture(w, h, pixels, true);
        return null;
    }
}
