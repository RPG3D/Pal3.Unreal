using System.Numerics;
using Pal.Rendering;
using Pal4.Core.Formats;
using Pal4.Core.Game;

namespace Pal4.Rendering;

/// <summary>Owns the free orbit, zoom and collision boom for one game session.</summary>
public sealed class Pal4CameraRig
{
    public static CameraFrame Title => new(new Vector3(20, 280, 550), new Vector3(20, 370, 0), 60);

    private readonly Pal4FollowCameraDistance _arm = new();
    private (string? Scene, string? Block)? _block;
    private float? _yaw;
    public bool HasOrbit => _yaw.HasValue;
    public float Zoom { get; private set; } = 1;
    public float Distance => _arm.Distance;

    public void Reset()
    {
        _yaw = null;
        Zoom = 1;
        _block = null;
        _arm.Reset();
    }

    public void StepZoom(bool closer) => Zoom = Math.Clamp(Zoom * (closer ? .88f : 1.12f), .55f, 1.8f);

    public void Orbit(float actorYaw, float turnAxis, float dragDegrees, float dt) =>
        _yaw = MathF.IEEERemainder((_yaw ?? actorYaw) + turnAxis * 120f * dt + dragDegrees, 360f);

    private static Vector2 Forward(float yaw)
    {
        float radians = yaw * (MathF.PI / 180f);
        return new Vector2(MathF.Sin(radians), MathF.Cos(radians));
    }

    public Vector2 Movement(float actorYaw, float lateral, float longitudinal)
    {
        Vector2 forward = Forward(_yaw ?? actorYaw);
        var move = longitudinal * forward + lateral * new Vector2(-forward.Y, forward.X);
        return move.LengthSquared() > 1 ? Vector2.Normalize(move) : move;
    }

    public static float VerticalFov(float aspect) => aspect > 1
        ? CameraFrame.ToVertical(MathF.Min(170, 45f * .75f * aspect), aspect) : 45;

    public CameraFrame Resolve(Pal4GameSession game, bool outdoors, float dt, float aspect,
        Func<string, string, Vector3, Vector3, Vector3>? constrain = null)
    {
        var block = (game.Scene, game.Block);
        if (_block != block || !game.CanWalk)
        {
            if (_block.HasValue && _block != block) Zoom = 1;
            _block = block;
            _yaw = null;
            _arm.Reset();
        }
        if ((game.DebugCameraPose ?? game.ScriptCameraPose) is { } scripted)
        {
            _arm.Reset();
            return new CameraFrame(scripted.Eye, scripted.Target, VerticalFov(aspect), scripted.Roll);
        }

        var desired = Desired(game.PlayerPosition, game.PlayerAngle, game.CameraMode == 2, outdoors);
        Vector3 safe = desired.Eye;
        if (game.Scene is { } scene && game.Block is { } name)
        {
            if (constrain != null) safe = constrain(scene, name, desired.Target, desired.Eye);
            else if (game.SceneData != null) safe = game.SceneData.ConstrainCamera(scene, name, desired.Target, desired.Eye);
        }
        var pose = Follow(desired, safe, game.CameraMode == 2, dt);
        game.FollowCameraPose = pose;
        return new CameraFrame(pose.Eye, pose.Target, VerticalFov(aspect));
    }

    public Pal4CameraPose Desired(Vector3 player, float actorYaw, bool close, bool outdoors)
    {
        var forward = Forward(_yaw ?? actorYaw);
        float distance = (close ? 110f : outdoors ? 350f : 190f) * Zoom;
        float height = (close ? 110f : outdoors ? 205f : 152f) * Zoom;
        var eye = player + new Vector3(-forward.X * distance, height, -forward.Y * distance);
        return new Pal4CameraPose(eye, player + new Vector3(0, 54, 0), 0);
    }

    public Pal4CameraPose Follow(Pal4CameraPose desired, Vector3 safeEye, bool close, float dt)
    {
        var offset = desired.Eye - desired.Target;
        float distance = _arm.Tick(Vector3.Distance(safeEye, desired.Target), dt, close ? 120 : 150);
        var eye = offset.LengthSquared() > 1e-6f ? desired.Target + Vector3.Normalize(offset) * distance : safeEye;
        return new Pal4CameraPose(eye, desired.Target, 0);
    }
}
