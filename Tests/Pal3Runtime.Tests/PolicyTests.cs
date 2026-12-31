using Pal3.Core.Primitives;
using System.Numerics;
using Pal3.Core;
using Pal3.Core.Command;
using Pal3.Core.Command.SceCommands;
using Pal3.Core.Contract.Enums;
using Pal3.Core.DataReader.Scn;
using Pal3.Core.DataReader.Lgt;
using Pal3.Core.DataReader.Bink;
using Pal3.Core.DataReader.Nav;
using Pal3.Core.DataReader.Mv3;
using Pal3.Game.Scene;
using Pal3.Game.GameSystems.Dialogue;
using Pal3.Runtime.Navigation;
using Pal3.Runtime;

internal static class PolicyTests
{
    private sealed class MemoryFiles : IPal3SaveFiles
    {
        public readonly Dictionary<string, string> Saves = new();
        public bool Fail;
        public bool Exists(string name) => Saves.ContainsKey(name);
        public DateTime LastWriteTime(string name) => DateTime.UnixEpoch;
        public string Read(string name) => Saves[name];
        public void WriteAtomic(string name, string text)
        {
            if (Fail) throw new IOException("test failure");
            Saves[name] = text;
        }
    }

    public static void Run(Action<bool, string> check)
    {
        var session = new Pal3Session(Pal3Profile.Original);
        var tile = new NavTile { DistanceToNearestObstacle = 3 };
        var bank = new NavLayer { Width = 6, Height = 2, Tiles =
            [tile, tile, default, default, tile, tile, tile, tile, default, default, tile, tile], Portals = [] };
        var map = new Tilemap(new NavFile([bank], []));
        var area = new ScnObjectInfo { Type = SceneObjectType.JumpableArea, TileMapTriggerRect = new(0, 0, 5, 1) };
        var river = new ScnSceneInfo { CityName = "m01" };
        check(Pal3Traversal.TryRiverLanding(map, river, [area], new(1, 0), 0, out var landing) &&
              landing == new TileCoord(4, 0), "cross river to nearest disconnected bank");
        var start = map.GetWorldPosition(new(1, 0), 0);
        var jump = Pal3Traversal.JumpTarget(map, session.Profile, river, start, 0, -Vector3.UnitX, (_, _) => true);
        check(map.GetTilePosition(jump.Position, jump.Layer).X == 4, "jump clearance and nearest tie");
        var high = new NavLayer { Width = 1, Height = 1, Tiles = [new NavTile { GameBoxYPosition = 100 }], Portals = [] };
        var low = new NavLayer { Width = 1, Height = 1, Tiles = [tile], Portals = [] };
        var floors = new Tilemap(new NavFile([high, low], []));
        var ladder = new ScnObjectInfo { Parameters = [0, 0, 0, 0, 1, 0] };
        var climb = MechanismRoutes.Climb(floors, ladder, default, Vector3.UnitZ, 0, 1);
        check(climb.Up && climb.Height == 5 && climb.ExitLayer == 0 && climb.Exit.Y == 5 &&
            climb.HeightAt(6) == 5, "climb pairs a higher floor with its actual NAV layer");
        var descend = MechanismRoutes.ScriptClimb(default, Vector3.UnitZ, 5, 1, 1.5f, false);
        check(descend.HeightAt(1) == -1.5f && descend.Exit.Y == 3.5f, "script climb clamps the last frame");
        var pedal = MechanismRoutes.Pedal(floors, ladder, default, .5f);
        check(pedal.Layer == 1 && pedal.Entry.Y == 5 && pedal.Exit.Y == 0 && pedal.End.Y == .5f,
            "pedal platform center and exit use distinct heights");
        const string speaker = "蜀中第一丐：\n";
        string longText = new string('甲', 33) + "。\n" + new string('乙', 94);
        var pages = DialogueTextProcessor.Pages(speaker + longText).ToArray();
        check(pages.Length == 2 && pages[0] == speaker + new string('甲', 33) + "。" &&
              pages[1] == speaker + new string('乙', 94), "soft wraps count towards NPC pages");
        var portraitPages = DialogueTextProcessor.Pages(speaker + new string('甲', 161), true).ToArray();
        check(portraitPages.Length == 3 && portraitPages.All(page => page.StartsWith(speaker)) &&
              string.Concat(portraitPages.Select(page => page[speaker.Length..])).Length == 161,
              "portrait pages repeat the name without losing dialogue");
        Mv3Normals(session, check);
        var pose = new Vector3[2];
        Mv3Pose.Sample(new Mv3Mesh { SourceVertexCount = 1, VertexIndices = [0, 0],
            FrameVertices = [new() { X = 1270 }, new() { Y = 1270 }] }, 0, 1, 0.5f, pose);
        check(pose[0] == new Vector3(-0.5f, 0.5f, 0) && pose[1] == pose[0], "MV3 seams sample a shared vertex");
        var files = new MemoryFiles();
        var slots = new Pal3SaveSlots(session, files) { AutoEnabled = true };
        static IEnumerable<ICommand> Capture() => [new SceneLoadCommand("q01", "b")];
        slots.Write(99, Capture());
        check(slots.Read(0) == null && files.Saves.ContainsKey("slot_99_v1.txt") &&
              session.Commands.Parse(slots.Read(99)!).Single() is SceneLoadCommand, "manual slot replay");
        try { slots.Read(100); throw new Exception("invalid slot"); }
        catch (ArgumentOutOfRangeException) { }
        files.Fail = true;
        try { slots.TryAutoSave(1, true, Capture); throw new Exception("write failure swallowed"); }
        catch (IOException) { }
        files.Fail = false;
        check(slots.TryAutoSave(2, true, Capture) && !slots.TryAutoSave(122, true, Capture) &&
              !slots.TryAutoSave(123, false, Capture) && slots.TryAutoSave(124, true, Capture), "autosave interval");

        var sceneActorActions = new Pal3ActorConfig("101", "", null, session, 936);
        sceneActorActions.Actions["c01"] = "C01.MV3";
        sceneActorActions.Actions["c11"] = "C11.MV3";
        sceneActorActions.Actions["j04"] = "J04.MV3";
        var sleepingNpc = new ScnNpcInfo
        {
            Id = 11, Type = ActorType.Dealer, Name = "101",
            InitBehaviour = ActorBehaviourType.Hold, InitAction = "c11", LoopAction = 1
        };
        check(sceneActorActions.IsMainActor && !sceneActorActions.IsPlayerActor(sleepingNpc) &&
              sceneActorActions.InitialAction(session.Profile, sleepingNpc) == "c11" &&
              !sceneActorActions.InitialAutoStand(sleepingNpc) &&
              !sceneActorActions.ShouldPauseInitialHold(sleepingNpc),
            "scene NPC on a 101 model keeps its Hold InitAction");
        var player = new ScnNpcInfo
        {
            Id = 0, Type = ActorType.MainActor, Name = "101",
            InitBehaviour = ActorBehaviourType.None, InitAction = "c11"
        };
        check(sceneActorActions.IsPlayerActor(player) &&
              sceneActorActions.InitialAction(session.Profile, player) == "c01" &&
              sceneActorActions.InitialAutoStand(player), "player actor uses idle action");
        var heldNpc = new ScnNpcInfo
        {
            Id = 12, Type = ActorType.StoryNpc, Name = "110",
            InitBehaviour = ActorBehaviourType.Hold, InitAction = "missing", LoopAction = 0
        };
        check(sceneActorActions.InitialAction(session.Profile, heldNpc) == "c01" &&
              !sceneActorActions.InitialAutoStand(heldNpc) &&
              sceneActorActions.ShouldPauseInitialHold(heldNpc),
            "Hold falls back to idle and pauses frame 0");

        var gameBoxPos = SceneUnits.FromGameBox(new GameBoxVector3(40, 60, 80));
        check(gameBoxPos == new Vector3(-2, 3, 4) &&
              SceneUnits.ToGameBox(gameBoxPos) == new GameBoxVector3(40, 60, 80) &&
              SceneUnits.FromGameBoxDistance(40) == 2 && SceneUnits.FromGameBoxX(40) == -2 &&
              SceneUnits.FromGameBoxY(40) == 2 && SceneUnits.FromGameBoxZ(40) == 2,
            "canonical GameBox position axis/unit conversion");
        check(SceneUnits.FromGameBoxNormal(new GameBoxVector3(1, 2, 3)) == new Vector3(-1, 2, 3) &&
              SceneUnits.FromGameBoxUnitNormal(default) == Vector3.UnitY,
            "canonical GameBox normal conversion");
        check(SceneUnits.FromCvd(new GameBoxVector3(20, 40, 60)) == new Vector3(-1, 3, -2) &&
              SceneUnits.FromCvdScale(new GameBoxVector3(2, 3, 4)) == new Vector3(2, 4, 3),
            "canonical CVD position/scale mapping");
        var cvdQuaternion = SceneUnits.FromCvdQuaternion(new GameBoxQuaternion(0.1f, 0.2f, 0.3f, 0.9f));
        check(cvdQuaternion.X == -0.1f && cvdQuaternion.Y == 0.3f &&
              cvdQuaternion.Z == -0.2f && cvdQuaternion.W == 0.9f,
            "canonical CVD quaternion mapping");
        check(SceneUnits.FromMv3(1270, 2540, -1270) == new Vector3(-1, 2, -1),
            "canonical MV3 position axis/unit conversion");
        Quaternion gameBoxEuler = SceneUnits.FromGameBoxEuler(new GameBoxVector3(0, 90, 0));
        check(Vector3.Distance(Vector3.Transform(Vector3.UnitZ, gameBoxEuler), -Vector3.UnitX) < 1e-5f &&
              Vector3.Distance(Vector3.Transform(Vector3.UnitY, gameBoxEuler), Vector3.UnitY) < 1e-5f,
            "canonical GameBox object Euler");
        Quaternion cameraRotation = Pal3CameraTimeline.Rotation(-33.24f, -19.48f);
        Vector3 cameraForward = SceneUnits.CameraForward(cameraRotation);
        check(Vector3.Distance(cameraForward, new Vector3(0.279f, -0.548f, -0.789f)) < 0.002f &&
              Vector3.Distance(SceneUnits.CameraForward(
                  SceneUnits.CameraRotationFromForward(cameraForward)), cameraForward) < 1e-5f,
            "canonical camera rotation/forward round trip");
        check(SceneUnits.ActorYawFromFacingDirection(54) == -54 &&
              SceneUnits.ActorYawFromFacingDirectionCommand(2) == -90 &&
              SceneUnits.ActorYawFromFacingDegrees(30) == 30 &&
              SceneUnits.RotateActorYawDegrees(10, 40, false) == -30 &&
              SceneUnits.RotateActorYawDegrees(10, 40, true) == -40 &&
              MathF.Abs(SceneUnits.ActorYawFromDirection(new Vector3(1, 0, 0)) - 90f) < 1e-4f,
            "canonical actor yaw rules");
        check(Vector3.Distance(SceneUnits.RotateY(new Vector3(0, 0, 1), 90), new Vector3(1, 0, 0)) < 1e-5f,
            "canonical Y-axis rotation");
        var nightScene = new ScnSceneInfo { CityName = "q01", SceneName = "yn09a", LightMap = 1 };
        var dayScene = new ScnSceneInfo { CityName = "q01", SceneName = "yn09", LightMap = 0 };
        check(Pal3LightingRules.IsNightScene(nightScene, session.Profile) &&
              !Pal3LightingRules.IsNightScene(dayScene, session.Profile) &&
              Pal3LightingRules.GetPropEmission(nightScene) == 0f &&
              Pal3LightingRules.GetPropEmission(dayScene) == 0.7f &&
              Pal3LightingRules.GetPropEmission(new ScnSceneInfo { CityName = "m19", LightMap = 1 }) == 0.7f,
            "PAL3 night scene and prop emission rules");
        var lightNode = new LightNode
        {
            GameBoxWorldMatrix = new GameBoxMatrix4x4
            {
                Xx = 1, Yy = 1, Zz = 1, Tw = 1, Tx = 0, Ty = 0, Tz = 0,
            },
            LightType = GameBoxLightType.Omni,
            LightColor = new Pal3.Core.Primitives.Color(1, 1, 1, 1),
            UseDiffuse = true,
            UseAmbient = true,
            FarStart = 0,
            FarEnd = 20,
            DecayRadius = 40,
            LightDecayType = GameBoxLightDecayType.None,
        };
        var lighting = Pal3SceneLightingData.Create([lightNode], dayScene);
        Vector3 nearLight = lighting.EvaluateVertexLighting(Pal3LightingMode.Geometry,
            new Vector3(0, 0, -0.5f), Vector3.UnitZ);
        Vector3 farLight = lighting.EvaluateVertexLighting(Pal3LightingMode.Geometry,
            new Vector3(0, 0, -2f), Vector3.UnitZ);
        check(lighting.Count == 1 && lighting.Lights[0].Outer == 1 && lighting.Lights[0].Inner == 0 &&
              nearLight == Vector3.One && MathF.Abs(farLight.X - 0.1f) < 1e-4f,
            "LGT canonical conversion and GameBox vertex lighting");
        check(Pal3SceneEffectRules.GetEffectType(new ScnObjectInfo { Name = "+3", EffectModelType = 4 },
                  session.Profile) == GraphicsEffectType.Fire &&
              Pal3SceneEffectRules.GetEffectType(new ScnObjectInfo { Name = "+" }, session.Profile) ==
                  GraphicsEffectType.None &&
              Pal3SceneEffectRules.GetEffectParameter(new ScnObjectInfo { Name = "+3", EffectModelType = 4 },
                  session.Profile) == 4,
            "PAL3 scene effect tag resolution");
        var binkHeader = new byte[44];
        binkHeader[0] = (byte)'B'; binkHeader[1] = (byte)'I'; binkHeader[2] = (byte)'K'; binkHeader[3] = (byte)'i';
        check(BinkOfflineDecoder.CanDecode(binkHeader) && !BinkOfflineDecoder.CanDecode(new byte[12]),
            "pure C# Bink 1 decoder recognizes PAL3 movie headers");
        check(Pal3FireVisualProfile.TryCreate(session.Profile, 4, out var fireProfile) &&
              fireProfile.Type == FireEffectType.Type5 &&
              fireProfile.ModelPath.EndsWith("lamp.pol", StringComparison.OrdinalIgnoreCase) &&
              fireProfile.AnchorYGB == 10 && fireProfile.FlareWidthGB == 30 &&
              !Pal3FireVisualProfile.TryCreate(session.Profile, 9, out _),
            "PAL3 world fire visual profile");

        CameraTracks(check);
        var camera = new Pal3CameraState();
        var outside = new ScnSceneInfo { CityName = "q01", Model = "b", SceneType = SceneType.OutDoor };
        var room = new ScnSceneInfo { CityName = "q01", Model = "room", SceneType = SceneType.InDoor };
        camera.Enter(outside, session.Profile);
        check(camera.FreeRotation && camera.Distance == 46 && camera.Far == 800, "outdoor preset");
        camera.Leave(outside, Quaternion.Identity);
        camera.Enter(room, session.Profile);
        check(!camera.FreeRotation && camera.FocusHeight == 1.6f && camera.Distance == 34, "indoor preset");
        camera.Leave(room, Quaternion.Identity);
        check(camera.Enter(outside, session.Profile) == Quaternion.Identity, "outdoor reentry");
        camera.Queue(Quaternion.Identity, 3);
        camera.Enter(room, session.Profile);
        check(camera.Option == 3 && !camera.FreeRotation, "scripted preset");
        check(camera.Enter(room, session.Profile) == null && camera.Option == 1, "consume queued pose once");
        camera.Follow(default, Vector3.One, Vector3.UnitZ);
        check(camera.Eye == Vector3.One + Vector3.UnitZ && camera.Focus == Vector3.One, "camera cut");
        camera.Follow(camera.Eye, Vector3.One * 2, Vector3.UnitZ);
        check(camera.Focus.X is > 1 and < 2, "damped follow");
        camera.Reset();
        check(camera.Enter(outside, session.Profile) == null, "no camera state across games");
    }

    private static void Mv3Normals(Pal3Session session, Action<bool, string> check)
    {
        // Two faces share vertex 0 across a UV seam. Vertex 4 has the same position
        // but belongs to a separate face. Vertex 5 is only used by a degenerate face.
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("MV3\0"u8);
        foreach (int field in new[] { 100, 1, 1, 0, 1, 0 }) writer.Write(field);
        writer.Write(new byte[4 * 16 + 4 + 4 * 4]); // Empty material
        writer.Write(new byte[64]); // Mesh name
        writer.Write(6);
        writer.Write(new byte[24]); // Bounds
        writer.Write(1); writer.Write(0); // Frame count and tick
        void Vertex(short x, short y, short z)
        {
            writer.Write(x); writer.Write(y); writer.Write(z); writer.Write((ushort)0);
        }
        Vertex(0, 0, 0); Vertex(1, 0, 0); Vertex(0, 1, 0);
        Vertex(0, 0, 2); Vertex(0, 0, 0); Vertex(0, 0, 0);
        writer.Write(2); // UVs
        writer.Write(0f); writer.Write(0f); writer.Write(1f); writer.Write(0f);
        writer.Write(1); writer.Write(0); writer.Write(4); // Attribute count, material, triangle count
        void Triangle(ushort a, ushort b, ushort c, ushort uvA = 0)
        {
            writer.Write(a); writer.Write(b); writer.Write(c);
            writer.Write(uvA); writer.Write((ushort)0); writer.Write((ushort)0);
        }
        Triangle(0, 1, 2);
        Triangle(0, 3, 1, uvA: 1);
        Triangle(4, 2, 3);
        Triangle(5, 5, 5);
        writer.Write(0); // No commands

        var mesh = session.Readers.Get<Mv3File>().Read(stream.ToArray(), 65001).Meshes.Single();
        var n = mesh.GameBoxNormals;
        check(mesh.Uvs[0].X != mesh.Uvs[3].X && n[0] == n[3] &&
              Vector3.Distance(new(n[0].X, n[0].Y, n[0].Z), Vector3.Normalize(new(0, 2, 1))) < 1e-5f,
            "MV3 shared normals use face area across UV seams");
        check(n[6].X == 1 && n[9].Y == 1, "MV3 separate indices and degenerate normal fallback");
    }

    private static void CameraTracks(Action<bool, string> check)
    {
        var state = new Pal3CameraState();
        var view = new CameraPose(new(0, 0, -10), Quaternion.Identity, Vector3.Zero);
        foreach (var game in new[] { Pal3Profile.Original, Pal3Profile.SideStory })
        {
            var timeline = new Pal3CameraTimeline(game);
            var move = timeline.Play(new CameraMoveCommand(-40, 0, -200, 1, 0, 0), view, view.Eye, null, state);
            check((move == null) == game.IsPal3A, "only side story allows asynchronous move");
            timeline.StepMotion(.5f, out _);
            timeline.StepMotion(.5f, out var middle);
            check(middle.Eye.X == 1 && middle.Focus.X == 1, "move preserves camera offset");
            var fade = timeline.Play(new CameraFadeOutWhiteCommand(), middle, view.Eye, null, state)!;
            var orbit = timeline.Play(new CameraOrbitHorizontalCommand(0, 0, 400, 1, 1, 1), view, view.Eye, null, state)!;
            check(move?.ShouldWait() != true && orbit.ShouldWait() && fade.ShouldWait(), "replace only motion");
            timeline.StepFade(1.5f, out _);
            timeline.StepFade(1.5f, out var curtain);
            check(curtain.White && curtain.Alpha == .5f, "white curtain midpoint");
            timeline.StepMotion(.5f, out _);
            timeline.StepMotion(.5f, out var half);
            check(Math.Abs(half.Eye.Length() - 15) < .001f, "linear arm during eased rotation");
            timeline.StepMotion(.5f, out var end);
            check(orbit.ShouldWait() && Vector3.Distance(end.Eye, new(0,0,20)) < .001f, "orbit endpoint");
            check(!timeline.StepMotion(.1f, out _) && !orbit.ShouldWait() && fade.ShouldWait(), "release motion after endpoint");
            timeline.CancelFade();
            check(!fade.ShouldWait() && !timeline.StepFade(1, out _), "cancel without stale fade");
            var push = timeline.Play(new CameraPushCommand(100, 0, 0, 1), view, view.Eye, null, state)!;
            timeline.StepMotion(0, out var pushed);
            check(pushed.Eye.Z == -5 && pushed.Focus == view.Focus, "zero-duration push");
            state.Following = false;
            var missing = timeline.Play(new CameraMoveToDefaultLookAtPointCommand(1), view, view.Eye, null, state);
            check(state.Following && missing == null && !push.ShouldWait() && !timeline.Moving, "no orphaned waiter");
            var shake = timeline.Play(new CameraShakeEffectCommand(.2f, 20), view, view.Eye, null, state)!;
            timeline.StepMotion(.2f, out _);
            timeline.StepMotion(.1f, out var settled);
            check(settled == view, "shake restores pose");
            timeline.CancelMotion();
            check(!shake.ShouldWait(), "reset releases shake");
        }
    }

    public static void Mechanisms(Action<bool, string> check, Pal3StoryController story, ScnSceneInfo scene, bool side)
    {
        var a = new ScnObjectInfo { Id = 5, Type = SceneObjectType.Switch, LinkedObjectId = 7,
            Times = 2, Parameters = [0, 2, 0, 0, 0, 0] };
        var b = a; b.Id = 6;
        var target = new ScnObjectInfo { Id = 7, Type = SceneObjectType.LiftingPlatform };
        var active = new HashSet<int> { 5 };
        var raw = new ScnObjectInfo { Id = 94, GameBoxPosition = new GameBoxVector3(20, 20, 0) };
        var file = new ScnFile(scene, [], [raw]);
        var command = new SceneMoveObjectCommand(raw.Id, 20, 40, 60, 2);
        var move = story.BeginObjectMove(file, raw, SceneUnits.FromGameBox(raw.GameBoxPosition), command)!;
        check(move.Advance(1) == new Vector3(-1.5f, 2, 1.5f) && !move.Complete &&
            move.Advance(0) == new Vector3(-1.5f, 2, 1.5f) && move.Advance(2) == new Vector3(-2,3,3) && move.Complete,
            "scripted object movement respects axes, duration, pause and overshoot");
        check(story.SceneState.TryGetSceneObjectStateOverride(scene.CityName, scene.SceneName, raw.Id, out var savedMove) &&
            story.BeginObjectMove(file, savedMove.ApplyOverrides(raw), move.Target, command) == null,
            "a restored scripted object does not move again when the entry command repeats");
        var chain = new MechanismChain(5);
        check(chain.Visit(7) && !chain.Visit(5) && !chain.Visit(7) && !chain.Visit(ushort.MaxValue), "chain cycle");
        check(story.NextLink(a, target, [a, b], active) == (side ? LinkTransition.Stop : LinkTransition.Delayed),
            "edition link gating");
        active.Add(6);
        check(story.NextLink(a, target, [a, b], active) == (side ? LinkTransition.Focus : LinkTransition.Delayed),
            "link quorum");
        var plan = story.BeginSwitch(scene, ref a, true, target.Type);
        check(side ? plan == null && a.Times == 2 : plan?.Sequence == SwitchSequence.ScriptOnly && a.Times == 1,
            "script-only switch");
        b.Type = SceneObjectType.ElementSwitch;
        b.Times = byte.MaxValue;
        b.CanOnlyBeTriggeredOnce = 1;
        plan = story.BeginSwitch(scene, ref b, true, target.Type);
        check(side ? plan is { Sequence: SwitchSequence.LinkThenScript, PlayLinkSound: true } && b.Times == 0 :
            plan == null && b.Times == byte.MaxValue, "type 2 is not an elemental switch in PAL3");
        if (side)
        {
            a.Type = SceneObjectType.ToggleSwitch;
            plan = story.BeginSwitch(new ScnSceneInfo { CityName = "m06", SceneName = "2" }, ref a, true, target.Type);
            check(plan is { DelayLink: true, FocusLink: false, Sequence: SwitchSequence.ScriptThenLink }, "delayed toggle");
        }
        var lift = new ScnObjectInfo { Id = 8, Parameters = [200, 0, 400, 0, -1, 1] };
        check(MechanismRoutes.RoadLift(scene, lift, 20).Height == -10 &&
              MechanismRoutes.RoadLift(scene, lift, -10).Height == 20, "road lift direction");
        var portal = new ScnObjectInfo { ScriptId = 9, Parameters = [71, 72] };
        var destination = story.DivinePortal(portal, PlayerActorId.JingTian);
        check(destination == (side ? (-10f, 9) : (10f, 71)), "divine tree script selection");
        var rail = new ScnObjectInfo { Id = 9, Times = 255, Parameters = [2, 20, 21] };
        var map = new Tilemap(new NavFile([], []));
        PushPlan? Probe(float z) => story.PlanPush(scene, rail, map, new(0, 0, z), default, Vector3.UnitZ,
            Vector3.UnitX, new(2));
        var push = Probe(-1.6f);
        check(push is { Link: 21, SwitchState: 1 } && !story.SceneState.TryGetSceneObjectStateOverride(
            scene.CityName, scene.SceneName, rail.Id, out _), "probe never saves");
        story.FinishPush(scene, rail, push!.Value);
        check(Probe(-1.6f) == null && Probe(1.6f) is { Link: 21, SwitchState: 0 }, "rail limit and return link");
        var platform = new ScnObjectInfo { Path = new() { NumberOfWaypoints = 2,
            GameBoxWaypoints = [new(0, 0, 0), new(0, 0, 100)] } };
        var route = new CarrierRoute(side ? Pal3Profile.SideStory : Pal3Profile.Original, scene, platform, new(0,0,5));
        check(route[1] == Vector3.Zero && route.TravelTime(route[0], 1) == 1 &&
              route.Exit(default, new(2), false).Z < 0 && route.Exit(default, new(2), true).Z > 0, "carrier direction");
    }
}
