using System.Numerics;
using Pal.Rendering;
using Pal3.Core.Command;
using Pal3.Core.Command.SceCommands;
using Pal3.Core.Contract.Enums;
using Pal3.Core.DataReader.Scn;
using Pal3.Game.Command.Extensions;
using Pal3.Game.Script.Waiter;
using Pal3.Game.State;
using Pal3.Runtime;
using Pal3.Runtime.Navigation;

namespace Pal3.Rendering;

/// <summary>One command receiver per session. Positions and input directions
/// are in SceneUnits space. Only the published frame uses rendering axes.</summary>
public sealed class Pal3CameraRig : IDisposable,
    ICommandExecutor<CameraSetTransformCommand>,
    ICommandExecutor<CameraSetDefaultTransformCommand>,
    ICommandExecutor<CameraShakeEffectCommand>,
    ICommandExecutor<CameraOrbitCommand>,
    ICommandExecutor<CameraRotateCommand>,
    ICommandExecutor<CameraOrbitHorizontalCommand>,
    ICommandExecutor<CameraOrbitVerticalCommand>,
    ICommandExecutor<CameraMoveToLookAtPointCommand>,
    ICommandExecutor<CameraMoveToDefaultLookAtPointCommand>,
    ICommandExecutor<CameraFadeInCommand>,
    ICommandExecutor<CameraFadeInWhiteCommand>,
    ICommandExecutor<CameraFadeOutCommand>,
    ICommandExecutor<CameraFadeOutWhiteCommand>,
    ICommandExecutor<CameraPushCommand>,
    ICommandExecutor<CameraMoveCommand>,
    ICommandExecutor<CameraFollowPlayerCommand>,
    ICommandExecutor<CameraSetYawCommand>,
    ICommandExecutor<CameraFocusOnActorCommand>,
    ICommandExecutor<CameraFocusOnSceneObjectCommand>,
    ICommandExecutor<CameraSetInitialStateOnNextSceneLoadCommand>,
    ICommandExecutor<CameraSetFieldOfViewCommand>,
    ICommandExecutor<ScenePreLoadingNotification>,
    ICommandExecutor<SceneLeavingCurrentSceneNotification>,
    ICommandExecutor<GameStateChangedNotification>,
    ICommandExecutor<ResetGameStateCommand>
{
    private static readonly (float Pitch, float Yaw)[] DefaultRotations =
    {
        (-30.37f, -52.65f),
        (-19.48f, 33.24f),
        (-19.48f, -33.24f),
        (-19.48f, 0f),
    };

    private readonly Pal3Session _session;
    private readonly Pal3StoryController _story;
    private readonly Pal3CameraState _policy = new();
    private readonly Pal3CameraTimeline _timeline;
    private readonly Func<int, Vector3?> _actor, _prop;
    private readonly Action<CameraFrame, bool> _publish;
    private ScnSceneInfo? _scene;
    private Vector3 _eye, _focus, _offset;
    private Quaternion _rotation = Quaternion.Identity;
    private int _actorId = -1, _propId = -1;
    private bool _disposed;

    public CameraFade Curtain { get; private set; } = new(false, 1);
    public float FieldOfView { get; private set; } = Pal3CameraState.InitialVerticalFov;
    public int Option => _policy.Option;
    public float Near => _policy.Near;
    public float Far => _policy.Far;
    public bool CanRotateByUser => _policy.Following && !_timeline.Moving &&
        _policy.FreeRotation && _actorId < 0 && _propId < 0;
    public Vector3 Forward => SceneUnits.CameraForward(_rotation);
    public Vector3 Right => Vector3.Transform(Vector3.UnitX, _rotation);
    public CameraPose Pose => new(_eye, _rotation, _focus);

    public Pal3CameraRig(Pal3Session session, Pal3StoryController story, Func<int, Vector3?> actor,
        Func<int, Vector3?> prop, Action<CameraFrame, bool> publish)
    {
        _session = session;
        _story = story;
        _actor = actor;
        _prop = prop;
        _publish = publish;
        _timeline = new Pal3CameraTimeline(session.Profile);
        session.Executors.Register(this);
    }

    public static Quaternion DefaultRotation(int option)
    {
        var (pitch, yaw) = DefaultRotations[option];
        return Pal3CameraTimeline.Rotation(pitch, yaw);
    }

    public static CameraFrame Frame(CameraPose pose, float verticalFov)
    {
        static Vector3 Mirror(Vector3 v) => new(-v.X, v.Y, v.Z);
        var eye = Mirror(pose.Eye);
        var forward = Mirror(SceneUnits.CameraForward(pose.Rotation));
        var up = Mirror(Vector3.Transform(Vector3.UnitY, pose.Rotation));
        // The timeline's Focus is an orbit pivot. A fixed-eye rotation and
        // a shake can change the viewing direction independently of that pivot.
        var target = eye + forward * MathF.Max(1, Vector3.Distance(pose.Eye, pose.Focus));
        var upright = new CameraFrame(eye, target, verticalFov, fallback: forward);
        float roll = MathF.Atan2(Vector3.Dot(up, upright.Right), Vector3.Dot(up, upright.Up)) * (180f / MathF.PI);
        return MathF.Abs(roll) < .001f ? upright : new CameraFrame(eye, target, verticalFov, roll, forward);
    }

    private void Publish(bool lensOnly = false) => _publish(Frame(Pose, FieldOfView), lensOnly);

    private void ApplyDefault(Quaternion? rotation)
    {
        FieldOfView = _policy.Fov;
        _rotation = rotation ?? DefaultRotation(Option);
        _focus = _story.Player.LastKnownPosition ?? _focus;
        _offset = -Forward * _policy.Distance + Vector3.UnitY * _policy.FocusHeight;
        _eye = _focus + _offset;
        _policy.SuspendFollow();
        Publish();
    }

    public void Update(float dt)
    {
        AdvanceAnimations(dt);
        LateUpdate(dt);
    }

    public void AdvanceAnimations(float dt)
    {
        if (_timeline.StepMotion(dt, out var pose))
        {
            _eye = pose.Eye;
            _rotation = pose.Rotation;
            _focus = pose.Focus;
            _offset = _eye - _focus;
            Publish();
        }
        if (_timeline.StepFade(dt, out var fade)) Curtain = fade;
    }

    public void LateUpdate(float dt)
    {
        if (!_policy.Following) { _policy.SuspendFollow(); return; }
        if (_timeline.Moving) return;
        Vector3? subject = _actorId >= 0 ? _actor(_actorId) : _propId >= 0 ? _prop(_propId) : null;
        _policy.Follow(_eye, subject ?? _story.Player.LastKnownPosition ?? _focus, _offset);
        _eye = _policy.Eye;
        _focus = _policy.Focus;
        float yaw = CanRotateByUser ? Pal3CameraState.OrbitDelta(_session.Input.CameraTurn,
            _session.Input.CameraScroll, dt) : 0;
        Orbit(yaw);
    }

    private void Orbit(float degrees)
    {
        // Following translates the whole camera, including any authored roll.
        // The orbit pivot can differ from the look-at point after a fixed-eye turn.
        if (degrees != 0)
        {
            _offset = SceneUnits.RotateY(_offset, degrees);
            _rotation = OrbitRotation(_rotation, degrees);
            _eye = _focus + _offset;
        }
        Publish();
    }

    public static Quaternion OrbitRotation(Quaternion rotation, float degrees) =>
        Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, degrees * MathF.PI / 180) * rotation);

    public void AddOrbitYawDegrees(float degrees)
    {
        _timeline.CancelMotion();
        Orbit(degrees);
    }

    private void Animate(ICommand command)
    {
        if (command is CameraFadeInCommand or CameraFadeInWhiteCommand or CameraFadeOutCommand or CameraFadeOutWhiteCommand)
            Curtain = new CameraFade(command is CameraFadeInWhiteCommand or CameraFadeOutWhiteCommand,
                command is CameraFadeInCommand or CameraFadeInWhiteCommand ? 1 : 0);
        var waiter = _timeline.Play(command, Pose, _offset, _story.Player.LastKnownPosition, _policy);
        if (waiter != null) _story.Execute(new ScriptRunnerAddWaiterRequest(waiter));
    }

    public void SetCurtain(CameraFade value)
    {
        _timeline.CancelFade();
        Curtain = value;
    }

    public void Execute(ScenePreLoadingNotification notification)
    {
        _timeline.CancelMotion();
        _actorId = _propId = -1;
        _scene = notification.NewSceneInfo;
        ApplyDefault(_policy.Enter(notification.NewSceneInfo, _session.Profile));
    }

    public void Execute(SceneLeavingCurrentSceneNotification command)
    {
        if (_scene is { } scene) _policy.Leave(scene, _rotation);
        _scene = null;
    }

    public void Execute(CameraSetInitialStateOnNextSceneLoadCommand command)
    {
        // Save restoration already converts UE v1 angles into scene Euler angles.
        const float rad = MathF.PI / 180f;
        _policy.Queue(Quaternion.CreateFromYawPitchRoll(command.YEulerAngle * rad,
            command.XEulerAngle * rad, command.ZEulerAngle * rad), Math.Clamp(command.InitTransformOption, 0, 3));
    }

    public void Execute(GameStateChangedNotification command)
    {
        if (command.NewState == GameState.Gameplay) _policy.Following = true;
    }

    public void Execute(ResetGameStateCommand command)
    {
        _timeline.CancelMotion();
        SetCurtain(new CameraFade(false, 1));
        _policy.Reset();
        _actorId = _propId = -1;
        _scene = null;
        _eye = _focus = _offset = default;
        _rotation = Quaternion.Identity;
        FieldOfView = Pal3CameraState.InitialVerticalFov;
    }

    public void Execute(CameraSetFieldOfViewCommand command)
    {
        if (!(command.FieldOfView > 0 && command.FieldOfView < 180)) return;
        FieldOfView = command.FieldOfView;
        Publish(lensOnly: true);
    }

    public void Execute(CameraSetTransformCommand command)
    {
        _timeline.CancelMotion();
        _actorId = _propId = -1;
        _eye = SceneUnits.FromGameBox(command.GameBoxXPosition, command.GameBoxYPosition, command.GameBoxZPosition);
        _rotation = Pal3CameraTimeline.Rotation(command.Pitch, command.Yaw);
        _focus = _eye + Forward * SceneUnits.FromGameBoxDistance(command.GameBoxDistance);
        _offset = _eye - _focus;
        if (_story.State.GetCurrentState() != GameState.Gameplay) _policy.Following = false;
        _policy.SuspendFollow();
        Publish();
    }

    public void Execute(CameraSetDefaultTransformCommand command)
    {
        _timeline.CancelMotion();
        _policy.SetOption(Math.Clamp(command.Option, 0, 3));
        ApplyDefault(null);
        _policy.Following = true;
    }

    public void Execute(CameraFollowPlayerCommand command)
    {
        _timeline.CancelMotion();
        _actorId = _propId = -1;
        _policy.Following = command.Follow == 1;
    }

    public void Execute(CameraFocusOnActorCommand command)
    {
        _timeline.CancelMotion();
        _actorId = command.ActorId;
        _propId = -1;
    }

    public void Execute(CameraFocusOnSceneObjectCommand command)
    {
        _timeline.CancelMotion();
        _propId = command.SceneObjectId;
        _actorId = -1;
    }

    public void Execute(CameraSetYawCommand command) => AddOrbitYawDegrees(command.Yaw);

    public void Execute(CameraShakeEffectCommand command) => Animate(command);
    public void Execute(CameraOrbitCommand command) => Animate(command);
    public void Execute(CameraRotateCommand command) => Animate(command);
    public void Execute(CameraOrbitHorizontalCommand command) => Animate(command);
    public void Execute(CameraOrbitVerticalCommand command) => Animate(command);
    public void Execute(CameraMoveToLookAtPointCommand command) => Animate(command);
    public void Execute(CameraMoveToDefaultLookAtPointCommand command) => Animate(command);
    public void Execute(CameraPushCommand command) => Animate(command);
    public void Execute(CameraMoveCommand command) => Animate(command);
    public void Execute(CameraFadeInCommand command) => Animate(command);
    public void Execute(CameraFadeInWhiteCommand command) => Animate(command);
    public void Execute(CameraFadeOutCommand command) => Animate(command);
    public void Execute(CameraFadeOutWhiteCommand command) => Animate(command);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timeline.CancelMotion();
        _timeline.CancelFade();
        _session.Executors.UnRegister(this);
    }
}
