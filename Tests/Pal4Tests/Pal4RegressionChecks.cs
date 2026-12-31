using System.Numerics;
using System.Text;
using System.Text.Json;
using Pal4.Core.AngelScript;
using Pal4.Core.Archive;
using Pal4.Core.Formats;
using Pal4.Core.Game;

internal static class Pal4RegressionChecks
{
    public static void Run(Action<bool, string> check)
    {
        var empty = Pal4StoryProgress.Resolve(0);
        check(empty.Chapter == "" && empty.Title == "", "Fresh-game HUD has safe empty strings");
        check(Pal4StoryProgress.Describe(0, null, null) == "", "HUD is empty before script startup");
        check(Pal4StoryProgress.Describe(10300, "Q01", "Q01") == "序章 · 青鸾峰",
            "Prologue saves do not inherit a later chapter's quest title");
        string label = Pal4StoryProgress.Describe(22300, "M04", "1");
        check(label.Contains("第一章") && label.Contains("礼请天河") && label.Contains("柳府"),
            "HUD/save label includes chapter, quest and map");
        // The free-follow boom eases both directions; scripted camera shots
        // never call this path. A collision far shorter than the boom must not
        // snap the camera onto the character in one frame.
        float retract = Pal4CameraPose.SmoothFollowDistance(500, 100, 1f / 60);
        check(retract > 100 && retract < 500, "Camera eases in when a wall occludes the boom");
        check(Pal4CameraPose.SmoothFollowDistance(500, 100, 0) == 500,
            "A zero-delta frame holds the current boom instead of teleporting");
        float extend = Pal4CameraPose.SmoothFollowDistance(100, 500, 1f / 60);
        check(extend > 100 && extend < 500, "Camera extends smoothly after the wall clears");
        check(500 - retract > extend - 100, "Retraction is faster than extension");
        float floored = 500;
        for (int i = 0; i < 240; i++)
            floored = Pal4CameraPose.SmoothFollowDistance(floored, 20, 1f / 60, 90);
        check(floored >= 90 && floored < 95,
            "The minimum follow distance keeps the boom off the character");
        check(Pal4CameraPose.SmoothFollowDistance(148f, 150f, 1f / 60, 150f) >= 150f,
            "The deadband never preserves a boom below the minimum");

        var raised = new Pal4FollowCameraDistance();
        raised.Tick(122f, 1f / 60, 120f);
        for (int i = 0; i < 240; i++) raised.Tick(122f, 1f / 60, 150f);
        check(raised.Distance >= 150f,
            "Raising the minimum on a camera-mode change reaches the new floor");

        var follow = new Pal4FollowCameraDistance();
        check(follow.Tick(500, 1f / 60) == 500, "The first follow sample snaps to the safe distance");
        follow.Tick(60, 1f / 60, 90);
        float retracted = follow.Distance;
        check(retracted < 500 && retracted > 90, "An occluder eases the boom in");
        for (int i = 0; i < 10; i++) follow.Tick(500, 1f / 60, 90);
        check(follow.Distance == retracted, "The occlusion hold suppresses an immediate push-out");
        for (int i = 0; i < 90; i++) follow.Tick(500, 1f / 60, 90);
        check(follow.Distance > retracted + 1, "The boom extends after the hold expires");
        for (int i = 0; i < 240; i++) follow.Tick(20, 1f / 60, 90);
        check(follow.Distance >= 90 && follow.Distance < 95,
            "A sustained occluder never moves the boom below the minimum");

        // An alpha byte of 100 is ASCII 'd': the former name scanner consumed
        // it as part of 'Alpha' and silently used the wrong default colour.
        byte[] fixture = EffectFixture();
        var effect = Pal4EffectDefinition.Parse("fixture", fixture)!;
        check(effect.Objects.Count == 2, "EFT keeps independent objects sharing one texture");
        check(effect.Objects[0].VertexColor.A == 100 && effect.Objects[1].VertexColor.A == 255,
            "EFT length-prefixed attributes preserve alpha bytes");
        check(effect.Objects[0].Width == 64 && effect.Objects[1].Width == 20,
            "One EFT object's dimensions do not overwrite another");
        bool truncated = false;
        try { Pal4EffectDefinition.Parse("truncated", fixture[..^1]); }
        catch (InvalidDataException) { truncated = true; }
        check(truncated, "Truncated EFT fails with a bounded format error");

        var repeated = Pal4EffectDefinition.Parse("references", ReferenceFixture(pulse: false))!;
        check(repeated.Objects.Count == 2 && repeated.Objects.All(o => o.Label == "sprite") &&
            repeated.Objects[0].Sample(1, true).Rotation.Z == 10 &&
            repeated.Objects[1].Sample(1, true).Rotation.Z == -10,
            "Synthetic ObjectList keeps repeated references, independent tracks, and excludes unused definitions");
        var scalePulse = Pal4EffectDefinition.Parse("pulse", ReferenceFixture(pulse: true))!.Objects[0];
        check(Vector3.Distance(scalePulse.Sample(1.21f, false).Scale, Vector3.One) < 0.0001f,
            "Synthetic additive scale pulse does not flip or collapse the sprite");

        string? root = Environment.GetEnvironmentVariable("PAL4_DATA_PATH");
        if (string.IsNullOrEmpty(root))
        {
            Console.WriteLine("SKIP PAL4 corpus/save checks (set PAL4_DATA_PATH to enable)");
            return;
        }
        if (Directory.Exists(Path.Combine(root, "gamedata"))) root = Path.Combine(root, "gamedata");
        using var library = new Pal4ScriptLibrary(Path.Combine(root, "script.cpk"));
        using var sceneData = new Pal4SceneData(Path.Combine(root, "scenedata.cpk"));

        var musicGame = new Pal4GameSession(library) { SceneData = sceneData };
        check(musicGame.StartAtStoryPoint(Pal4StoryPoints.Find("qingluan-after-opening")!),
            "The BGM fixture enters M01/1");
        Settle(musicGame);
        uint cutsceneTrack = (uint)musicGame.Vm.PushObject("p24");
        Call(musicGame, "giScriptMusicPlay", cutsceneTrack, 2, F(0), F(0));
        check(musicGame.CurrentMusic == "p24", "Script music overrides the current area's BGM");
        Call(musicGame, "giScriptMusicStop", 2, F(2.5f));
        musicGame.Tick(0.05f);
        musicGame.RunUntilIdle(100);
        check(musicGame.CurrentMusic == "p03", "A script stop in restore mode selects M01/1's own area music");
        Call(musicGame, "giScriptMusicPlay", cutsceneTrack, 2, F(0), F(0));
        Call(musicGame, "giScriptMusicStop", 0, F(2.5f));
        musicGame.Tick(0.05f);
        check(musicGame.CurrentMusic == null, "A script stop in silence mode leaves BGM stopped");
        Call(musicGame, "giScriptMusicStop", 1, F(2.5f));
        musicGame.Tick(0.05f);
        Call(musicGame, "giArenaMusicStop", F(2.5f));
        musicGame.RunUntilIdle(100);
        check(musicGame.CurrentMusic == null, "An explicit area stop suppresses an in-flight BGM restore");

        // EVF trigger diagnostics: the 韩菱纱 volume is a prism, and the
        // point test must agree with the geometry the crossing path uses.
        var hanTrigger = sceneData.GetTriggers("M01", "1")?
            .FirstOrDefault(trigger => trigger.Name == "ev_M01_1_6");
        check(hanTrigger != null, "M01/1 exposes the 韩菱纱 trigger volume");
        var insideHan = new Vector3(-1070f, 45f, 1980f);
        check(hanTrigger != null && Pal4BlockCollision.IsInsideTriggerBounds(hanTrigger, insideHan),
            "The 韩菱纱 trigger quad reports points within its bounds");
        check(hanTrigger != null && !Pal4BlockCollision.IsInsideTriggerBounds(hanTrigger, new Vector3(0f, 45f, 0f)),
            "The trigger bounds test rejects points outside the quad");
        var triggerGame = new Pal4GameSession(library) { SceneData = sceneData };
        check(triggerGame.StartScene("M01", "1"), "M01/1 starts for trigger diagnostics");
        triggerGame.DebugSetPlayerPosition(insideHan - new Vector3(0f, 5f, 0f));
        string triggerState = triggerGame.DebugTriggerState();
        check(triggerState.Contains("ev_M01_1_6") && triggerState.Contains("global0="),
            "trigger-state lists the volume containing the player and the story global");

        // A trigger face can be crossed twice in consecutive frames. The first
        // script owns the lane; the duplicate must not queue a replay.
        var dedup = new Pal4GameSession(library) { SceneData = sceneData };
        dedup.StartAtStoryPoint(Pal4StoryPoints.Find("qingluan-after-opening")!);
        Settle(dedup);
        check(dedup.FireTrigger("ev_M01_1_6"), "The 韩菱纱 trigger starts");
        check(dedup.FireTrigger("ev_M01_1_6"), "A duplicate crossing is accepted as a no-op");
        check(dedup.DebugTriggerState().Contains("queue=0"),
            "The duplicate trigger never enters the event queue");
        check(dedup.StartScene("Q03", "Q03S"), "An explicit scene jump starts");
        string resetState = dedup.DebugTriggerState();
        check(resetState.Contains("eventVm=False") && resetState.Contains("queue=0"),
            "An explicit scene jump resets the old EVF lane");

        // Weapons are driven by script equipment events, not by action clips.
        var equipment = new Pal4GameSession(library);
        check(!equipment.IsWeaponEquippedForModel("101"),
            "Party weapons start hidden until a script equips one");
        Call(equipment, "giAddPlayerEquip", 0, 3501);
        check(equipment.IsWeaponEquippedForModel("101"),
            "giAddPlayerEquip makes the script-equipped weapon visible");
        Call(equipment, "giRemoveEquipment", 3501, 0);
        check(!equipment.IsWeaponEquippedForModel("101"),
            "giRemoveEquipment hides the weapon again");
        Call(equipment, "giAddPlayerEquip", uint.MaxValue, 3600);
        check(equipment.IsWeaponEquippedForModel("101") &&
              equipment.IsWeaponEquippedForModel("103") &&
              equipment.IsWeaponEquippedForModel("106") &&
              equipment.IsWeaponEquippedForModel("105"),
            "giAddPlayerEquip(-1) equips every party slot");
        Call(equipment, "giRemoveEquipment", 3600, 0);
        check(!equipment.IsWeaponEquippedForModel("223"),
            "Non-party NPC models never use the party weapon slots");

        // Q03S entrance arrows are Animated GOBs: OT01.dff + OT01.anm. The
        // original oscillates its pieces along local Z for ~1.53 s, looping.
        using (var objectAssets = new Pal4ObjectAssets(root))
        {
            GobPlacement? arrow = sceneData.GetPopulation("Q03", "Q03S", "Q03S").Objects
                .FirstOrDefault(obj => obj.Name == "entrance1");
            check(arrow != null, "Q03S entrance1 arrow placement exists");
            Pal4AnimatedProp? animated = arrow == null ? null : objectAssets.ReadAnimatedModel(arrow);
            check(animated != null && animated.Sections.Count > 0,
                "Animated entrance arrow loads DFF frames plus ANM clip");
            if (animated != null)
            {
                check(Math.Abs(animated.Duration - 1.5333f) < 0.01f,
                    "Entrance arrow clip duration matches the shipped ANM");
                bool moves = false;
                foreach (Pal4AnimatedProp.Section section in animated.Sections)
                {
                    animated.Sample(0f);
                    Vector3 start = animated.FrameWorld(section.Frame).Translation;
                    animated.Sample(animated.Duration * 0.4f);
                    Vector3 middle = animated.FrameWorld(section.Frame).Translation;
                    if (Vector3.Distance(start, middle) > 0.5f)
                    {
                        moves = true;
                        break;
                    }
                }

                check(moves, "Entrance arrow ANM oscillates its atomic frames");

                // The shipped OT01 pieces are flat cards in the local XZ
                // plane. After the frame hierarchy (including the 180-degree
                // flip on the middle frame) every section must still be
                // parallel to the ground; a standing card was the on-device
                // symptom of applying the transform in the wrong basis.
                bool flat = true;
                foreach (Pal4AnimatedProp.Section section in animated.Sections)
                {
                    for (int step = 0; step <= 4; step++)
                    {
                        animated.Sample(animated.Duration * step / 4f);
                        Matrix4x4 world = animated.FrameWorld(section.Frame);
                        float minY = float.MaxValue;
                        float maxY = float.MinValue;
                        foreach (BspDrawVertex vertex in section.Mesh.Vertices)
                        {
                            float y = Vector3.Transform(
                                new Vector3(vertex.Position.X, vertex.Position.Y, vertex.Position.Z), world).Y;
                            minY = MathF.Min(minY, y);
                            maxY = MathF.Max(maxY, y);
                        }

                        if (maxY - minY > 0.05f)
                        {
                            flat = false;
                        }
                    }
                }

                check(flat, "Entrance arrow sections stay parallel to the ground");
            }
        }

        // giFlashOut/In{Black,White} drive a full-screen actdrop. The original
        // advances it every frame, independently of the script VM.
        var fade = new Pal4GameSession(library) { SceneData = sceneData };
        fade.SetScreenFade(0f, 1f, 0.5f, white: false);
        check(Math.Abs(fade.ScreenFadeAlpha) < 0.001f && fade.ScreenFadeActive,
            "Black fade-out starts transparent");
        fade.TickScreenFade(0.25f);
        check(Math.Abs(fade.ScreenFadeAlpha - 0.5f) < 0.01f && fade.ScreenFadeActive,
            "Black fade-out interpolates over its duration");
        fade.TickScreenFade(0.25f);
        check(Math.Abs(fade.ScreenFadeAlpha - 1f) < 0.001f && !fade.ScreenFadeActive,
            "Black fade-out completes fully opaque");
        fade.SetScreenFade(1f, 0f, 0.4f, white: true);
        check(fade.ScreenFadeWhite, "White fade-in selects the white actdrop");
        fade.TickScreenFade(0.4f);
        check(Math.Abs(fade.ScreenFadeAlpha) < 0.001f && !fade.ScreenFadeActive,
            "White fade-in completes transparent");
        fade.SetScreenFade(0f, 1f, 0f, white: false);
        check(Math.Abs(fade.ScreenFadeAlpha - 1f) < 0.001f,
            "Zero-duration flash snaps to its target");

        // giCGEffPlay keeps at most one full-screen effect; giCGEffStop clears
        // it. The 石沉溪洞 father memory uses 11 (old TV, the sepia look).
        var cg = new Pal4GameSession(library);
        check(cg.CgEffect == -1 && cg.CgEffectRevision == 0,
            "No full-screen CG effect is active by default");
        Call(cg, "giCGEffPlay", 11);
        check(cg.CgEffect == Pal4CgEffects.OldTelevision && cg.CgEffectRevision == 1,
            "giCGEffPlay(11) starts the old-TV memory grade");
        Call(cg, "giCGEffPlay", 5);
        check(cg.CgEffect == Pal4CgEffects.MotionBlur && cg.CgEffectRevision == 2,
            "A new CG effect replaces the active one");
        Call(cg, "giCGEffStop");
        check(cg.CgEffect == -1 && cg.CgEffectRevision == 3,
            "giCGEffStop clears the active CG effect");
        Call(cg, "giCGEffStop");
        check(cg.CgEffect == -1 && cg.CgEffectRevision == 3,
            "Repeated giCGEffStop is a no-op");
        check(Pal4CgEffects.IsKnown(11) && !Pal4CgEffects.IsKnown(15) &&
              Pal4CgEffects.Name(11) == "old-tv",
            "CG effect ids document the shipped 0..14 table");

        // Q01/Q01 init runs the father memory when story global 0 is 10601;
        // the cutscene brackets itself with giCGEffPlay(11)/giCGEffStop.
        var memory = new Pal4GameSession(library) { SceneData = sceneData };
        memory.SetSharedGlobal(0, 10601);
        check(memory.StartScene("Q01", "Q01"), "The father-memory block starts");
        for (int frame = 0; frame < 400 && memory.CgEffect != Pal4CgEffects.OldTelevision; frame++)
        {
            memory.Tick(0.05f);
        }
        check(memory.CgEffect == Pal4CgEffects.OldTelevision,
            "The 石沉溪洞 father memory raises giCGEffPlay(11)");

        var game = new Pal4GameSession(library) { SceneData = sceneData };
        check(game.StartNewGame() && game.GetSharedGlobal(0) == 0 &&
            Pal4StoryProgress.Resolve(game.GetSharedGlobal(0)).Chapter.Length == 0,
            "Actual NewGame can render its HUD before the first VM tick");
        game = new Pal4GameSession(library) { SceneData = sceneData };
        game.StartAtStoryPoint(Pal4StoryPoints.Find("qingluan-after-opening")!);
        Settle(game);
        Call(game, "giPlayerSetVisible", 1, 1);
        Call(game, "giPlayerSetPos", 1, F(100), F(200), F(300));
        Call(game, "giPlayerSetAng", 1, F(42));
        var snapshot = game.CaptureSaveSnapshot();
        var options = new JsonSerializerOptions { IncludeFields = true };
        snapshot = JsonSerializer.Deserialize<Pal4SaveSnapshot>(JsonSerializer.Serialize(snapshot, options), options)!;
        var loaded = new Pal4GameSession(library) { SceneData = sceneData };
        check(game.CanWalk && loaded.StartFromSaveSnapshot(snapshot), "A controllable party save starts");
        Settle(loaded);
        loaded.ApplySaveSnapshotAfterReady(snapshot);
        check(loaded.TryGetPlayerPose(1, out var party) && party.Visible &&
            party.Position == new Vector3(100, 200, 300) && party.Angle == 42,
            "JSON save round trip restores party position, heading and visibility");
        loaded.ApplySaveSnapshotAfterReady(snapshot with { PlayerVisible = false });
        check(loaded.PlayerVisible,
            "A walkable save with a hidden leader is repaired instead of revived");
        var blockEntry = new Pal4GameSession(library) { SceneData = sceneData };
        check(blockEntry.StartScene("Q03", "Q03S"), "Q03/Q03S block entry starts");
        Call(blockEntry, "giPlayerCurrentSetVisible", 0);
        check(!blockEntry.PlayerVisible, "A cutscene can still hide the current player");
        check(blockEntry.StartScene("Q03", "Q03S") && blockEntry.PlayerVisible,
            "Block entry re-shows the leader after a departure cutscene hides the party");
        var npcInteractionGame = new Pal4GameSession(library) { SceneData = sceneData };
        check(npcInteractionGame.StartScene("Q03", "Q03S"), "Q03/Q03S NPC interaction block starts");
        Settle(npcInteractionGame);
        npcInteractionGame.DebugSetPlayerPosition(new Vector3(80.5f, -11.3f, 2400f));
        check(npcInteractionGame.TryInteract() && npcInteractionGame.Vm.CurrentFunctionName == "func4001",
            "NPC interaction prefers a nearby character and starts its talk function");
        for (int frame = 0; frame < 60 && npcInteractionGame.Vm.IsRunning; frame++) npcInteractionGame.Tick(0.05f);
        check(npcInteractionGame.LastDialogText.Contains("刘卫平"),
            "NPC giRandTalkPush/giRandTalk shows the original talk line");
        var oldJson = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(snapshot, options))!;
        oldJson.AsObject().Remove("Players"); oldJson.AsObject().Remove("PlayerVisible"); oldJson.AsObject().Remove("DataBlock");
        var legacy = JsonSerializer.Deserialize<Pal4SaveSnapshot>(oldJson.ToJsonString(), options)!;
        check(legacy.Players == null && legacy.PlayerVisible, "Older version-1 slots retain compatible defaults");

        Pal4EffectPlay? emitted = null;
        game.EffectPlayRequested += request => emitted = request;
        uint handle = (uint)game.Vm.PushObject("H_121");
        Call(game, "giEffectPlayWithPlayer", handle, 1, 0);
        check(emitted is { Name: "H_121", Flags: 1 } && emitted.Position == game.PlayerPosition,
            "EffectPlayWithPlayer consumes effectId before playerId");
        var npcGame = new Pal4GameSession(library) { SceneData = sceneData };
        npcGame.StartScene("Q06", "Q06Q");
        emitted = null;
        npcGame.EffectPlayRequested += request => emitted = request;
        uint npc = (uint)npcGame.Vm.PushObject("MN001");
        uint fx = (uint)npcGame.Vm.PushObject("H_TL01_1");
        Call(npcGame, "giEffectAttachToNpc", npc, fx, 1);
        check(emitted is { Name: "H_TL01_1", Anchor: "attach:npc:MN001:L" },
            "EffectAttachToNpc consumes NPC name before effect name");

        // Q08's two 琼华 elders start hidden in scenedata and the plot uses
        // giNpcBlendIn instead of giSetNpcVisible to reveal them.
        var elderGame = new Pal4GameSession(library) { SceneData = sceneData };
        check(elderGame.StartScene("Q08", "Q08"), "Q08/Q08 elder scene starts");
        uint elder = (uint)elderGame.Vm.PushObject("MN001");
        Call(elderGame, "giNpcBlendIn", elder, F(0), 0);
        check(elderGame.TryGetNpcPose("MN001", out var elderPose) && elderPose.Visible,
            "giNpcBlendIn reveals a scene NPC that starts hidden");

        using var archive = Pal4CpkArchive.Open(Path.Combine(root, "Effect.cpk"));
        int parsed = 0;
        foreach (var entry in archive.Entries)
        {
            if (!entry.IsFile || entry.IsDeleted || !entry.FullPath.EndsWith(".eft", StringComparison.OrdinalIgnoreCase)) continue;
            Pal4EffectDefinition.Parse(entry.Name, archive.ReadAllBytes(entry));
            parsed++;
        }
        check(parsed > 100, $"Typed EFT parser consumed {parsed} original files without bounds errors");
        Pal4EffectDefinition Read(string name) => Pal4EffectDefinition.Parse(name,
            archive.ReadAllBytes(archive.FindByPath($"script/{name}.eft")!))!;
        var ring = Read("H_121");
        check(ring.Objects.Count == 5 && ring.Objects.Count(o => o.Kind == Pal4EffectObjectKind.Cylinder) == 2,
            "Teleport burst retains both authored cylinders");
        var spinner = ring.Objects.Single(o => o.Label == "yzt_3.1");
        check(spinner.Sample(0.3f, false).Rotation.Y != spinner.Sample(0.6f, false).Rotation.Y &&
            !spinner.Sample(1, false).Visible, "Teleport ring rotates then hides on its own task track");
        var gate = Read("H_M04_B");
        check(gate.Objects.Count == 14 && gate.Objects.Any(o => o.ParentTransform != Matrix4x4.Identity),
            "Liu maze gate expands its 14 referenced render instances");
        check(!gate.Objects.Any(o => o.Label == "ggb" || o.Label == "ggb.1"),
            "Unused billboard templates do not overlay the moving ring");
        var blue = gate.Objects.First(o => o.InstancePath == "3:tdt");
        check(blue.VertexColor.B == 237 && blue.VertexColor.R == 54 && blue.VertexColor.A == 150,
            "Liu directional gate keeps its original blue tint and opacity");
        var opposite = gate.Objects.Single(o => o.InstancePath == "4:tdt");
        check(blue.Sample(1, true).Rotation.Z > 0 && opposite.Sample(1, true).Rotation.Z < 0,
            "Repeated ring references retain independent opposing rotation tracks");
        var pulses = gate.Objects.Where(o => o.InstancePath.StartsWith("1:rq2/", StringComparison.Ordinal)).ToArray();
        check(pulses.Length == 8 && pulses.Count(o => o.Sample(0.1f, true).Visible) == 2,
            "Nested glow references preserve all eight staggered instances");
        check(pulses[1].Sample(0.6f, false).Color.W > 0 &&
            MathF.Abs(pulses[1].CycleSeconds - 2.9f) < 0.0001f,
            "Authored stagger times are effect-local, not accumulated between parallel tasks");
        check(MathF.Abs(pulses[0].Sample(0.1f, true).Color.W -
            pulses[0].Sample(pulses[0].CycleSeconds + 0.1f, true).Color.W) < 0.0001f,
            "Looping glow replays its shared timeline even without a hide task");
        var pulse = gate.Objects.First(o => o.InstancePath.StartsWith("0:rq/", StringComparison.Ordinal));
        check(Vector3.Distance(pulse.Sample(1.21f, false).Scale, pulse.ObjectScale) < 0.0001f,
            "Positive/negative scale increments return a pulse to its base size");
    }

    private static uint F(float value) => unchecked((uint)BitConverter.SingleToInt32Bits(value));
    private static void Call(Pal4GameSession game, string name, params uint[] arguments)
    {
        foreach (uint value in arguments.Reverse()) game.Vm.PushU32(value);
        game.Vm.Context.Functions.Single(entry => entry.Name == name).Invoke(game.Vm);
    }
    private static void Settle(Pal4GameSession game)
    {
        for (int frame = 0; frame < 4000 && (frame == 0 || !game.CanWalk); frame++) game.Tick(0.05f);
        if (!game.CanWalk || game.FaultCount != 0 || game.AbortCount != 0)
            throw new Exception("Test scene did not become controllable");
    }
    private static byte[] EffectFixture()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        void Text(string text) { byte[] bytes = Encoding.ASCII.GetBytes(text); writer.Write(bytes.Length); writer.Write(bytes); }
        void Attribute(string name, object value)
        {
            writer.Write(value is string ? 3 : value is float ? 2 : 1); Text(name);
            if (value is string text) Text(text); else if (value is float number) writer.Write(number); else writer.Write((int)value);
        }
        writer.Write(1); writer.Write(1); Text("Effect"); writer.Write(0); writer.Write(1);
        Text("OxnList"); writer.Write(0); writer.Write(2);
        foreach (int i in new[] { 0, 1 })
        {
            Text("BillBordObject"); writer.Write(4);
            Attribute("Attr_BillBord_Texture", "shared.png");
            Attribute("Attr_BillBord_Color_Alpha", i == 0 ? 100 : 255);
            Attribute("Attr_BillBord_Width", i == 0 ? 64f : 20f);
            Attribute("Attr_Label", "sprite" + i);
            writer.Write(0);
        }
        return stream.ToArray();
    }

    private static byte[] ReferenceFixture(bool pulse)
    {
        static Pal4EffectNode Node(string name, Dictionary<string, object>? values = null,
            params Pal4EffectNode[] children) => new(name, values ?? new(), children);
        static Pal4EffectNode Track(string name, float z, int wait) => Node(name, new()
        {
            ["Attr_Task_Expect_Time"] = name == "ScaleTask" ? 0.6f : -1f,
            ["Attr_Task_Wait_Mode"] = wait,
            ["Attr_Task_Scale_x"] = z, ["Attr_Task_Scale_y"] = z, ["Attr_Task_Scale_z"] = z,
            ["Attr_Task_Rotate_z"] = z,
        });
        var target = Node("BillBordObject", new()
        {
            ["Attr_Label"] = "sprite", ["Attr_BillBord_Texture"] = "circle.png",
            ["Attr_BillBord_Width"] = 64f, ["Attr_BillBord_Height"] = 64f,
        });
        var reference = Node("Object", new() { ["ObjectId"] = "sprite" });
        var root = Node("Effect", null,
            Node("ObjectList", null, pulse ? [reference] : [reference, reference]),
            Node("TaskList", null, Node("TASK", new() { ["TaskId"] = 0 }),
                Node("TASK", new() { ["TaskId"] = pulse ? 0 : 1 })),
            Node("TaskParamList", null, Track(pulse ? "ScaleTask" : "RotateTask", pulse ? 0.5f : 10, 2),
                Track(pulse ? "ScaleTask" : "RotateTask", pulse ? -0.5f : -10, pulse ? 1 : 2)),
            Node("OxnList", null, target, Node("BillBordObject", new()
                { ["Attr_Label"] = "unused", ["Attr_BillBord_Texture"] = "unused.png" })));
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        void Text(string text) { byte[] bytes = Encoding.ASCII.GetBytes(text); writer.Write(bytes.Length); writer.Write(bytes); }
        void Write(Pal4EffectNode node)
        {
            Text(node.Name); writer.Write(node.Values.Count);
            foreach (var (key, value) in node.Values)
            {
                writer.Write(value is string ? 3 : value is float ? 2 : 1); Text(key);
                if (value is string text) Text(text); else if (value is float number) writer.Write(number); else writer.Write((int)value);
            }
            writer.Write(node.Children.Count);
            foreach (var child in node.Children) Write(child);
        }
        writer.Write(1); writer.Write(1); Write(root);
        return stream.ToArray();
    }
}
