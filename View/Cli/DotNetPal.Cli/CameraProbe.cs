using System.Globalization;
using System.Numerics;
using Pal.Rendering;
using Pal3.Rendering;
using Pal3.Runtime;
using Pal3.Runtime.Navigation;
using Pal4.Core.Game;
using Pal4.Rendering;
using Pal5.Core.Game;
using Pal5.Rendering;

namespace DotNetPal.Cli;

// Deterministic input, not a game session. Each scene gets fresh collision history.
internal sealed record CameraProbe(Vector3 Anchor, float Aspect)
{
    public static CameraProbe? Parse(string? anchor, string? aspect)
    {
        if (anchor == null)
        {
            if (aspect != null) throw new ArgumentException("--aspect requires --camera");
            return null;
        }
        static float Number(string s) =>
            float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float n) && float.IsFinite(n)
                ? n : throw new ArgumentException("Expected a finite camera coordinate or aspect");
        var xyz = anchor.Split(',');
        if (xyz.Length != 3) throw new ArgumentException("Expected --camera X,Y,Z");
        var size = (aspect ?? "16:9").Split(':');
        if (size.Length != 2 || !(Number(size[0]) > 0 && Number(size[1]) > 0))
            throw new ArgumentException("Expected --aspect W:H with positive dimensions");
        float ratio = Number(size[0]) / Number(size[1]);
        if (!(ratio > 0) || !float.IsFinite(ratio)) throw new ArgumentException("Invalid aspect");
        return new(new(Number(xyz[0]), Number(xyz[1]), Number(xyz[2])), ratio);
    }

    private static float Yaw(int frame, float dt) => 30f * (frame * dt) % 360;

    public CameraFrame Demo(int frame, float dt)
    {
        float yaw = Yaw(frame, dt) * MathF.PI / 180;
        return new(Anchor + new Vector3(MathF.Sin(yaw) * 3, 1, MathF.Cos(yaw) * 3), Anchor, 60);
    }

    public Func<int, float, CameraFrame> Pal3()
    {
        var state = new Pal3CameraState();
        var focus = new Vector3(-Anchor.X, Anchor.Y, Anchor.Z);
        return (frame, dt) =>
        {
            var rotation = Pal3CameraRig.OrbitRotation(Pal3CameraRig.DefaultRotation(state.Option), Yaw(frame, dt));
            var eye = focus - SceneUnits.CameraForward(rotation) * state.Distance;
            return Pal3CameraRig.Frame(new CameraPose(eye, rotation, focus), state.Fov);
        };
    }

    public Func<int, float, CameraFrame> Pal4(Pal4SceneData data, string scene, string block, bool outdoors)
    {
        var rig = new Pal4CameraRig();
        return (frame, dt) =>
        {
            var desired = rig.Desired(Anchor, Yaw(frame, dt), false, outdoors);
            var safe = data.ConstrainCamera(scene, block, desired.Target, desired.Eye);
            var pose = rig.Follow(desired, safe, false, dt);
            return new(pose.Eye, pose.Target, Pal4CameraRig.VerticalFov(Aspect));
        };
    }

    public Func<int, float, CameraFrame> Pal5(Pal5Scene scene, Pal5FollowCamera arm)
    {
        return (frame, dt) =>
        {
            float yaw = Yaw(frame, dt) * MathF.PI / 180;
            var (eye, look) = Pal5FollowCamera.Desired(scene, Anchor, new Vector2(MathF.Sin(yaw), MathF.Cos(yaw)));
            arm.ResolveCamera(Anchor, scene, dt, ref eye, ref look);
            return Pal5CameraRig.Authored(eye, look, Pal5FollowCamera.DefaultHorizontalFov);
        };
    }
}
