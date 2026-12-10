using System.Numerics;
using System.Text.Json;
using Pal4.Core.Game;

internal static class Pal4PlatformChecks
{
    public static void Run(Action<bool, string> check)
    {
        string? root = Environment.GetEnvironmentVariable("PAL4_DATA_PATH");
        if (string.IsNullOrEmpty(root)) return;
        if (Directory.Exists(Path.Combine(root, "gamedata"))) root = Path.Combine(root, "gamedata");
        using var library = new Pal4ScriptLibrary(Path.Combine(root, "script.cpk"));
        using var scenes = new Pal4SceneData(Path.Combine(root, "scenedata.cpk"));
        var game = new Pal4GameSession(library) { SceneData = scenes, DataRoot = root };
        check(game.StartAtStoryPoint(new("platform", "platform", "M15", "2", 130201)),
            "Panlong pillar block starts with its floating objects");
        check(game.TryGetFloatingPlatformPose("trans01", out var initial),
            "Original M15/2 trans01 is admitted as an automatic return platform");
        check(game.TryGetFloatingPlatformPose("trans05", out _) && game.TryGetFloatingPlatformPose("trans06", out _),
            "Both original task-group layouts admit silent linear return platforms");
        game.RunUntilIdle(20000);
        game.Tick(1.6f);
        game.Tick(1.25f);
        check(game.TryGetFloatingPlatformPose("trans01", out var halfway) &&
              Vector3.Distance(initial.Position, halfway.Position) > 100 &&
              MathF.Abs(halfway.Rotation.Y - initial.Rotation.Y) > 1,
            "M15/2 trans01 interpolates its authored translation and yaw");
        game.Tick(1.25f);
        check(game.TryGetFloatingPlatformPose("trans01", out var far) &&
              Vector3.Distance(far.Position, new Vector3(-7312.6846f, 902.4878f, -503.2168f)) < .1f,
            "M15/2 trans01 reaches its authored destination");
        game.Tick(1.6f);
        check(game.TryGetFloatingPlatformPose("trans05", out var linear) &&
              Vector3.Distance(linear.Position, new Vector3(-2103.2437f, 2369.463f, 2061.276f)) < .1f &&
              game.TryGetFloatingPlatformPose("trans06", out var secondary) &&
              Vector3.Distance(secondary.Position, new Vector3(-2131.5625f, 2370.442f, 2196.3682f)) < .1f,
            "Both linear task groups reach the original movement targets");
        game.Tick(2.5f);
        check(game.TryGetFloatingPlatformPose("trans01", out var returned) &&
              Vector3.Distance(returned.Position, initial.Position) < .1f,
            "M15/2 trans01 returns to its authored start");
        game.DebugSetPlayerPosition(initial.Position + new Vector3(40f, 8f, -40f));
        Vector3 before = game.PlayerPosition;
        game.Tick(.05f);
        game.Tick(1.6f);
        game.Tick(1.25f);
        check(Vector3.Distance(game.PlayerPosition, before) > 100,
            "The original trans01 collision mesh carries a boarded player");
        game.DebugSetPlayerPosition(new Vector3(-7557.2485f, 907.12036f, -954.804f));
        Vector3 offPlatform = game.PlayerPosition;
        game.Tick(.25f);
        check(game.PlayerPosition == offPlatform,
            "Leaving a platform clears rider ownership and cannot carry the player remotely");
        // trans22 is a tilted, script-only FLOAT, so its authored static pose
        // does not need a frontend motion override. Boarding its real mesh
        // invokes func7022, which hides trans24 through the shared helper.
        game.DebugSetPlayerPosition(new Vector3(-4402.8296f, 5379.0796f, 2906.7625f));
        game.Tick(.05f);
        check(!game.CanSave, "An active platform script cannot be saved without its continuation");
        for (int i = 0; i < 200; i++) game.Tick(.05f);
        check(game.TryGetObjectVisible("trans24", out bool puzzleVisible) && !puzzleVisible && game.FaultCount == 0,
            "Boarding the original tilted trans22 executes its visibility puzzle script");
        for (int i = 0; i < 200; i++) game.Tick(.05f);
        check(game.TryGetObjectVisible("trans24", out puzzleVisible) && !puzzleVisible,
            "Stationary contact does not repeatedly trigger the platform script");

        var recovery = new Pal4GameSession(library) { SceneData = scenes, DataRoot = root };
        recovery.StartAtStoryPoint(new("platform-recovery", "platform-recovery", "M08", "2", 100000));
        recovery.RunUntilIdle(20000);
        recovery.DebugSetPlayerPosition(new Vector3(-478.5353f, 246.92413f, 215.07127f));
        for (int i = 0; i < 1000; i++) recovery.Tick(.05f);
        check(recovery.CanWalk && recovery.FaultCount == 0 &&
              Vector3.Distance(recovery.PlayerPosition, new Vector3(510.35f, 8.04f, 798.16f)) < .1f,
            "The original M08 hazard script restores the player to its authored safe position");

        var jumper = new Pal4GameSession(library) { SceneData = scenes, DataRoot = root };
        jumper.StartAtStoryPoint(new("platform-jump", "platform-jump", "M15", "2", 130201));
        jumper.RunUntilIdle(20000);
        jumper.Tick(1.6f); jumper.Tick(2.5f); jumper.Tick(1.6f); jumper.Tick(2.5f);
        jumper.TryGetFloatingPlatformPose("trans01", out var home);
        jumper.DebugSetPlayerPosition(home.Position + new Vector3(200f, 8f, 0));
        jumper.DebugSetPlayerAngle(-90f);
        check(!jumper.AlwaysJump && jumper.TryJump(.8f),
            "A real floating platform permits jumping onto it without a leaping-area marker");
        for (int i = 0; i < 35; i++) jumper.Tick(.05f);
        check(jumper.CanWalk && Vector3.Distance(jumper.PlayerPosition, home.Position) < 100,
            "A jump lands on the original floating mesh");
        check(jumper.TryWalkPlayer(new Vector2(3, 0)),
            "A player can walk on the floating mesh after landing");

        var exit = new Pal4GameSession(library) { SceneData = scenes, DataRoot = root };
        exit.StartAtStoryPoint(new("platform-exit", "platform-exit", "M15", "2", 130201));
        exit.RunUntilIdle(20000);
        exit.TryGetFloatingPlatformPose("trans01", out var exitStart);
        exit.DebugSetPlayerPosition(exitStart.Position + new Vector3(40, 8, -40));
        exit.Tick(.05f); exit.Tick(1.6f); exit.Tick(2.5f);
        exit.DebugSetPlayerAngle(180f);
        check(exit.TryJump(.8f), "A rider can jump from trans01 to the original solid floor");
        for (int i = 0; i < 35; i++) exit.Tick(.05f);
        check(exit.CanWalk && exit.TryWalkPlayer(new Vector2(0, -3)),
            "The player lands on solid floor and can continue walking after disembarking");

        var dock = new Pal4GameSession(library) { SceneData = scenes, DataRoot = root };
        dock.StartAtStoryPoint(new("platform-dock", "platform-dock", "M15", "2", 130201));
        dock.RunUntilIdle(20000);
        dock.Tick(1.6f); dock.Tick(2.5f);
        dock.TryGetFloatingPlatformPose("trans01", out var dockPose);
        Vector3 seam = dockPose.Position + new Vector3(0, 7.6905f, -74);
        dock.DebugSetPlayerPosition(seam);
        bool stepOff = dock.TryWalkPlayer(new Vector2(-4, 0));
        Vector3 landed = dock.PlayerPosition;
        check(stepOff && MathF.Abs(landed.X - (seam.X - 4)) < .01f && MathF.Abs(landed.Z - seam.Z) < .01f,
            "A docked platform crosses the real shore collision seam without sliding sideways");
        bool stepBack = dock.TryWalkPlayer(new Vector2(4, 0));
        check(stepBack && MathF.Abs(dock.PlayerPosition.X - seam.X) < .01f && MathF.Abs(dock.PlayerPosition.Z - seam.Z) < .01f,
            "The same nearly level platform-to-shore seam is walkable in both directions");
        Vector3 openEdge = dockPose.Position + new Vector3(-80, 7.6905f, 0);
        dock.DebugSetPlayerPosition(openEdge);
        check(!dock.TryWalkPlayer(new Vector2(-4, 0)),
            "A docked platform cannot walk across an unsupported open gap");
        dock.DebugSetPlayerAngle(-90f);
        dock.Tick(.05f);
        check(dock.TryJump(.8f), "Jump fallback remains available across the open gap");

        var shrine = new Pal4GameSession(library) { SceneData = scenes, DataRoot = root };
        shrine.StartAtStoryPoint(new("shrine", "shrine", "M17", "2", 131500));
        shrine.RunUntilIdle(20000);
        shrine.TryGetFloatingPlatformPose("trans02", out var liftHome);
        shrine.Tick(1.1f); shrine.Tick(10f);
        shrine.TryGetFloatingPlatformPose("trans02", out var liftFar);
        Vector3 bank = liftFar.Position + new Vector3(0, 6.8723f, -74);
        shrine.DebugSetPlayerPosition(bank);
        bool aboard = true;
        for (int i = 0; i < 15; i++) aboard &= shrine.TryWalkPlayer(new Vector2(0, 1));
        check(aboard && MathF.Abs(shrine.PlayerPosition.Z - (bank.Z + 15)) < .01f,
            "The original M17 lift's tiny dock gap can be walked onto without sliding");
        bool ashore = true;
        for (int i = 0; i < 15; i++) ashore &= shrine.TryWalkPlayer(new Vector2(0, -1));
        check(ashore && Vector3.Distance(shrine.PlayerPosition, bank) < .1f,
            "The original M17 lift's tiny dock gap can be crossed in reverse");
        shrine.DebugSetPlayerPosition(liftFar.Position + new Vector3(0, 7, -110));
        shrine.Tick(1.1f); shrine.Tick(10f);
        check(shrine.TryGetFloatingPlatformPose("trans02", out var settled) &&
              Vector3.Distance(settled.Position, liftHome.Position) < .1f,
            "The empty M17 lift completes its authored return to the home dock");
        shrine.Tick(.05f); shrine.Tick(1.1f); shrine.Tick(5f);
        check(shrine.TryGetFloatingPlatformPose("trans02", out var recalled) &&
              Vector3.Distance(recalled.Position, liftHome.Position) > 400 &&
              Vector3.Distance(recalled.Position, liftFar.Position) > 400,
            "Waiting at the far dock recalls the empty lift along its original path");
        shrine.Tick(5f);
        check(shrine.TryGetFloatingPlatformPose("trans02", out var arrived) &&
              Vector3.Distance(arrived.Position, liftFar.Position) < .1f,
            "The recalled lift reaches the far dock without a rider");
        shrine.DebugSetPlayerPosition(liftFar.Position + new Vector3(0, 7, -350));
        shrine.Tick(1.1f); shrine.Tick(10f); shrine.Tick(5f);
        check(shrine.TryGetFloatingPlatformPose("trans02", out var quiet) &&
              Vector3.Distance(quiet.Position, liftHome.Position) < .1f,
            "The returned lift stays idle when nobody is waiting near its far dock");

        var recall = new Pal4GameSession(library) { SceneData = scenes, DataRoot = root };
        recall.StartAtStoryPoint(new("recall", "recall", "M17", "2", 131500));
        recall.RunUntilIdle(20000);
        recall.TryGetFloatingPlatformPose("trans01", out var recallHome);
        recall.Tick(1.1f); recall.Tick(5f); recall.Tick(1.1f); recall.Tick(5f);
        // iPad slot 3: the shore is 210.6 units from the platform pivot.
        recall.DebugSetPlayerPosition(new Vector3(36.415485f, .013994217f, 649.536f));
        recall.Tick(.05f); recall.Tick(1.1f); recall.Tick(2.5f);
        check(recall.TryGetFloatingPlatformPose("trans01", out var recalledFromSave) &&
              Vector3.Distance(recalledFromSave.Position, recallHome.Position) > 300,
            "The player's actual iPad shore position recalls trans01 using its mesh size");

        var overlap = new Pal4GameSession(library) { SceneData = scenes, DataRoot = root };
        overlap.StartAtStoryPoint(new("overlap", "overlap", "M17", "2", 131500));
        overlap.RunUntilIdle(20000);
        overlap.Tick(1.1f); overlap.Tick(10f);
        Vector3 overlapPosition = new(-71.87777f, .45323944f, -2601.1177f);
        overlap.DebugSetPlayerPosition(overlapPosition);
        overlap.Tick(.05f); overlap.Tick(1.1f); overlap.Tick(1f);
        check(Vector3.Distance(overlap.PlayerPosition, overlapPosition) > 50,
            "A rider remains attached when the platform overlaps a nearly level shore");

        var travelling = new Pal4GameSession(library) { SceneData = scenes, DataRoot = root };
        travelling.StartAtStoryPoint(new("save-lift", "save-lift", "M17", "2", 131500));
        travelling.RunUntilIdle(20000);
        travelling.TryGetFloatingPlatformPose("trans02", out var saveHome);
        travelling.DebugSetPlayerPosition(saveHome.Position + new Vector3(0, 7.125f, 0));
        travelling.Tick(.05f); travelling.Tick(1.1f); travelling.Tick(5f);
        var options = new JsonSerializerOptions { IncludeFields = true };
        var saved = JsonSerializer.Deserialize<Pal4SaveSnapshot>(
            JsonSerializer.Serialize(travelling.CaptureSaveSnapshot(), options), options)!;
        var restored = new Pal4GameSession(library) { SceneData = scenes, DataRoot = root };
        bool started = Pal4SaveSnapshot.IsUsable(saved) && restored.StartFromSaveSnapshot(saved);
        restored.RunUntilIdle(20000);
        restored.ApplySaveSnapshotAfterReady(saved);
        travelling.TryGetFloatingPlatformPose("trans02", out var savedPose);
        restored.TryGetFloatingPlatformPose("trans02", out var restoredPose);
        check(started && saved.FloatingPlatforms?.Rider == "trans02" &&
              Vector3.Distance(savedPose.Position, restoredPose.Position) < .1f &&
              Vector3.Distance(travelling.PlayerPosition, restored.PlayerPosition) < .1f,
            "A JSON save restores the rider and a lift's in-flight pose");
        travelling.Tick(.5f); restored.Tick(.5f);
        travelling.TryGetFloatingPlatformPose("trans02", out var expectedPose);
        restored.TryGetFloatingPlatformPose("trans02", out var resumedPose);
        check(Vector3.Distance(expectedPose.Position, resumedPose.Position) < .1f &&
              Vector3.Distance(travelling.PlayerPosition, restored.PlayerPosition) < .1f,
            "A restored lift continues the same journey while carrying its rider");

        var multi = new Pal4GameSession(library) { SceneData = scenes, DataRoot = root };
        multi.StartAtStoryPoint(new("platform-multi", "platform-multi", "M15", "2", 130201));
        multi.RunUntilIdle(20000);
        check(multi.TryGetFloatingPlatformPose("trans14", out var multiStart),
            "The original five-leg M15/2 return platform is supported as a complete program");
        multi.DebugSetPlayerPosition(multiStart.Position + new Vector3(40, 8, -40));
        multi.Tick(.05f);
        Vector3 riderStart = multi.PlayerPosition;
        Vector3[] targets = [new(-6761.956f,2866.8262f,1747.3544f), new(-6378.5615f,2866.8262f,851.71277f),
            new(-6838.9316f,2866.8262f,56.23992f), new(-6758.696f,3635.8262f,150.6549f),
            new(-6535.231f,3678.8262f,208.57985f)];
        float[] durations = [6, 5, 5, 5, 1];
        multi.Tick(3f);
        bool forward = true;
        for (int i = 0; i < durations.Length; i++)
        {
            multi.Tick(durations[i]);
            forward &= multi.TryGetFloatingPlatformPose("trans14", out var leg) &&
                       Vector3.Distance(leg.Position, targets[i]) < .1f;
        }
        check(forward && Vector3.Distance(multi.PlayerPosition, riderStart) > 500,
            "Every authored multi-leg waypoint carries the boarded player");
        multi.Tick(3f);
        bool reverse = true;
        for (int i = durations.Length - 1; i >= 0; i--)
        {
            multi.Tick(durations[i]);
            Vector3 target = i == 0 ? multiStart.Position : targets[i - 1];
            reverse &= multi.TryGetFloatingPlatformPose("trans14", out var leg) && Vector3.Distance(leg.Position, target) < .1f;
        }
        check(reverse && Vector3.Distance(multi.PlayerPosition, riderStart) < .2f,
            "Every multi-leg return waypoint restores the rider's original position");
    }
}
