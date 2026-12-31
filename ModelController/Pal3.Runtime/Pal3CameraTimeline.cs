using System.Numerics;
using Pal3.Core;
using Pal3.Core.Command;
using Pal3.Core.Command.SceCommands;
using Pal3.Core.Utilities;
using Pal3.Game.Script.Waiter;
using Pal3.Runtime.Navigation;

namespace Pal3.Runtime;

public static class Pal3Animation
{
    public static float Curve(float t, int type) => type switch
    {
        1 => MathF.Sin(t * (MathF.PI / 2)),
        2 => MathF.Pow(t, 2),
        3 or 5 => MathF.Pow(t, 3),
        4 => MathF.Exp(t) - 1,
        6 => 1f - MathF.Pow(1 - t, 3),
        _ => t
    };
}

/// <summary>
/// Canonical <see cref="Navigation.SceneUnits"/> space: metres, Y up, camera local
/// forward +Z. Quaternion uses System.Numerics components (same numeric convention as
/// Unity Quaternion); views map canonical camera pose to their engine axes.
/// </summary>
public readonly record struct CameraPose(Vector3 Eye, Quaternion Rotation, Vector3 Focus);
public readonly record struct CameraFade(bool White, float Alpha);

/// <summary>Motion and curtain are independent. A replacement releases only its own script waiter.</summary>
public sealed class Pal3CameraTimeline(Pal3Profile profile)
{
    private enum Motion { Move, Push, Rotate, Orbit, Shake }
    private sealed class Track(float duration, bool synchronous)
    {
        public readonly WaitUntilCanceled? Waiter = synchronous ? new() : null;
        private float _elapsed;
        private bool _atEnd;

        // Let the host apply the endpoint before the script resumes.
        public bool Step(float dt, out float t)
        {
            t = 1;
            if (_atEnd) { Waiter?.CancelWait(); return false; }
            if (_elapsed < duration) t = _elapsed / duration;
            _atEnd = t >= 1;
            if (float.IsFinite(dt) && dt > 0) _elapsed += dt;
            return true;
        }
    }

    private Track? _motion, _fade;
    private CameraPose _start;
    private Motion _kind;
    private Vector3 _end;
    private Quaternion _rotation;
    private int _curve;
    private float _radius, _radiusDelta, _amplitude;
    private bool _white, _fadeIn;

    public bool Moving => _motion != null;
    public bool Fading => _fade != null;

    public void CancelMotion()
    {
        _motion?.Waiter?.CancelWait();
        _motion = null;
    }

    public void CancelFade()
    {
        _fade?.Waiter?.CancelWait();
        _fade = null;
    }

    public static Quaternion Rotation(float pitch, float yaw)
    {
        const float radians = MathF.PI / 180f;
        return Quaternion.CreateFromYawPitchRoll(yaw * radians, (pitch - 180f) * radians, -MathF.PI);
    }

    public WaitUntilCanceled? Play(ICommand command, CameraPose pose, Vector3 offset,
        Vector3? playerPosition, Pal3CameraState state)
    {
        if (command is CameraFadeInCommand or CameraFadeOutCommand or CameraFadeInWhiteCommand or CameraFadeOutWhiteCommand)
        {
            CancelFade();
            _white = command is CameraFadeInWhiteCommand or CameraFadeOutWhiteCommand;
            _fadeIn = command is CameraFadeInCommand or CameraFadeInWhiteCommand;
            _fade = new(3, true);
            return _fade.Waiter;
        }

        CancelMotion();
        _start = pose;
        _radius = Vector3.Distance(pose.Eye, pose.Focus);
        _radiusDelta = 0;
        bool Wait(int sync) => !profile.IsPal3A || sync == 1;
        WaitUntilCanceled? Begin(Motion motion, float duration, int curve, bool wait)
        {
            _kind = motion;
            _curve = curve;
            _motion = new(duration, wait);
            return _motion.Waiter;
        }
        switch (command)
        {
            case CameraMoveCommand move:
                _end = SceneUnits.FromGameBox(new(move.GameBoxXPosition, move.GameBoxYPosition, move.GameBoxZPosition));
                return Begin(Motion.Move, move.Duration, move.CurveType, Wait(move.Synchronous));
            case CameraMoveToLookAtPointCommand focus:
                state.Following = false;
                _end = offset + SceneUnits.FromGameBox(new(focus.GameBoxXPosition, focus.GameBoxYPosition, focus.GameBoxZPosition));
                return Begin(Motion.Move, 1, 1, focus.Synchronous == 1);
            case CameraMoveToDefaultLookAtPointCommand reset:
                if (!playerPosition.HasValue) { state.Following = true; return null; }
                _end = offset + playerPosition.Value;
                return Begin(Motion.Move, reset.Duration, 1, true);
            case CameraPushCommand push:
                _end = _radius > 1e-5f ? pose.Focus + (pose.Eye - pose.Focus) *
                    (push.GameBoxDistance / SceneUnits.UnitsPerMetre / _radius) : pose.Eye;
                return Begin(Motion.Push, push.Duration, push.CurveType, Wait(push.Synchronous));
            case CameraRotateCommand rotate:
                _rotation = Rotation(rotate.Pitch, rotate.Yaw);
                return Begin(Motion.Rotate, rotate.Duration, rotate.CurveType, Wait(rotate.Synchronous));
            case CameraOrbitCommand orbit:
                _rotation = Rotation(orbit.Pitch, orbit.Yaw);
                return Begin(Motion.Orbit, orbit.Duration, orbit.CurveType, true);
            case CameraOrbitHorizontalCommand h:
                _rotation = Rotation(h.Pitch, h.Yaw);
                _radiusDelta = h.GameBoxDistance / SceneUnits.UnitsPerMetre - offset.Length();
                return Begin(Motion.Orbit, h.Duration, h.CurveType, h.Synchronous == 1);
            case CameraOrbitVerticalCommand v:
                _rotation = Rotation(v.Pitch, v.Yaw);
                _radiusDelta = v.GameBoxDistance / SceneUnits.UnitsPerMetre - offset.Length();
                return Begin(Motion.Orbit, v.Duration, v.CurveType, v.Synchronous == 1);
            case CameraShakeEffectCommand shake:
                _amplitude = shake.Amplitude / SceneUnits.UnitsPerMetre;
                return Begin(Motion.Shake, shake.Duration, 0, true);
            default: throw new ArgumentException("Unsupported camera animation", nameof(command));
        }
    }

    public bool StepMotion(float dt, out CameraPose pose)
    {
        pose = _start;
        if (_motion == null) return false;
        if (!_motion.Step(dt, out float t)) { _motion = null; return false; }
        float weight = t >= 1 ? 1 : Pal3Animation.Curve(t, _curve);
        switch (_kind)
        {
            case Motion.Move:
            case Motion.Push:
                var position = Vector3.Lerp(_start.Eye, _end, weight);
                pose = _start with { Eye = position, Focus = _kind == Motion.Move
                    ? _start.Focus + (position - _start.Eye) : _start.Focus };
                break;
            case Motion.Rotate:
            case Motion.Orbit:
                var rotation = t >= 1 ? _rotation : Quaternion.Normalize(Quaternion.Slerp(_start.Rotation, _rotation, weight));
                // The distance is linear even when the angle uses a sine curve.
                var eye = _kind == Motion.Rotate ? _start.Eye :
                    _start.Focus - Vector3.Transform(Vector3.UnitZ, rotation) * (_radius + t * _radiusDelta);
                pose = _start with { Eye = eye, Rotation = rotation };
                break;
            case Motion.Shake when t < 1:
                var (x, y, z) = RandomGenerator.RandomPointInsideUnitSphere();
                pose = _start with { Eye = _start.Eye + new Vector3(x / 5, y, z / 5) * (_amplitude / 2) };
                break;
        }
        return true;
    }

    public bool StepFade(float dt, out CameraFade fade)
    {
        fade = default;
        if (_fade == null) return false;
        if (!_fade.Step(dt, out float t)) { _fade = null; return false; }
        fade = new(_white, _fadeIn ? 1f - t : t);
        return true;
    }
}
