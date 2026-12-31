using System.Numerics;
using Pal.Rendering;
using Pal4.Core.Formats;
using Pal4.Core.Game;
using Pal4.Rendering;

internal static class Pal4InstanceChecks
{
    private sealed class Sink : IInstanceBackend
    {
        public InstanceChange[] Last { get; private set; } = [];
        public void Apply(ReadOnlySpan<InstanceChange> changes) => Last = changes.ToArray();
    }

    public static void Run(Action<bool, string> check)
    {
        string? root = Environment.GetEnvironmentVariable("PAL4_DATA_PATH");
        if (string.IsNullOrEmpty(root)) return;
        if (Directory.Exists(Path.Combine(root, "gamedata"))) root = Path.Combine(root, "gamedata");

        using var objects = new Pal4ObjectAssets(root);
        using var scenes = new Pal4SceneData(Path.Combine(root, "scenedata.cpk"));
        using var scripts = new Pal4ScriptLibrary(Path.Combine(root, "script.cpk"));
        var weapon = scenes.GetPopulation("Q02", "Q02", "Q02").Objects.First(p => p.Model == "WTA");
        check(objects.ReadModel(weapon) is { Count: > 0 } && objects.ReadTexture(weapon, "WTA4") is { Length: > 0 },
            "weapon archive supplies a Q02 world prop and its texture");

        var game = new Pal4GameSession(scripts) { DataRoot = root, SceneData = scenes };
        game.StartAtStoryPoint(Pal4StoryPoints.Find("qingluan-after-opening")!);
        game.RunUntilIdle(20000);
        var camera = new Pal4CameraRig();
        var normal = camera.Resolve(game, true, 0, CameraFrame.Wide);
        check(normal.Target == game.PlayerPosition + Vector3.UnitY * 54 && camera.Distance >= 150,
            "world camera tracks the loaded PAL4 hero");
        game.DebugSetCameraPose(Vector3.UnitX, Vector3.UnitY);
        var pinned = camera.Resolve(game, true, .1f, CameraFrame.Wide,
            (_, _, _, _) => throw new InvalidOperationException("debug camera probed the world"));
        check(pinned.Eye == Vector3.UnitX && pinned.Target == Vector3.UnitY && camera.Distance < 0,
            "pinned camera bypasses collision and releases the previous boom");
        game.DebugClearCameraPose();
        check(camera.Resolve(game, true, 0, CameraFrame.Wide) == normal, "unpin returns to the follow camera");
        camera.StepZoom(true);
        camera.Orbit(0, 1, 0, .1f);

        var pickup = game.Population.Objects.Single(o => o.Name == "item001" && o.Kind == GobKind.Pickup);
        var sink = new Sink();
        using var instances = new RenderInstances(sink);
        var props = new Pal4PropInstances();
        props.Add(pickup, 0);
        props.Tick(instances, game, 0);
        check(instances.Flush() == 1 && sink.Last[0].Visible, "pickup starts visible");
        game.DebugSetPlayerPosition(pickup.Position);
        bool collected = game.TryInteract();
        props.Tick(instances, game, 0);
        check(collected && instances.Flush() == 1 && !sink.Last[0].Visible &&
            sink.Last[0].Kind == InstanceChangeKind.Visibility, "collecting the pickup sends just one visibility change");
        props.Tick(instances, game, 1f / 60f);
        check(instances.Flush() == 0, "a stationary hidden prop stays quiet");

        instances.Clear();
        props.Clear();
        var placement = game.Population.Objects.First(o => o.Kind == GobKind.Animated && o.InitiallyVisible &&
            objects.ReadAnimatedModel(o) != null);
        var animation = objects.ReadAnimatedModel(placement)!;
        props.Add(placement, 0, animation);
        props.Tick(instances, null, 0);
        check(instances.Flush() == animation.Sections.Count, "each rigid section is created once");
        var original = sink.Last.Select(change => change.Transform).ToArray();
        props.Tick(instances, null, .375f);
        int changed = instances.Flush();
        var expected = objects.ReadAnimatedModel(placement)!;
        expected.Sample(.375f);
        bool equivalent = changed > 0 && sink.Last.All(c => c.Kind == InstanceChangeKind.Transform);
        foreach (var change in sink.Last) original[change.Binding] = change.Transform;
        for (int i = 0; i < expected.Sections.Count; ++i)
        {
            var section = expected.Sections[i];
            var vertex = section.Mesh.Vertices[0].Position;
            var local = new Vector3(vertex.X, vertex.Y, vertex.Z);
            var old = Vector3.Transform(local, expected.FrameWorld(section.Frame) * Pal4PropInstances.LocalMatrix(placement))
                + placement.Position;
            equivalent &= Vector3.Distance(old, Vector3.Transform(local, original[i])) < .01f;
        }
        check(equivalent, "instance motion agrees with the previous CPU-baked world positions");
        props.Tick(instances, null, 0);
        check(instances.Flush() == 0, "paused animation leaves instance buffers untouched");

        var replay = Pal4PropPlan.Prepare(new RenderScene([]), objects, [placement]);
        instances.Clear();
        replay.Advance(instances, 0, 0);
        instances.Flush();
        var first = sink.Last.Select(c => c.Transform).ToArray();
        replay.Advance(instances, 1, .375f);
        instances.Flush();
        instances.Clear();
        replay.Advance(instances, 0, 0);
        check(instances.Flush() == first.Length && first.SequenceEqual(sink.Last.Select(c => c.Transform)),
            "replaying the same prepared GOB scene resets handles and animation time");

        instances.Clear();
        props.Clear();
        game.StartAtStoryPoint(new("platform", "platform", "M15", "2", 130201));
        camera.Resolve(game, false, 0, CameraFrame.Wide);
        check(!camera.HasOrbit && camera.Zoom == 1, "new PAL4 map clears previous orbit and zoom");
        var platform = game.Population.Objects.First(o => o.Name == "trans01");
        props.Add(platform, 0);
        props.Tick(instances, game, 0);
        instances.Flush();
        game.RunUntilIdle(20000);
        game.Tick(1.6f);
        game.Tick(1.25f);
        props.Tick(instances, game, 0);
        check(instances.Flush() == 1 && game.TryGetFloatingPlatformPose("trans01", out var pose) &&
            sink.Last[0].Transform.Translation == pose.Position &&
            sink.Last[0].Transform.M11 == MathF.Cos((pose.Rotation.Y - platform.Rotation.Y) * (MathF.PI / 180f)),
            "floating prop follows the session position and applies only the rotation delta");
    }
}
