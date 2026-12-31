using System.Numerics;
using Pal.Rendering;
using Pal.Rendering.NullRhi;

internal static class InstanceChecks
{
    private sealed class Recorder : IInstanceBackend
    {
        public readonly List<InstanceChange[]> Batches = [];
        public bool RejectNext;
        public void Apply(ReadOnlySpan<InstanceChange> changes)
        {
            if (changes.Length == 0) throw new InvalidOperationException("Empty batch");
            if (RejectNext) { RejectNext = false; throw new IOException("simulated busy host"); }
            Batches.Add(changes.ToArray());
        }
    }

    public static void Run(Action<bool, string> check)
    {
        var sink = new Recorder();
        using var table = new RenderInstances(sink);
        var origin = Matrix4x4.Identity;
        var moved = Matrix4x4.CreateTranslation(2, 3, 4);
        var a = table.Create(0, origin);
        var b = table.Create(0, moved, false);
        table.SetTransform(a, moved);
        var shortLived = table.Create(1, origin);
        table.Destroy(shortLived);
        check(table.Flush() == 2 && table.Count == 2 && sink.Batches.Count == 1 &&
            sink.Batches[0][0].Handle == a && sink.Batches[0][0].Transform == moved &&
            sink.Batches[0][1].Handle == b && !sink.Batches[0][1].Visible,
            "multiple instances share a binding, unpublished removals are free");
        table.SetVisible(b, true);
        table.SetTransform(b, origin);
        table.SetTransform(a, origin);
        table.SetTransform(a, moved);
        check(table.Flush() == 1 && sink.Batches.Last()[0].Kind ==
            (InstanceChangeKind.Visibility | InstanceChangeKind.Transform) &&
            sink.Batches.Last()[0].Handle == b, "writes coalesce and reversals do not reach the host");
        int before = sink.Batches.Count;
        for (int i = 0; i < 1000; i++)
        {
            table.SetTransform(b, origin);
            table.SetVisible(b, true);
            table.Flush();
        }
        check(sink.Batches.Count == before, "one thousand idle frames submit no work");
        table.SetTransform(b, moved);
        sink.RejectNext = true;
        bool rejected = false;
        try { table.Flush(); }
        catch (IOException) { rejected = true; }
        check(rejected && table.Flush() == 1 && sink.Batches.Last()[0].Transform == moved,
            "a rejected batch remains pending until accepted");
        bool invalid = false;
        try { table.SetTransform(a, Matrix4x4.CreateTranslation(float.NaN, 0, 0)); }
        catch (ArgumentException) { invalid = true; }
        check(invalid && table.Flush() == 0, "invalid affine matrices cannot corrupt committed state");
        check(table.Destroy(a) && !table.Destroy(a) && !table.SetTransform(a, origin) && table.Flush() == 1 &&
            sink.Batches.Last()[0].Kind == InstanceChangeKind.Destroy, "destroy invalidates the handle immediately");
        table.Clear();
        var fresh = table.Create(1, origin);
        check(a.Id == fresh.Id && fresh != a && !table.SetVisible(a, false) && !table.Destroy(b) &&
            table.Flush() == 1 && sink.Batches.Last()[0].Visible, "map transitions reject old local IDs");
        table.Dispose();
        table.Dispose();
        check(sink.Batches.Last().Single().Kind == InstanceChangeKind.Destroy &&
            sink.Batches.Last().Single().Handle == fresh, "teardown releases the current generation once");

        var mesh = new RenderMesh([
            new(Vector3.Zero, Vector3.UnitZ, default, default),
            new(Vector3.UnitX, Vector3.UnitZ, default, default),
            new(Vector3.UnitY, Vector3.UnitZ, default, default)
        ], [0, 1, 2]);
        var surface = new RenderSurface("pattern", "", Vector3.One, 1, false);
        var scene = new RenderScene([new(RenderLayer.World, "one", [new StaticDraw(mesh, surface)])]);
        int reads = 0;
        RgbaTexture Load(string _) { reads++; return new RgbaTexture(1, 1, [1, 2, 3, 255], false); }
        var steady = NullRhi.Execute(scene, readTexture: Load, frames: 120);
        check(steady.Playback is { IdleFrames: 119, Unloaded: 1, LiveAfterUnload: 0 } &&
            reads == 1 && steady.Draws == 1, "static playback does not resubmit scene resources");
        PlaybackReport Track(float roll) => NullRhi.Execute(scene, frames: 3, fps: 2, camera: (i, dt) =>
            new CameraFrame(Vector3.UnitX * i * dt, Vector3.UnitZ, 45, i == 2 ? roll : 0)).Playback!;
        var track = Track(5);
        var changed = Track(6);
        check(track.IdleFrames == 2 && track.Frames[1].Camera!.Eye.X == .5f &&
            track.Matches(Track(5)) && !track.Matches(changed) && track.Frames[1] == changed.Frames[1] &&
            track.Frames[2].Fingerprint != changed.Frames[2].Fingerprint, "camera-only changes affect frame fingerprints");
        check(track.Matches(System.Text.Json.JsonSerializer.Deserialize<PlaybackReport>(
            System.Text.Json.JsonSerializer.Serialize(track))!), "camera report round trip");
        var cancelled = NullRhi.Execute(scene, cancelAfter: 0, frames: 120,
            camera: (_, _) => throw new InvalidOperationException("partial camera ran"),
            advance: (_, _, _) => throw new InvalidOperationException("partial scene ran"));
        check(cancelled.Cancelled && cancelled.Playback == null, "cancelled uploads never begin playback");

        FrameReport Run(float x, int budget)
        {
            InstanceHandle handle = default;
            return NullRhi.Execute(scene, budget, frames: 6, fps: 50, advance: (instances, frame, dt) =>
            {
                switch (frame)
                {
                    case 0: handle = instances.Create(0, origin); break;
                    case 1: instances.SetTransform(handle, Matrix4x4.CreateTranslation(x * dt, 0, 0)); break;
                    case 3: instances.SetVisible(handle, false); break;
                    case 4: instances.Destroy(handle); break;
                    case 5: instances.Create(0, moved); break;
                }
            });
        }
        var sample = Run(1, 1);
        var frames = sample.Playback!.Frames;
        check(frames[0].Created == 1 && frames[1].Transforms == 1 && frames[2].Transforms == 0 &&
            frames[3].Visible == 0 && frames[3].Visibility == 1 && frames[4].Destroyed == 1 &&
            frames[5].Visible == 1 && sample.Playback.LiveAfterUnload == 0,
            "headless playback records visibility, movement, reuse and cleanup");
        check(sample.Matches(Run(1, 128)) && !sample.Matches(Run(2, 128)) &&
            !sample.Matches(NullRhi.Execute(scene)), "frame changes participate in baseline comparison separately from geometry");
    }
}
