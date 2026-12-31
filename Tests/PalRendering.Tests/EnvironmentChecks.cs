using System.Numerics;
using Pal.Rendering;
using Pal.Rendering.NullRhi;
using Pal3.Core.Command.SceCommands;
using Pal3.Rendering;
using Pal4.Core.Game;
using Pal4.Rendering;
using Pal5.Core.Formats;
using Pal5.Core.Game;
using Pal5.Rendering;

internal static class EnvironmentChecks
{
    private static bool Near(float a, float b) => Math.Abs(a-b) < .001f;

    private static Pal5EnvFile EnvironmentFile()
    {
        byte[] bytes = new byte[12 + 0x44];
        BitConverter.TryWriteBytes(bytes, 0x1e240);
        void Field(int offset, float value) => BitConverter.TryWriteBytes(bytes.AsSpan(12 + offset), value);
        Field(0, .8f);
        Field(4, 1);
        Field(8, .4f);
        Field(0x0c, .5f);
        Field(0x18, 30);
        Field(0x1c, 60);
        bytes[12+0x32] = 255;
        Field(0x38, .1f);
        Field(0x3c, .8f);
        BitConverter.TryWriteBytes(bytes.AsSpan(12+0x40), 2003);
        return Pal5EnvFile.Read(bytes);
    }

    public static void Run(Action<bool, string> check)
    {
        var fog = Pal3Environment.Fog(new SceneEnableFogCommand(200,600,1,0,128,255,1));
        check(fog.Target == FogTarget.Scene && fog.Start == 10 && fog.End == 30 &&
            fog.Color.X == 1 && fog.Color.Z == 0 && Near(fog.Coverage(20),.5f), "PAL3A fog units and BGR ordering");
        check(!SceneFog.Create(FogTarget.Scene, Vector3.One, 4, 3).Enabled &&
            !SceneFog.Create(FogTarget.Scene, new Vector3(float.NaN), 0, 3).Enabled &&
            !Pal4Environment.Fog(Pal4FogSettings.None).Enabled, "invalid or inactive fog clears the scene");
        if (Environment.GetEnvironmentVariable("PAL4_DISABLE_FOG") != "1")
        {
            var linear = Pal4Environment.Fog(new Pal4FogSettings(true, .5f,1,1,100,300,.5f,3));
            check(linear.Density == 0 && linear.Coverage(99) == 0 && Near(linear.Coverage(200),.5f) &&
                linear.Coverage(500) == 1 && Near(linear.LinearColor.X, .21764f), "PAL4 mode 3 ignores exponential density");
        }
        var env = EnvironmentFile();
        var info = new Pal5MapInfo(1, "test", null, "a") { UseFog = 0, VisLenScale = 1000, Ambient = .25f, DLit = 3 };
        var surface = Pal5Environment.ResolveFog(env, info, false);
        var scene = Pal5Environment.ResolveFog(env, info with { UseFog = 1 }, false);
        check(surface.Target == FogTarget.Surface && scene.Target == FogTarget.Scene &&
            Near(surface.Start, 100) && Near(surface.End, 800) && scene.Color == Vector3.UnitX &&
            !Pal5Environment.ResolveFog(env, info, true).Enabled, "PAL5 material and scene fog are exclusive");
        var state = Pal5Environment.FromScene(new Pal5Scene { Env = env, Info = info }, 4);
        var light = state.Frame;
        bool sky = Environment.GetEnvironmentVariable("PAL5_DISABLE_SKY") != "1" &&
            Environment.GetEnvironmentVariable("PAL5_SKYBOX") != "0";
        check(light.DirectStrength == 2 && state.SkyboxId == (sky ? 2003u : (uint?)null) && Near(light.Ambient.X, .4f) &&
            Near(light.Fill.X, .6f) && Near(state.RigidAmbient.X, 1.28f) &&
            Near(Vector3.Dot(light.ShadowRight, light.ShadowUp),0) && Near(light.ShadowUp.Length(),1),
            "PAL5 exposure, sky and shadow frame");
        check(Pal5Environment.FromScene(null) == Pal5Environment.Empty && !Pal5Environment.Empty.Frame.Fog.Enabled,
            "unloaded scene has no stale environment");

        var node = new Pal5Node { Id = 42, AssetId = 100, Position = new Vector3(5,6,7) };
        var art = new Pal5UvFrame { U0 = .1f, U1 = .9f, V0 = .2f, V1 = .8f, Atlas = "leaf" };
        Pal5TreeCard[] cards = [new(art, new Vector3(3,5,1), Vector3.Zero, .4f)];
        var batches = new Dictionary<string,VegetationMesh>();
        var arm = new Pal5FollowCamera();
        Pal5Vegetation.AddCanopy(batches, node, cards, Matrix4x4.Identity, state, arm);
        var canopy = batches["leaf"];
        var center = canopy.Vertex(4);
        check(arm.CanopyCount == 1 && canopy.VertexCount == 5 && canopy.CopyIndices().Length == 12 &&
            center.Position == new Vector3(8,11,8) && center.Uv == new Vector2(.5f,.5f) &&
            center.Corner == Vector2.Zero && Near(center.Wind.W,20), "canopy pivot and occlusion share one placement");
        check(canopy.Vertex(0).Corner == new Vector2(-40,40) && center.Wind.X is >= .2f and < .4f &&
            center.Wind.Y is >= .5f and < 1.5f && center.Color.W is >= 0 and < 1,
            "canopy wind ranges and corners");
        var blades = new VegetationMesh(false);
        blades.AddBlade(Vector3.Zero, Vector3.UnitX, 2, 9, new Vector4(.8f,.1f,.2f,.7f), .2f, .9f);
        check(blades.Vertex(0).Position.Y == 2 && blades.Vertex(3).Position.Y == 9 &&
            blades.Vertex(0).Uv == new Vector2(.8f,.7f) && blades.Vertex(3).Uv == new Vector2(.2f,.1f) &&
            blades.Vertex(0).Color.X == .2f && blades.Vertex(2).Color.X == .9f &&
            blades.CopyIndices().SequenceEqual([0,2,1,1,2,3]), "cropped grass quad and wind channel");

        var mesh = RenderMesh.Capture(canopy);
        FrameReport RunProbe(RenderMesh input, SceneEnvironment settings)
        {
            var draw = new StaticDraw(input,new RenderSurface("","",Vector3.One,1,false));
            return NullRhi.Execute(new RenderScene([new RenderBatch(RenderLayer.Vegetation,"plants",[draw])]),
                environment: settings);
        }
        var report = RunProbe(mesh,light);
        var custom = mesh.Custom0.ToArray();
        custom[0].X += 1;
        var changed = new RenderMesh(mesh.Vertices.ToArray(),mesh.Indices.ToArray(),true,mesh.Colors.ToArray(),custom);
        check(report.VegetationDraws == 1 && !report.Matches(RunProbe(changed,light)) &&
            !report.Matches(RunProbe(mesh,light with { Fog = scene })) &&
            report.Matches(RunProbe(RenderMesh.Capture(canopy),light)), "NullRHI detects only wind or fog changes");
    }

    public static void Installed(Action<bool, string> check)
    {
        foreach (var (root,id) in new[] { ("PAL5_DATA",24), ("PAL5Q_DATA",9999) })
        {
            var data = Pal5GameData.Load(Environment.GetEnvironmentVariable(root)
                ?? throw new InvalidOperationException("Missing " + root));
            var scene = Pal5Scene.Load(data,id);
            var settings = Pal5Environment.FromScene(scene);
            int expected = 0;
            var batches = new Dictionary<string,VegetationMesh>();
            var models = new Dictionary<uint,Pal5StaticModel?>();
            var camera = new Pal5FollowCamera();
            var terrain = new List<(Pal5MapBlock, Pal5TerrainPatch)>();
            var nodes = new List<Pal5Node>();
            var plan = Pal5WorldPlan.Collect(scene, terrain, nodes);
            check(nodes.Count == scene.Nod.Nodes.Count && terrain.Count == scene.Blocks.Sum(b =>
                b.Terrain.Patches.Count(Pal5TerrainMesh.Visible)), $"{root} {id} shared upload selection");
            foreach (var node in nodes)
            {
                var asset = data.FindAsset(node.AssetId);
                if (asset == null || !asset.FilePath.EndsWith(".dff",StringComparison.OrdinalIgnoreCase)) continue;
                if (!models.TryGetValue(node.AssetId, out var model))
                    models[node.AssetId] = model = Pal5ModelReader.Read(data,node.AssetId);
                if (model == null || model.Cards.Count == 0) continue;
                var rotation = Pal5TreeCard.Rotation(node);
                expected += model.Cards.Count;
                Pal5Vegetation.AddCanopy(batches,node,model.Cards,rotation,settings,camera);
            }
            int actual = batches.Values.Sum(b => b.Count);
            check(actual > 0 && actual == expected && camera.CanopyCount == expected, $"{root} {id} canopy cards {actual}");
            int tufts = 0, patches = 0;
            var atlases = new HashSet<int>();
            float[] Load(int key, string path, float[] regions)
            {
                if (!atlases.Add(key)) throw new Exception("Duplicate grass atlas upload");
                var image = Pal4.Core.Formats.DdsReader.Read(data.Vfs.ReadAllBytes(path));
                return Pal5Atlas.Measure(image,regions,Pal5Vegetation.MinAlpha,Pal5Vegetation.Padding);
            }
            foreach (var step in Pal5Vegetation.Grass(data,scene,Load))
            {
                if (step.Stage == GrassStage.Patch) ++patches;
                if (step.Mesh is not { } grass) continue;
                if (grass.Count % 3 != 0 || grass.Count > 3 * Pal5Vegetation.MaxTufts)
                    throw new Exception("Invalid grass batching");
                tufts += grass.Count / 3;
                for (int i=0;i<grass.VertexCount;i++)
                {
                    var v = grass.Vertex(i);
                    if (!float.IsFinite(v.Position.LengthSquared()) || v.Color.X is < 0 or > 1)
                        throw new Exception("Invalid grass channel");
                }
            }
            check(patches == plan.GrassPatches && patches == scene.Blocks.Sum(b => b.Terrain.Patches.Count(Pal5Vegetation.HasGrass)) &&
                (id != 24 || tufts > 0), $"{root} {id} grass {tufts} tufts, {patches} patches, {atlases.Count} atlases");
        }
    }
}
