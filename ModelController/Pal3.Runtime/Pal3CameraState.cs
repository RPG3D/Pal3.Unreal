using System.Numerics;
using Pal3.Core;
using Pal3.Core.Contract.Enums;
using Pal3.Core.DataReader.Scn;

namespace Pal3.Runtime;

/// <summary>Per-session PAL3 camera policy in Y-up scene units. The view applies the pose.</summary>
public sealed class Pal3CameraState
{
    private (ScnSceneInfo Scene, Quaternion Rotation, int Option)? _lastOutdoor;
    private (Quaternion Rotation, int Option)? _pending;
    private Vector3 _velocity;
    private bool _snap = true;

    public bool Following { get; set; } = true;
    public int Option { get; private set; }
    public bool FreeRotation => Option == 0;
    public float Distance => FreeRotation ? 46 : 34;
    public float FocusHeight { get; private set; }
    public float Near { get; private set; } = 1;
    public float Far { get; private set; } = 500;
    public Vector3 Eye { get; private set; }
    public Vector3 Focus { get; private set; }
    public static float InitialVerticalFov { get; } = VerticalFov(24.05f);
    public float Fov => FreeRotation ? VerticalFov(26) : InitialVerticalFov;
    public static float VerticalFov(float horizontal) =>
        360f / MathF.PI * MathF.Atan(MathF.Tan(horizontal * (MathF.PI / 360f)) / (4f / 3f));

    public void SetOption(int option) => Option = option is >= 0 and <= 3
        ? option : throw new ArgumentOutOfRangeException(nameof(option));

    public void Leave(ScnSceneInfo scene, Quaternion rotation)
    {
        if (Following && scene.SceneType != SceneType.InDoor) _lastOutdoor = (scene, rotation, Option);
    }

    public void Queue(Quaternion rotation, int option) => _pending = (rotation, option);

    public Quaternion? Enter(ScnSceneInfo scene, Pal3Profile profile)
    {
        bool room = scene.SceneType == SceneType.InDoor;
        var pose = _pending;
        _pending = null;
        if (Following && !room && _lastOutdoor is { } last && last.Scene.ModelEquals(scene, profile))
            pose = (last.Rotation, last.Option);
        SetOption(pose?.Option ?? (room ? 1 : 0));
        FocusHeight = room ? 1.6f : 0;
        (Near, Far) = scene.SceneType is SceneType.OutDoor or SceneType.Maze ? (2f, 800f) : (1f, 500f);
        _snap = true;
        return pose?.Rotation;
    }

    public void Reset()
    {
        _pending = null;
        _lastOutdoor = null;
        Option = 0;
        FocusHeight = 0;
        (Near, Far) = (1, 500);
        Eye = Focus = _velocity = default;
        Following = true;
        _snap = true;
    }

    public void Follow(Vector3 current, Vector3 target, Vector3 offset)
    {
        var destination = target + offset;
        if (_snap || Vector3.DistanceSquared(destination, current) > 49)
        {
            _velocity = default;
            _snap = false;
            Eye = destination;
        }
        else
        {
            // Preserve the original fixed 20 ms damping step for PAL3.
            const float dt = 0.02f, omega = 10, x = dt * omega;
            const float decay = 1f / (1 + x + 0.48f * x * x + 0.235f * x * x * x);
            var delta = current - destination;
            var step = (_velocity + omega * delta) * dt;
            _velocity = (_velocity - omega * step) * decay;
            Eye = destination + (delta + step) * decay;
            if (Vector3.Dot(destination - current, Eye - destination) > 0)
            {
                Eye = destination;
                _velocity = default;
            }
        }
        Focus = Eye - offset;
    }

    public void SuspendFollow() => _snap = true;
    public static float OrbitDelta(float turn, float scroll, float seconds) =>
        (turn * 120f + MathF.Sign(scroll) * 520f) * seconds;
}
