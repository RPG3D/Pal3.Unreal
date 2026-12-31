using System.Numerics;
using Pal4.Core.Archive;
using Pal4.Core.Formats;

internal static class Pal4SavePointEffectChecks
{
    public static void Run(Action<bool, string> check)
    {
        var parent = new Pal4EffectObject {
            Kind = Pal4EffectObjectKind.Clump, Offset = new(7, 8, 9),
            Rotation = new(0, 0, 90), ObjectScale = new(2, 1, 1),
            Tasks = [new("PlayEffectTask", 3, -1, Vector3.Zero, Vector4.One, false) { PlayLoop = true }]
        };
        var child = new Pal4EffectObject { Kind = Pal4EffectObjectKind.Strip, Parents = [parent] };
        var delayed = child.SampleFrame(4, true);
        check(Vector3.Distance(Vector3.Transform(Vector3.UnitX, delayed.ParentTransform), new(7, 10, 9)) < .0001f,
            "Delayed playback preserves the parent scale-before-rotation convention");
        var moving = new Pal4EffectObject {
            Kind = Pal4EffectObjectKind.Strip, Offset = new(2, 0, 0),
            Tasks = [new("RevoluteTask", 0, 1, Vector3.Zero, Vector4.One, false) { CenterVelocity = Vector3.UnitX }]
        };
        check(Vector3.Distance(moving.Sample(2, false).Position, new(3, 0, 0)) < .0001f,
            "A finite orbit stops its center translation with its rotation");
        var overlapping = new Pal4EffectObject {
            Kind = Pal4EffectObjectKind.Billboard,
            Tasks = [new("ScaleTask", 0, 1, Vector3.One, Vector4.One, true),
                new("ScaleTask", .5f, 1, new(.5f), Vector4.One, true)]
        };
        check(Pal4GpuBillboardTrack.TryCreate(overlapping) == null,
            "Overlapping scale tracks use the CPU evaluator that preserves their captured start values");
        var trail = new Pal4EffectTrailBuffer(new(0, 3, 24, 10, 40));
        var first = Matrix4x4.CreateTranslation(15, 0, 15);
        trail.Tick(0, true, first, Vector3.Zero, new(1, .8f, .5f, 144f / 255));
        trail.Tick(.05f, true, Matrix4x4.Identity, Vector3.Zero, Vector4.One);
        check(trail.Samples.Count == 1 && trail.Samples[0].Transform == first,
            "Rump shadow retains the previous world pose instead of duplicating the moving head");
        trail.Tick(1f / 60, false, Matrix4x4.Identity, Vector3.Zero, Vector4.One);
        check(Math.Abs(trail.Samples[0].Color.W * 255 - 138) < 1,
            "Captured shadow alpha 144 to 138 is reproduced at a 60 Hz update");
        for (int i = 0; i < 200; i++) trail.Tick(.05f, true, first, Vector3.Zero, Vector4.One);
        check(trail.Samples.Count <= 40, "Trail history remains bounded by the authored capacity");
        for (int i = 0; i < 600; i++) trail.Tick(.05f, false, first, Vector3.Zero, Vector4.One);
        check(trail.Samples.Count == 0, "Hidden/completed heads let their remaining trail fade and release");

        string? root = Environment.GetEnvironmentVariable("PAL4_DATA_PATH");
        if (string.IsNullOrEmpty(root)) return;
        if (Directory.Exists(Path.Combine(root, "gamedata"))) root = Path.Combine(root, "gamedata");
        using var archive = Pal4CpkArchive.Open(Path.Combine(root, "Effect.cpk"));
        var effect = Pal4EffectDefinition.Parse("H_065", archive.ReadAllBytes(archive.FindByPath("script/H_065.eft")!))!;
        check(effect.Lifetime >= 7, "One-shot lifetime includes the delayed nested orb's complete four-second track");
        var glow = effect.Objects.Single(o => o.Label == "ggb3");
        var frame = glow.SampleFrame(1.088f, true);
        check(Math.Abs(frame.Pose.Scale.X - 1.656f) < .001f &&
              Math.Abs(frame.Pose.Color.W * 255 - 170.68f) < .1f &&
              Math.Abs(frame.Pose.Color.Y * 255 - 233) < .001f,
            "H_065 captured flare phase preserves hue while scale reverses and alpha fades");
        var center = Vector3.Transform(Vector3.Zero,
            Pal4EffectTransforms.Object(glow, frame.Pose, Vector3.Zero, 1, frame.ParentTransform));
        check(Vector3.Distance(center, new(0, 12.848f, 0)) < .001f,
            "Captured flare elevation includes the parent PositionTask, not a fixed -60 offset");
        var orb = effect.Objects.Single(o => o.Label == "yzt5");
        check(!orb.Sample(2.99f, true).Visible && orb.Sample(3.01f, true).Visible,
            "Nested save-point orb waits for the parent's three-second PlayEffectTask");
        var orbit = effect.Objects.Single(o => o.Label == "tdt");
        check(Vector3.Distance(orbit.Sample(.1875f, true).Position, new(15, 0, -15)) < .001f &&
              orbit.Trail is { Fps: 24, Life: 10, Capacity: 40 },
            "Authored 480-degree orbit and 24 Hz/40-sample shadow settings are retained");
        var fade = orbit.Sample(1.1f, true).Color;
        check(Math.Abs(fade.W * 255 - 50.8f) < .01f && Math.Abs(fade.Y * 255 - 223) < .001f,
            "Overlapping alpha-only fades capture the previous track at their own start time");
        check(Pal4GpuBillboardTrack.TryCreate(glow) == null,
            "Animated parent/rollback tracks cannot silently use the fixed GPU billboard evaluator");
    }
}
