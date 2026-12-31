using System.Numerics;
using Pal4.Core.AngelScript;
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
        check(Enumerable.Range(0, 4).Select(slot => Pal4PartyMembers.ModelFor(slot, true))
                .SequenceEqual(new[] { "102", "104", "107", "105" }) &&
              Pal4DefaultEquipment.SlotForModel("104") == 1 && Pal4DefaultEquipment.IsLinsha("104") &&
              Pal4DefaultEquipment.WeaponsFor("102").Count > 0 && Pal4DefaultEquipment.WeaponsFor("107").Count > 0,
            "Qionghua garb variants retain their original party slots and weapon attachments");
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
        foreach (string variant in new[] { "102", "104", "107" })
        {
            using var assets = new Pal4ActorAssets(Path.Combine(root, "PALActor.cpk"), variant);
            check(assets.Model.BoneCount > 0 && assets.GetAnimation("C01") != null &&
                  assets.Model.Sections.All(s => s.Material.TextureName.Length == 0 || assets.ReadTexture(s.Material.TextureName) is { Length: > 0 }),
                $"Qionghua garb model {variant} has original mesh, idle and textures");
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
        var dialogue = new Pal4GameSession(library, dialogSeconds: 1.4f);
        dialogue.ShowDebugDialog("silent");
        dialogue.BeginDialogPlayback(false);
        for (int i = 0; i < 29; i++) dialogue.Tick(.1f);
        check(dialogue.AutoDialogueEnabled && dialogue.IsDialogVisible, "Silent dialogue remains visible for three seconds");
        dialogue.Tick(.11f);
        check(!dialogue.IsDialogVisible, "Silent dialogue advances at three seconds");
        dialogue.ShowDebugDialog("voiced");
        dialogue.BeginDialogPlayback(true);
        dialogue.Tick(4f);
        check(dialogue.IsDialogVisible, "Dialogue waits for the actual voice");
        dialogue.IsDialogVoicePlaying = false;
        dialogue.Tick(.1f);
        check(!dialogue.IsDialogVisible, "Dialogue resumes when voice stops");

        var garb = new Pal4GameSession(library) { SceneData = data };
        garb.StartAtStoryPoint(new("garb", "garb", "Q06", "QN05", 100101));
        check(Enumerable.Range(0, 4).Select(garb.PlayerModel).SequenceEqual(new[] { "102", "104", "107", "105" }),
            "A Qionghua-era story checkpoint infers the three disciple outfits");
        var savedGarb = garb.CaptureSaveSnapshot();
        var restoredGarb = new Pal4GameSession(library) { SceneData = data };
        check(restoredGarb.StartFromSaveSnapshot(savedGarb) && restoredGarb.PlayerModel(0) == "102" && restoredGarb.PlayerModel(1) == "104",
            "A save restores the explicitly recorded garb before scene loading");
        var legacyGarb = savedGarb with { Garb2 = null };
        var restoredLegacy = new Pal4GameSession(library) { SceneData = data };
        check(restoredLegacy.StartFromSaveSnapshot(legacyGarb) && restoredLegacy.PlayerModel(2) == "107",
            "A legacy save infers disciple garb from its story progress");
        var partial = savedGarb with { Garb2 = new[] { false, true, false, false } };
        var restoredPartial = new Pal4GameSession(library) { SceneData = data };
        check(restoredPartial.StartFromSaveSnapshot(partial) && restoredPartial.PlayerModel(0) == "101" &&
              restoredPartial.PlayerModel(1) == "104" && restoredPartial.PlayerModel(2) == "106",
            "Per-character garb survives a mixed-outfit save");
        var initiation = new Pal4GameSession(library) { SceneData = data };
        initiation.StartAtStoryPoint(new("initiation", "initiation", "Q06", "QN05", 61300));
        initiation.StartFunction("Q06", "func2004");
        for (int i = 0; i < 30000 && initiation.PlayerModel(0) != "102"; i++)
        {
            initiation.Tick(.2f);
            if (initiation.IsDialogVisible) initiation.AdvanceDialog();
            if (initiation.PendingMovie != null) initiation.CompleteMovie();
        }
        check(initiation.PlayerModel(0) == "102" && initiation.PlayerModel(1) == "104" && initiation.PlayerModel(2) == "107",
            "Original initiation script switches the party to Qionghua garb");
        var departure = new Pal4GameSession(library) { SceneData = data };
        departure.StartAtStoryPoint(new("departure", "departure", "Q06", "QN05", 120400));
        departure.StartFunction("Q06", "func2023");
        for (int i = 0; i < 5000 && (departure.PlayerModel(0) != "101" || departure.PlayerModel(2) != "106"); i++)
        {
            departure.Tick(.1f);
            if (departure.IsDialogVisible) departure.AdvanceDialog();
        }
        check(departure.PlayerModel(0) == "101" && departure.PlayerModel(1) == "104" && departure.PlayerModel(2) == "106",
            "Original departure script switches Tianhe and Mengli back individually");
        var leaderGame = new Pal4GameSession(library) { SceneData = data };
        check(leaderGame.StartAtStoryPoint(Pal4StoryPoints.Find("chenzhou-city")!),
            "Chen Zhou solo checkpoint starts");
        for (int i = 0; i < 5000 && !leaderGame.CanWalk; i++) leaderGame.Tick(.05f);
        bool hasLingsha = leaderGame.TryGetPlayerPose(1, out var lingsha);
        check(leaderGame.CanWalk && leaderGame.LeaderSlot == 1 &&
              hasLingsha && lingsha.Visible &&
              Vector3.Distance(lingsha.Position, leaderGame.PlayerPosition) < .01f &&
              leaderGame.TryGetPlayerPose(0, out var tianhe) &&
              Vector3.Distance(tianhe.Position, lingsha.Position) > 100f,
            "Chen Zhou checkpoint controls Lingsha while Tianhe retains his scripted pose");
        var leaderSave = leaderGame.CaptureSaveSnapshot();
        var restoredLeader = new Pal4GameSession(library) { SceneData = data };
        check(leaderSave.LeaderSlot == 1 && restoredLeader.StartFromSaveSnapshot(leaderSave),
            "A save records the selected party leader");
        for (int i = 0; i < 5000 && !restoredLeader.CanWalk; i++) restoredLeader.Tick(.05f);
        restoredLeader.ApplySaveSnapshotAfterReady(leaderSave);
        check(restoredLeader.LeaderSlot == 1 &&
              Vector3.Distance(restoredLeader.PlayerPosition, leaderSave.Position) < .01f,
            "Loading restores the leader and their saved position");
        var legacy = leaderSave with { LeaderSlot = null };
        var legacyLeader = new Pal4GameSession(library) { SceneData = data };
        check(legacyLeader.StartFromSaveSnapshot(legacy) && legacyLeader.LeaderSlot == 1,
            "Legacy Chen Zhou saves recover Lingsha as leader");
        var gate = new Pal4GameSession(library) { SceneData = data };
        gate.StartAtStoryPoint(Pal4StoryPoints.Find("chenzhou-city")!);
        for (int i = 0; i < 5000 && !gate.CanWalk; i++) gate.Tick(.05f);
        bool reachedGate = false;
        for (int i = 0; i < 100 && gate.CanWalk; i++)
        {
            gate.TryWalkPlayer(new Vector2(0, 5));
            gate.Tick(.05f);
            if (gate.IsEventScriptRunning) { reachedGate = true; break; }
        }
        check(reachedGate, "Walking from the Chen Zhou checkpoint reaches the city gate trigger");
        for (int i = 0; i < 300 && !gate.IsDialogVisible; i++) gate.Tick(.05f);
        check(gate.IsDialogVisible && gate.LeaderSlot == 1 && gate.PlayerPosition.Z > 2600,
            "The city gate script moves Lingsha and displays its original dialogue promptly");
        if (gate.IsDialogVisible) gate.AdvanceDialog();
        for (int i = 0; i < 100 && !gate.CanWalk; i++) gate.Tick(.05f);
        check(gate.CanWalk && gate.FaultCount == 0 && gate.AbortCount == 0,
            "Closing the city gate dialogue returns player control");
        check(gate.TryWalkPlayer(new Vector2(0, -10)),
            "Lingsha can walk back into Chen Zhou after the city gate dialogue");
        var blockedDoor = new Pal4GameSession(library) { SceneData = data };
        blockedDoor.StartAtStoryPoint(Pal4StoryPoints.Find("chenzhou-city")!);
        for (int i = 0; i < 5000 && !blockedDoor.CanWalk; i++) blockedDoor.Tick(.05f);
        blockedDoor.DebugSetPlayerPosition(new Vector3(-2294f, 65.06f, -335f));
        check(blockedDoor.StartFunction("Q04", "func1072"), "Chen Zhou blocked-door script starts");
        for (int i = 0; i < 4; i++) blockedDoor.Tick(.05f);
        check(blockedDoor.IsPlayerMoving && !blockedDoor.IsDialogVisible,
            "The blocked-door script waits for the current leader to walk back");
        for (int i = 0; i < 100 && !blockedDoor.IsDialogVisible; i++) blockedDoor.Tick(.05f);
        check(blockedDoor.IsDialogVisible && Math.Abs(blockedDoor.PlayerPosition.Z + 286.00064f) < .1f &&
              !blockedDoor.Vm.StubCallCounts.ContainsKey("giPlayerCurrentWalkTo"),
            "The original blocked-door dialogue follows the current leader reaching the authored destination");
        check(blockedDoor.LastDialogText == "韩菱纱：还是不要进去为好。" && blockedDoor.LastDialogPortrait == "103A",
            "Lingsha's solo blocked-door notice uses her name and portrait");
        if (blockedDoor.IsDialogVisible) blockedDoor.AdvanceDialog();
        for (int i = 0; i < 100 && !blockedDoor.CanWalk; i++) blockedDoor.Tick(.05f);
        check(blockedDoor.CanWalk, "The blocked-door dialogue releases player control");
        foreach (string function in new[] { "func1060", "func1061", "func1070", "func1071" })
        {
            var door = new Pal4GameSession(library) { SceneData = data };
            door.StartAtStoryPoint(Pal4StoryPoints.Find("chenzhou-city")!);
            for (int i = 0; i < 5000 && !door.CanWalk; i++) door.Tick(.05f);
            door.StartFunction("Q04", function);
            for (int i = 0; i < 1000 && !door.IsDialogVisible; i++) door.Tick(.5f);
            check(door.IsDialogVisible && door.LastDialogText.StartsWith("韩菱纱：") && door.LastDialogPortrait == "103A",
                $"Chen Zhou {function} uses Lingsha for its solo door notice");
        }
        var tianheDoor = new Pal4GameSession(library) { SceneData = data };
        tianheDoor.StartAtStoryPoint(Pal4StoryPoints.Find("chenzhou-city")! with { LeaderSlot = 0 });
        for (int i = 0; i < 5000 && !tianheDoor.CanWalk; i++) tianheDoor.Tick(.05f);
        tianheDoor.DebugSetPlayerPosition(new Vector3(-2294f, 65.06f, -335f));
        tianheDoor.StartFunction("Q04", "func1072");
        for (int i = 0; i < 100 && !tianheDoor.IsDialogVisible; i++) tianheDoor.Tick(.05f);
        check(tianheDoor.LastDialogText == "云天河：还是不要进去为好。" && tianheDoor.LastDialogPortrait == "101A",
            "The same door preserves the original Tianhe notice when he is leader");
        foreach (var scenario in new[] {
            (Scene: "Q03", Function: "func1064", Slot: 1, Portrait: "101C", Expected: "韩菱纱", ExpectedPortrait: "103A"),
            (Scene: "Q07", Function: "func1012", Slot: 2, Portrait: "102C", Expected: "柳梦璃", ExpectedPortrait: "106A"),
            (Scene: "Q02", Function: "func1025", Slot: 3, Portrait: "101C", Expected: "慕容紫英", ExpectedPortrait: "105A"),
        })
        {
            var vm = new AsVm(new AsGlobalContext());
            bool available = vm.SetFunctionByName(library.GetModule(scenario.Scene)!, scenario.Function);
            string text = "云天河：房门锁住了……";
            string? portrait = scenario.Portrait;
            Pal4AmbientDialogue.Adapt(vm, scenario.Slot, "", ref text, ref portrait);
            check(available && text == scenario.Expected + "：房门锁住了……" && portrait == scenario.ExpectedPortrait,
                $"Simple unvoiced notice {scenario.Scene}.{scenario.Function} follows party slot {scenario.Slot}");
            text = "云天河：房门锁住了……";
            portrait = scenario.Portrait;
            Pal4AmbientDialogue.Adapt(vm, scenario.Slot, "recorded-voice", ref text, ref portrait);
            check(text == "云天河：房门锁住了……" && portrait == scenario.Portrait,
                "A voiced line keeps its authored speaker and portrait");
        }
        var storyVm = new AsVm(new AsGlobalContext());
        storyVm.SetFunctionByName(library.GetModule("Q04")!, "func2008");
        string storyText = "云天河：房门锁住了……";
        string? storyPortrait = "101A";
        Pal4AmbientDialogue.Adapt(storyVm, 1, "", ref storyText, ref storyPortrait);
        check(storyText == "云天河：房门锁住了……" && storyPortrait == "101A",
            "A complex story scene keeps its scripted speaker even without voice");
        leaderGame.Vm.PushU32(2);
        leaderGame.Vm.Context.Functions.Single(f => f.Name == "giPlayerSetLeader").Invoke(leaderGame.Vm);
        check(leaderGame.LeaderSlot == 2 && leaderGame.TryGetPlayerPose(-1, out var current) &&
              leaderGame.TryGetPlayerPose(2, out var mengli) && current == mengli &&
              leaderGame.TryGetPlayerPose(1, out var former) && former.Position == lingsha.Position,
            "Script leader switches map current player and preserve other party poses");
        leaderGame.Vm.PushU32(9);
        leaderGame.Vm.Context.Functions.Single(f => f.Name == "giPlayerSetLeader").Invoke(leaderGame.Vm);
        check(leaderGame.LeaderSlot == 2, "Invalid script leader slots cannot corrupt party state");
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
