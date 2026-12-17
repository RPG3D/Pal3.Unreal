// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Camera
{
    using System;
    using Command;
    using Command.Extensions;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Constants;
    using Core.Contract.Enums;
    using Core.DataReader.Scn;
    using Core.Primitives;
    using Core.Utilities;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Engine.Extensions;
    using Engine.Logging;
    using Engine.Utilities;
    using GamePlay;
    using Runtime;
    using Scene;
    using State;
    using global::Pal3.Presentation;
    using Color = global::Pal3.Presentation.Color;

    public sealed class CameraManager : IDisposable,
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
        ICommandExecutor<ScenePreLoadingNotification>,
        ICommandExecutor<SceneLeavingCurrentSceneNotification>,
        ICommandExecutor<GameStateChangedNotification>,
        ICommandExecutor<CameraSetInitialStateOnNextSceneLoadCommand>,
        ICommandExecutor<CameraSetFieldOfViewCommand>,
        ICommandExecutor<ResetGameStateCommand>
    {
        private readonly Runtime.Pal3CameraState _policy = new();

        private static readonly Quaternion[] DefaultCameraRotations =
        {
            UnrealPrimitivesConvertor.ToEngineQuaternion(-30.37f, -52.65f, 0f),
            UnrealPrimitivesConvertor.ToEngineQuaternion(-19.48f, 33.24f, 0f),
            UnrealPrimitivesConvertor.ToEngineQuaternion(-19.48f, -33.24f, 0f),
            UnrealPrimitivesConvertor.ToEngineQuaternion(-19.48f, 0f, 0f)
        };

        private readonly Camera _camera;
        private readonly UETransform _cameraTransform;

        private GameEntity? _lookAtGameEntity;
        private Vector3 _lastLookAtPoint = Vector3.Zero;
        private Vector3 _cameraOffset = Vector3.Zero;

        private readonly Pal3Input _inputActions;
        private readonly SceneManager _sceneManager;

        private readonly Pal3CameraTimeline _timeline;

        public Color CurtainColor { get; private set; } = Color.black;

        private readonly Runtime.Pal3StoryController _story;

        public CameraManager(Pal3Input inputActions,
            SceneManager sceneManager,
            Runtime.Pal3StoryController story,
            Camera mainCamera,
            UETransform cameraTransform)
        {
            _story = story;
            _timeline = new(ActivePal3.Profile);
            _inputActions = Requires.IsNotNull(inputActions, nameof(inputActions));
            _sceneManager = Requires.IsNotNull(sceneManager, nameof(sceneManager));

            _camera = Requires.IsNotNull(mainCamera, nameof(mainCamera));
            _cameraTransform = Requires.IsNotNull(cameraTransform, nameof(cameraTransform));

            _camera.fieldOfView = Runtime.Pal3CameraState.VerticalFov(24.05f);


            ActivePal3.Session.Executors.Register(this);
        }

        public void Dispose()
        {
            _timeline.CancelMotion();
            _timeline.CancelFade();
            ActivePal3.Session.Executors.UnRegister(this);
        }

        public void LateUpdate(float deltaTime)
        {
            if (!_policy.Following)
            {
                _policy.SuspendFollow();
                return;
            }

            if (_timeline.Moving) return;

            if (!_lookAtGameEntity.IsNullOrDisposed())
            {
                _lastLookAtPoint = _lookAtGameEntity.Transform.Position;
            }
            else if (_story.Player.LastKnownPosition.HasValue)
            {
                _lastLookAtPoint = _story.Player.LastKnownPosition.Value;
            }

            Vector3 yOffset = new (0f, _policy.FocusHeight, 0f);
            _policy.Follow(_cameraTransform.Position, _lastLookAtPoint, _cameraOffset);
            _cameraTransform.Position = _policy.Eye;

            if (!_lookAtGameEntity.IsNullOrDisposed()) return;

            if (!_policy.FreeRotation)
            {
                _cameraTransform.LookAt(_policy.Focus + yOffset);
                return;
            }

            RotateCameraBasedOnUserInput(deltaTime);
        }

        private void RotateCameraBasedOnUserInput(float deltaTime)
        {
            float yaw = Runtime.Pal3CameraState.OrbitDelta(_inputActions.CameraTurn, _inputActions.CameraScroll, deltaTime);
            if (yaw != 0) RotateToOrbitPoint(yaw);
        }

        private void RotateToOrbitPoint(float yaw)
        {
            Vector3 yOffset = new Vector3(0f, _policy.FocusHeight, 0f);
            _cameraOffset = Quaternion.AngleAxis(yaw, Vector3.UnitY) * _cameraOffset;
            _cameraTransform.Position = _policy.Focus + _cameraOffset;
            _cameraTransform.LookAt(_policy.Focus + yOffset);
        }

        // The host stores quaternion axes in (Z,X,Y) order with two signs flipped.
        // Keep this mapping at the view boundary; the shared track always uses Y-up.
        private static System.Numerics.Quaternion ToScene(Quaternion q) => new(-q.y, q.z, -q.x, q.w);
        private static Quaternion ToHost(System.Numerics.Quaternion q) => new(-q.Z, -q.X, q.Y, q.W);

        private void Animate(ICommand command)
        {
            var pose = new CameraPose(_cameraTransform.Position, ToScene(_cameraTransform.Rotation), _lastLookAtPoint);
            if (_timeline.Play(command, pose, _cameraOffset, _story.Player.LastKnownPosition, _policy) is { } waiter)
                _story.Execute(new ScriptRunnerAddWaiterRequest(waiter));
        }

        internal void AdvanceAnimations(float dt)
        {
            if (_timeline.StepMotion(dt, out var pose))
            {
                _cameraTransform.SetPositionAndRotation(pose.Eye, ToHost(pose.Rotation));
                _lastLookAtPoint = pose.Focus;
                _cameraOffset = pose.Eye - pose.Focus;
            }
            if (_timeline.StepFade(dt, out var fade))
            {
                float value = fade.White ? 1 : 0;
                CurtainColor = new Color(value, value, value, fade.Alpha);
            }
        }

        internal void SetCurtainColor(Color color)
        {
            _timeline.CancelFade();
            CurtainColor = color;
        }

        public int GetCurrentAppliedDefaultTransformOption()
        {
            return _policy.Option;
        }

        public UETransform GetCameraTransform()
        {
            return _cameraTransform;
        }

        public bool CanRotateByUser => _policy.Following && !_timeline.Moving && _policy.FreeRotation &&
            _lookAtGameEntity.IsNullOrDisposed();

        private void ApplyDefaultSettings(int transformOption, Quaternion? initRotation = null)
        {
            _policy.SetOption(transformOption);
            Quaternion cameraRotation = initRotation ?? DefaultCameraRotations[transformOption];

            _camera.fieldOfView = _policy.Fov;

            Vector3 yOffset = new (0f, _policy.FocusHeight, 0f);

            Vector3 cameraFacingDirection = (cameraRotation * Vector3.UnitZ).UnitOrZero();
            Vector3 cameraPosition = _lastLookAtPoint + cameraFacingDirection * -_policy.Distance + yOffset;

            _cameraTransform.SetPositionAndRotation(cameraPosition, cameraRotation);
            _cameraOffset = cameraPosition - _lastLookAtPoint;
        }

        public float GetFieldOfView()
        {
            return _camera.fieldOfView;
        }

        public void Execute(CameraSetDefaultTransformCommand command)
        {
            _timeline.CancelMotion();

            if (_story.Player.LastKnownPosition.HasValue)
            {
                _lastLookAtPoint = _story.Player.LastKnownPosition.Value;
            }

            ApplyDefaultSettings(command.Option);
            _policy.Following = true;
        }

        private static readonly bool s_DebugCamera =
            Environment.GetEnvironmentVariable("PAL3_DEBUG_CAMERA") == "1";

        public void Execute(CameraSetTransformCommand command)
        {
            _timeline.CancelMotion();

            _lookAtGameEntity = null;

            Vector3 cameraPosition = new GameBoxVector3(
                command.GameBoxXPosition,
                command.GameBoxYPosition,
                command.GameBoxZPosition).ToEnginePosition();
            Quaternion cameraRotation = ToHost(Pal3CameraTimeline.Rotation(command.Pitch, command.Yaw));

            _cameraTransform.SetPositionAndRotation(cameraPosition, cameraRotation);

            _lastLookAtPoint = cameraPosition +
                               _cameraTransform.Forward * command.GameBoxDistance.ToEngineDistance();

            // PAL3_DEBUG_CAMERA=1: trace explicit camera placements (init view,
            // cutscene keyframes) when the view is suspiciously off.
            if (s_DebugCamera)
            {
                EngineLogger.Log($"[Camera] SetTransform yaw={command.Yaw:F1} pitch={command.Pitch:F1} " +
                                 $"pos=({cameraPosition.X:F1},{cameraPosition.Y:F1},{cameraPosition.Z:F1}) " +
                                 $"lookAt=({_lastLookAtPoint.X:F1},{_lastLookAtPoint.Y:F1},{_lastLookAtPoint.Z:F1})");
            }
            _cameraOffset = cameraPosition - _lastLookAtPoint;

            if (_story.State.GetCurrentState() != GameState.Gameplay)
            {
                _policy.Following = false;
            }
        }

        public void Execute(CameraFollowPlayerCommand command)
        {
            _timeline.CancelMotion();

            _lookAtGameEntity = null;
            _policy.Following = command.Follow == 1;
        }

        public void Execute(CameraShakeEffectCommand command) => Animate(command);
        public void Execute(CameraOrbitCommand command) => Animate(command);
        public void Execute(CameraRotateCommand command) => Animate(command);
        public void Execute(CameraFadeInCommand command) => Animate(command);
        public void Execute(CameraFadeInWhiteCommand command) => Animate(command);
        public void Execute(CameraFadeOutCommand command) => Animate(command);
        public void Execute(CameraFadeOutWhiteCommand command) => Animate(command);
        public void Execute(CameraPushCommand command) => Animate(command);
        public void Execute(CameraMoveCommand command) => Animate(command);
        public void Execute(CameraOrbitHorizontalCommand command) => Animate(command);
        public void Execute(CameraOrbitVerticalCommand command) => Animate(command);
        public void Execute(CameraMoveToLookAtPointCommand command) => Animate(command);
        public void Execute(CameraMoveToDefaultLookAtPointCommand command) => Animate(command);

        public void Execute(CameraSetYawCommand command)
        {
            _timeline.CancelMotion();
            RotateToOrbitPoint(command.Yaw);
        }

        public void Execute(SceneLeavingCurrentSceneNotification command)
        {
            if (_sceneManager.GetCurrentScene() is not { } currentScene) return;
            _policy.Leave(currentScene.GetSceneInfo(), ToScene(_cameraTransform.Rotation));
        }

        public void Execute(CameraSetInitialStateOnNextSceneLoadCommand command)
        {
            var r = Quaternion.Euler(new Vector3(command.XEulerAngle, command.YEulerAngle, command.ZEulerAngle));
            _policy.Queue(ToScene(r), command.InitTransformOption);
        }

        public void Execute(ScenePreLoadingNotification notification)
        {
            _timeline.CancelMotion();
            _lookAtGameEntity = null;
            var pose = _policy.Enter(notification.NewSceneInfo, ActivePal3.Profile);
            _camera.nearClipPlane = _policy.Near;
            _camera.farClipPlane = _policy.Far;
            ApplyDefaultSettings(_policy.Option, pose is { } r ? ToHost(r) : null);
        }

        public void Execute(CameraFocusOnActorCommand command)
        {
            _timeline.CancelMotion();
            var target = _sceneManager.GetCurrentScene().GetActorGameEntity(command.ActorId);
            if (!target.IsNullOrDisposed()) _lookAtGameEntity = target;
        }

        public void Execute(CameraFocusOnSceneObjectCommand command)
        {
            _timeline.CancelMotion();
            var target = _sceneManager.GetCurrentScene().GetSceneObject(command.SceneObjectId)?.GetGameEntity();
            if (!target.IsNullOrDisposed()) _lookAtGameEntity = target;
        }

        public void Execute(GameStateChangedNotification command)
        {
            if (command.NewState == GameState.Gameplay) _policy.Following = true;
        }

        public void Execute(ResetGameStateCommand command)
        {
            _timeline.CancelMotion();
            SetCurtainColor(Color.black);
            _lookAtGameEntity = null;
            _policy.Reset();
        }

        public void Execute(CameraSetFieldOfViewCommand command) => _camera.fieldOfView = command.FieldOfView;
    }
}
