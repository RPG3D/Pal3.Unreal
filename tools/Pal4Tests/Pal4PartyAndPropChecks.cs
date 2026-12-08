using System.Numerics;
using Pal4.Core.Formats;
using Pal4.Core.Game;

internal static class Pal4PartyAndPropChecks
{
    public static void Run(Action<bool, string> check)
    {
        check(Pal4PartyMembers.All.Select(m => m.Slot).SequenceEqual(new[] { 0, 1, 2, 3 }) &&
            Pal4PartyMembers.All.Select(m => m.Model).Distinct().Count() == 4,
            "Party rendering catalog covers all four unique script slots");
        check(Pal4PartyMembers.All[2].Model == "106" && Pal4PartyMembers.All[3].Model == "105",
            "Liu Mengli and Murong Ziying use the non-consecutive original model IDs");
        var effect = new GobPlacement("fixture", "", "mesh", Vector3.Zero, Vector3.Zero, 1,
            GobKind.Effect, true, "", false, 60,
            new Dictionary<string, object?> { ["PAL4_GameObject-effect"] = 4 });
        check(!effect.HasMesh && !(effect with { Parameters = new Dictionary<string, object?> {
            ["PAL4_GameObject-effect"] = 2 } }).HasMesh,
            "EFT editor reference meshes stay hidden for both effect modes");

        string? root = Environment.GetEnvironmentVariable("PAL4_DATA_PATH");
        if (string.IsNullOrEmpty(root)) return;
        if (Directory.Exists(Path.Combine(root, "gamedata"))) root = Path.Combine(root, "gamedata");
        foreach (Pal4PartyMember member in Pal4PartyMembers.All)
        {
            using var assets = new Pal4ActorAssets(Path.Combine(root, "PALActor.cpk"), member.Model);
            check(assets.Model.BoneCount > 0 && assets.GetAnimation("C01") != null,
                $"Party slot {member.Slot} model {member.Model} has a compatible original mesh and idle clip");
            check(assets.Model.Sections.All(section => section.Material.TextureName.Length == 0 ||
                assets.ReadTexture(section.Material.TextureName) is { Length: > 0 }),
                $"Party slot {member.Slot} resolves every authored diffuse texture identifier");
        }
        using var data = new Pal4SceneData(Path.Combine(root, "scenedata.cpk"));
        using var objects = new Pal4ObjectAssets(root);
        var population = data.GetPopulation("M04", "1", "1");
        var lamps = population.Objects.Where(o => o.Model == "ZZA").ToArray();
        check(lamps.Length == 28 && lamps.All(o => !o.HasMesh) &&
            objects.ReadModel(lamps[0]) is { Count: > 0 } && objects.ReadTexture(lamps[0], "ZZA1") is { Length: > 0 },
            "Liu's 28 lantern effect placements do not expose their ZZA editor reference meshes");
        check(!population.Objects.First(o => o.Name == "effDir01").HasMesh,
            "Directional portal's JDumy guide mesh stays hidden");
        var save = population.Objects.First(o => o.Name == "save1");
        check(objects.ReadTexture(save, "H_065.1") is { Length: > 0 } &&
            objects.ReadTexture(save, "H_065.1.png") is { Length: > 0 },
            "Numeric dotted texture identifiers and explicit image filenames resolve to the same save-point asset");
        using var library = new Pal4ScriptLibrary(Path.Combine(root, "script.cpk"));
        using var effects = Pal4.Core.Archive.Pal4CpkArchive.Open(Path.Combine(root, "Effect.cpk"));
        var fog = Pal4EffectDefinition.Parse("w_fog_L3", effects.ReadAllBytes(effects.FindByPath("script/w_fog_L3.eft")!))!.Objects.Single();
        check(fog.MaxParticles == 400 && fog.EmitGap == 0 && fog.BoxEmitter && fog.EmitBox == new Vector3(1000, 0, 1000) && fog.AlphaBlend,
            "Original purple fog retains its 400-particle horizontal box and standard alpha blending");
        check(Math.Abs(fog.ParticleColor(.5f).W * 255 - 20) < .0001f && fog.ParticleColor(1).W == 0,
            "Weather auto-alpha multiplies the colour track, matching native peak alpha 20");
        var iceMist = Pal4EffectDefinition.Parse("Y_006",
            effects.ReadAllBytes(effects.FindByPath("script/Y_006.eft")!))!.Objects.Single();
        check(iceMist.MaxParticles == 150 && iceMist.KeepParticleAltitude && iceMist.EmitRadius == 250f && !iceMist.AlphaBlend,
            "Original ice mist retains its 150 additive particles and flat cylinder radius");
        var rain = Pal4EffectDefinition.Parse("w_rain_L",
            effects.ReadAllBytes(effects.FindByPath("script/w_rain_L.eft")!))!.Objects.Single(o => o.FlatCylinderEmitter);
        check(!rain.KeepParticleAltitude && rain.InitDirection.Y < 0f,
            "A flat cylinder with a downward launch still lets rain fall");
        check(Pal4SceneAtmosphere.WeatherEffect("m04", true) == "w_fog_L3" &&
            Pal4SceneAtmosphere.WeatherEffect("M04", false) == null && Pal4SceneAtmosphere.WeatherEffect("M03", true) == null,
            "Liu's recovered night weather policy cannot spill into day or other scenes");
        foreach (var sample in new[] { (Effect: "H_068", Model: "HY\\OQ18\\OQ18"), (Effect: "H_069", Model: "HY\\OQ19\\OQ19") })
        {
            var definition = Pal4EffectDefinition.Parse(sample.Effect,
                effects.ReadAllBytes(effects.FindByPath($"script/{sample.Effect}.eft")!))!;
            var model = definition.Objects.Single(o => o.Kind == Pal4EffectObjectKind.Clump);
            string path = model.Model.Replace('\\', '/');
            var mesh = effects.FindByPath($"clump/{path}.dff");
            check(model.Model == sample.Model && model.VertexColor.A == 255 && mesh != null &&
                Pal4WorldAssets.BuildDffSections(DffReader.Read(effects.ReadAllBytes(mesh))).Count > 0 &&
                effects.FindByPath($"clump/{path}.png") != null,
                $"{sample.Effect} keeps its real {sample.Model} lantern clump, transforms and texture");
        }
        foreach (var test in new[] { (Story: "liu-residence", Function: "func2002", Slot: 2, Progress: 22300u),
                     (Story: "lakeside-woods", Function: "func2004", Slot: 3, Progress: 110200u) })
        {
            var game = new Pal4GameSession(library) { SceneData = data };
            game.StartAtStoryPoint(Pal4StoryPoints.Find(test.Story)!);
            for (int i = 0; i < 5000 && !game.CanWalk; i++) game.Tick(.05f);
            game.SetSharedGlobal(0, test.Progress);
            bool started = game.StartFunction(game.Scene!, test.Function), visible = false;
            for (int i = 0; started && i < 8000; i++)
            {
                game.Tick(.05f);
                if (game.TryGetPlayerPose(test.Slot, out var pose) && pose.Visible) { visible = true; break; }
                if (!game.Vm.IsRunning && game.Prompts.Current == null) break;
            }
            check(visible && game.FaultCount == 0 && game.AbortCount == 0,
                $"Original {game.Scene}.{test.Function} shows party slot {test.Slot} with a valid scripted pose");
            game.DebugSetCameraPose(new Vector3(100, 200, 300), Vector3.Zero);
            game.Tick(.05f);
            check(game.DebugCameraPose?.Eye == new Vector3(100, 200, 300),
                "Diagnostic camera remains pinned while scripted camera motion advances");
            var scriptedCamera = game.ScriptCameraPose;
            game.DebugClearCameraPose();
            check(!game.DebugCameraPinned && game.ScriptCameraPose == scriptedCamera,
                "Clearing the diagnostic camera preserves the script's active camera");
            game.StartScene("M04", "1");
            check(game.TryGetPlayerPose(test.Slot, out var reset) && !reset.Visible,
                $"A new block hides party slot {test.Slot} until its init explicitly shows it");
        }
    }
}
