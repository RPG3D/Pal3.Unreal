using System.Numerics;
using Pal4.Core.Archive;
using Pal4.Core.Formats;
using Pal4.Core.Game;

internal static class Pal4GateDirectionChecks
{
    public static void Run(Action<bool, string> check)
    {
        var flipped = Pal4EffectTransforms.Placement(new Vector3(180, 0, 180), 1);
        check(Vector3.Distance(Vector3.TransformNormal(Vector3.UnitZ, flipped), -Vector3.UnitZ) < 0.0001f &&
            Vector3.Distance(Vector3.TransformNormal(Vector3.UnitY, flipped), Vector3.UnitY) < 0.0001f,
            "GOB's X/Z half turns reverse the portal face while keeping it upright");
        var arbitrary = Pal4EffectTransforms.Placement(new Vector3(90, 45, 30), 1);
        check(Vector3.Distance(Vector3.TransformNormal(Vector3.UnitX, arbitrary),
            new Vector3(0.61237244f, 0.35355339f, -0.70710678f)) < 0.0001f,
            "GOB Euler composition preserves local Z/Y/X order in row-vector coordinates");
        var yawOnly = Pal4EffectTransforms.Placement(new Vector3(0, 90, 0), 2);
        check(Vector3.Distance(Vector3.TransformNormal(Vector3.UnitZ, yawOnly), new Vector3(2, 0, 0)) < 0.0001f,
            "Yaw-only actor effects retain their previous facing and scale");

        var captured = new Pal4EffectObject { Kind = Pal4EffectObjectKind.Strip };
        float nativeAngle = MathF.Atan2(1.111969f / 1.8f, 1.572732f / 2f) * 180 / MathF.PI;
        var nativePose = new Pal4EffectPose(Vector3.Zero, new Vector3(0, 0, nativeAngle),
            new Vector3(2, 1.8f, 1), Vector4.One, true);
        var nativeMatrix = Pal4EffectTransforms.Object(captured, nativePose, Vector3.Zero, 1);
        check(Vector3.Distance(Vector3.TransformNormal(Vector3.UnitX, nativeMatrix), new(1.572732f, 1.111969f, 0)) < .00001f &&
            Vector3.Distance(Vector3.TransformNormal(Vector3.UnitY, nativeMatrix), new(-1.235522f, 1.415459f, 0)) < .00001f,
            "EFT rotate-before-scale matches the native D3D9 gate matrix (call 63777270)");

        string? root = Environment.GetEnvironmentVariable("PAL4_DATA_PATH");
        if (string.IsNullOrEmpty(root)) return;
        if (Directory.Exists(Path.Combine(root, "gamedata"))) root = Path.Combine(root, "gamedata");
        using var data = new Pal4SceneData(Path.Combine(root, "scenedata.cpk"));
        var population = data.GetPopulation("M04", "1", "1");
        var directions = population.Objects.Where(o => o.Name.StartsWith("effDir", StringComparison.Ordinal)).ToArray();
        check(directions.Length == 8 && directions.Count(o => Math.Abs(o.Rotation.X - 180) < 0.001f &&
            Math.Abs(o.Rotation.Z - 180) < 0.001f) == 4,
            "Original Liu maze contains eight direction gates, four with authored X/Z half turns");
        var gate = directions.Single(o => o.Name == "effDir05");
        var actualNormal = Vector3.TransformNormal(Vector3.UnitZ, Pal4EffectTransforms.Placement(gate.Rotation, gate.Scale));
        var oldNormal = Vector3.TransformNormal(Vector3.UnitZ,
            Matrix4x4.CreateRotationY(gate.Rotation.Y * MathF.PI / 180f));
        check(Vector3.Dot(Vector3.Normalize(actualNormal), Vector3.Normalize(oldNormal)) < -0.98f,
            "effDir05 no longer loses its nearly opposite authored portal face");

        using var archive = Pal4CpkArchive.Open(Path.Combine(root, "Effect.cpk"));
        Pal4EffectDefinition Read(string name) => Pal4EffectDefinition.Parse(name,
            archive.ReadAllBytes(archive.FindByPath($"script/{name}.eft")!))!;
        var a = Read("H_M04_A"); var b = Read("H_M04_B"); var c = Read("H_M04_C");
        var aCenter = a.Objects.Single(o => o.Label == "tdt.1");
        var bCenter = b.Objects.Single(o => o.Label == "tdt.1");
        check(aCenter.Kind == Pal4EffectObjectKind.Strip && bCenter.Kind == Pal4EffectObjectKind.Strip &&
            Math.Abs(aCenter.Sample(1, true).Rotation.Z + 300) < 0.001f &&
            Math.Abs(bCenter.Sample(1, true).Rotation.Z - 200) < 0.001f && !c.Objects.Any(o => o.Label == "tdt.1"),
            "A/B preserve opposite central spiral tracks; blocked C has no central spiral");
        foreach (var g in directions)
        {
            check(Spin(aCenter, g.Rotation) < 0 && Spin(bCenter, g.Rotation) > 0,
                $"{g.Name} keeps opposite A/B spiral motion in its authored plane");
        }

        using var library = new Pal4ScriptLibrary(Path.Combine(root, "script.cpk"));
        var game = new Pal4GameSession(library) { SceneData = data };
        game.StartScene("M04", "1");
        Pal4EffectPlay? request = null;
        game.EffectPlayRequested += value => request = value;
        uint effect = (uint)game.Vm.PushObject("H_M04_B"), obj = (uint)game.Vm.PushObject("effDir05");
        game.Vm.PushU32(obj); game.Vm.PushU32(0); game.Vm.PushU32(effect);
        game.Vm.Context.Functions.Single(f => f.Name == "giEffectPlayWithOBJ").Invoke(game.Vm);
        check(request?.Rotation == gate.Rotation && request.Position == gate.Position && request.Anchor == "obj:effDir05",
            "Object-bound script effects forward the same complete GOB rotation as ambient effects");
    }

    private static float Spin(Pal4EffectObject obj, Vector3 placement)
    {
        var first = Pal4EffectTransforms.Object(obj, obj.Sample(0.1f, true), placement, 1);
        var next = Pal4EffectTransforms.Object(obj, obj.Sample(0.101f, true), placement, 1);
        Vector3 center = Vector3.Transform(Vector3.Zero, first);
        Vector3 a = Vector3.Normalize(Vector3.Transform(Vector3.UnitX, first) - center);
        Vector3 b = Vector3.Normalize(Vector3.Transform(Vector3.UnitX, next) - Vector3.Transform(Vector3.Zero, next));
        Vector3 normal = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitZ, first));
        return Vector3.Dot(Vector3.Cross(a, b), normal);
    }
}
