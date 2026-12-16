// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Camera
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using Command;
    using Command.Extensions;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Constants;
    using Core.Contract.Enums;
    using Core.DataReader.Scn;
    using Core.Primitives;
    using Core.Utilities;
    using Engine.Animation;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Engine.Extensions;
    using Engine.Logging;
    using Engine.Utilities;
    using GamePlay;
    using Runtime;
    using Scene;
    using Script.Waiter;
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
        private const float FADE_ANIMATION_DURATION = 3f;
        private const float SCENE_IN_DOOR_ROOM_FLOOR_HEIGHT = 1.6f;
        private const float CAMERA_DEFAULT_DISTANCE = 46f;
        private const float CAMERA_IN_DOOR_DISTANCE = 34f;
        private const float CAMERA_ROTATION_MAX_SPEED_PER_SECOND = 120f;
        private const float CAMERA_ROTATION_SPEED_PER_SECOND_MOUSE_SCROLL = 520f;
        private const float CAMERA_SMOOTH_FOLLOW_TIME = 0.2f;
        private const float CAMERA_SMOOTH_FOLLOW_MAX_DISTANCE = 7f;


        private static readonly Quaternion[] DefaultCameraRotations =
        {
            UnrealPrimitivesConvertor.ToEngineQuaternion(-30.37f, -52.65f, 0f),
            UnrealPrimitivesConvertor.ToEngineQuaternion(-19.48f, 33.24f, 0f),
            UnrealPrimitivesConvertor.ToEngineQuaternion(-19.48f, -33.24f, 0f),
            UnrealPrimitivesConvertor.ToEngineQuaternion(-19.48f, 0f, 0f)
        };

        private readonly Camera _camera;
        private readonly UETransform _cameraTransform;

        private GameEntity _lookAtGameEntity;
        private Vector3 _lastLookAtPoint = Vector3.Zero;
        private Vector3 _cameraMoveVelocity = Vector3.Zero;
        private Vector3 _actualPosition = Vector3.Zero;
        private Vector3 _actualLookAtPoint = Vector3.Zero;
        private Vector3 _cameraOffset = Vector3.Zero;
        private float _lookAtPointYOffset;

        private bool _freeToRotate;
        private bool _cameraFollowPlayer = true;
        private bool _shouldResetVelocity = false;
        private int _currentAppliedDefaultTransformOption = 0;

        private readonly Pal3Input _inputActions;
        private readonly SceneManager _sceneManager;

        private bool _cameraAnimationInProgress;
        private CancellationTokenSource _asyncCameraAnimationCts = new ();
        private CancellationTokenSource _cameraFadeAnimationCts = new ();

        private Quaternion? _initRotationOnSceneLoad = null;
        private int? _initTransformOptionOnSceneLoad = null;

        private const int CAMERA_LAST_KNOWN_STATE_LIST_MAX_LENGTH = 1;
        private readonly List<(ScnSceneInfo sceneInfo,
            Quaternion cameraRotation,
            int transformOption)> _cameraLastKnownState = new ();

        public Color CurtainColor { get; private set; } = Color.black;

        private readonly Runtime.Pal3StoryController _story;

        public CameraManager(Pal3Input inputActions,
            SceneManager sceneManager,
            Runtime.Pal3StoryController story,
            Camera mainCamera,
            UETransform cameraTransform)
        {
            _story = story;
            _inputActions = Requires.IsNotNull(inputActions, nameof(inputActions));
            _sceneManager = Requires.IsNotNull(sceneManager, nameof(sceneManager));

            _camera = Requires.IsNotNull(mainCamera, nameof(mainCamera));
            _cameraTransform = Requires.IsNotNull(cameraTransform, nameof(cameraTransform));

            _camera.fieldOfView = HorizontalToVerticalFov(24.05f, 4f/3f);


            ActivePal3.Session.Executors.Register(this);
        }

        public void Dispose()
        {
            ActivePal3.Session.Executors.UnRegister(this);
        }

        public void LateUpdate(float deltaTime)
        {
            if (!_cameraFollowPlayer)
            {
                _shouldResetVelocity = true;
                return;
            }

            if (_cameraAnimationInProgress) return;

            if (!_lookAtGameEntity.IsNullOrDisposed())
            {
                _lastLookAtPoint = _lookAtGameEntity.Transform.Position;
            }
            else if (_story.Player.LastKnownPosition.HasValue)
            {
                _lastLookAtPoint = _story.Player.LastKnownPosition.Value;
            }

            Vector3 yOffset = new (0f, _lookAtPointYOffset, 0f);
            Vector3 targetPosition = _lastLookAtPoint + _cameraOffset;
            Vector3 currentPosition = _cameraTransform.Position;

            Vector3 previousLookAtPoint = _lastLookAtPoint + (currentPosition - targetPosition);

            if (Vector3.Distance(targetPosition, currentPosition) > CAMERA_SMOOTH_FOLLOW_MAX_DISTANCE ||
                _shouldResetVelocity)
            {
                _actualPosition = targetPosition;
                _actualLookAtPoint = _lastLookAtPoint;
                if (_shouldResetVelocity)
                {
                    _cameraMoveVelocity = Vector3.Zero;
                    _shouldResetVelocity = false;
                }
            }
            else
            {
                _actualPosition = SceneVectors.SmoothDamp(currentPosition,
                    targetPosition, ref _cameraMoveVelocity, CAMERA_SMOOTH_FOLLOW_TIME);
                _actualLookAtPoint = previousLookAtPoint + (_actualPosition - currentPosition);
            }

            _cameraTransform.Position = _actualPosition;

            if (!_lookAtGameEntity.IsNullOrDisposed()) return;

            if (!_freeToRotate)
            {
                _cameraTransform.LookAt(_actualLookAtPoint + yOffset);
                return;
            }

            RotateCameraBasedOnUserInput(deltaTime);
        }

        private void RotateCameraBasedOnUserInput(float deltaTime)
        {
            float rotationAxis = _inputActions.CameraTurn;
            if (rotationAxis != 0f)
                RotateToOrbitPoint(rotationAxis * CAMERA_ROTATION_MAX_SPEED_PER_SECOND * deltaTime);

            float mouseScroll = _inputActions.CameraScroll;
            if (mouseScroll != 0)
            {
                float direction = mouseScroll > 0 ? 1 : -1;
                RotateToOrbitPoint(direction * deltaTime * CAMERA_ROTATION_SPEED_PER_SECOND_MOUSE_SCROLL);
            }

        }

        private void RotateToOrbitPoint(float yaw)
        {
            Vector3 yOffset = new Vector3(0f, _lookAtPointYOffset, 0f);
            _cameraOffset = Quaternion.AngleAxis(yaw, Vector3.UnitY) * _cameraOffset;
            _cameraTransform.Position = _actualLookAtPoint + _cameraOffset;
            _cameraTransform.LookAt(_actualLookAtPoint + yOffset);
        }

        private static float HorizontalToVerticalFov(float horizontalFov, float aspect)
        {
            const float rad2Deg = 57.29578f;
            const float deg2Rad = 0.017453292f;
            return rad2Deg * 2 * MathF.Atan(MathF.Tan((horizontalFov * deg2Rad) / 2f) / aspect);
        }

        private IEnumerator ShakeAsync(float duration, float amplitude, Action onFinished = null)
        {
            _cameraAnimationInProgress = true;

            yield return _cameraTransform.ShakeAsync(duration,
                amplitude / 5f,
                amplitude,  // More amplitude on y-axis
                amplitude / 5f);

            _cameraAnimationInProgress = false;
            onFinished?.Invoke();
        }

        private IEnumerator MoveAsync(Vector3 position,
            float duration,
            AnimationCurveType curveType,
            Action onFinished = null,
            CancellationToken cancellationToken = default)
        {
            _cameraAnimationInProgress = true;
            Vector3 oldPosition = _cameraTransform.Position;

            yield return _cameraTransform.MoveAsync(position,
                duration,
                curveType,
                cancellationToken);

            if (!cancellationToken.IsCancellationRequested)
            {
                _lastLookAtPoint += position - oldPosition;
                _cameraOffset = _cameraTransform.Position - _lastLookAtPoint;
            }
            _cameraAnimationInProgress = false;
            onFinished?.Invoke();
        }

        private IEnumerator OrbitAsync(Quaternion toRotation,
            float duration,
            AnimationCurveType curveType,
            float distanceDelta,
            Action onFinished = null,
            CancellationToken cancellationToken = default)
        {
            _cameraAnimationInProgress = true;
            Vector3 lookAtPoint = _lastLookAtPoint;
            yield return _cameraTransform.OrbitAroundCenterPointAsync(toRotation,
                lookAtPoint,
                duration,
                curveType,
                distanceDelta,
                cancellationToken);

            if (!cancellationToken.IsCancellationRequested)
            {
                _cameraOffset = _cameraTransform.Position - lookAtPoint;
            }
            _cameraAnimationInProgress = false;
            onFinished?.Invoke();
        }

        private IEnumerator RotateAsync(Quaternion toRotation,
            float duration,
            AnimationCurveType curveType,
            Action onFinished = null,
            CancellationToken cancellationToken = default)
        {
            _cameraAnimationInProgress = true;
            yield return _cameraTransform.RotateAsync(toRotation,
                duration,
                curveType,
                cancellationToken);
            _cameraAnimationInProgress = false;
            onFinished?.Invoke();
        }

        public IEnumerator PushAsync(float distance,
            float duration,
            AnimationCurveType curveType,
            Action onFinished = null,
            CancellationToken cancellationToken = default)
        {
            _cameraAnimationInProgress = true;
            Vector3 oldPosition = _cameraTransform.Position;
            float oldDistance = Vector3.Distance(oldPosition, _lastLookAtPoint);
            Vector3 cameraFacingDirection = (oldPosition - _lastLookAtPoint).UnitOrZero();
            Vector3 newPosition = oldPosition + cameraFacingDirection * (distance - oldDistance);

            yield return _cameraTransform.MoveAsync(newPosition,
                duration,
                curveType,
                cancellationToken);

            if (!cancellationToken.IsCancellationRequested)
            {
                _cameraOffset = _cameraTransform.Position - _lastLookAtPoint;
            }
            _cameraAnimationInProgress = false;
            onFinished?.Invoke();
        }

        private IEnumerator FadeAsync(bool fadeIn,
            float duration,
            Color color,
            Action onFinished = null,
            CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                onFinished?.Invoke();
                yield break;
            }

            CurtainColor = color;

            float from = 1f, to = 0f;
            if (!fadeIn) { from = 0f; to = 1f; }

            yield return CoreAnimation.EnumerateValueAsync(from, to, duration, AnimationCurveType.Linear,
                alpha =>
            {
                CurtainColor = new Color(color.r, color.g, color.b, alpha);
            }, cancellationToken);

            if (!cancellationToken.IsCancellationRequested)
            {
                CurtainColor = new Color(color.r, color.g, color.b, to);
            }

            onFinished?.Invoke();
        }

        internal void SetCurtainColor(Color color)
        {
            _cameraFadeAnimationCts.Cancel();
            CurtainColor = color;
        }

        public int GetCurrentAppliedDefaultTransformOption()
        {
            return _currentAppliedDefaultTransformOption;
        }

        public UETransform GetCameraTransform()
        {
            return _cameraTransform;
        }

        public bool CanRotateByUser => _cameraFollowPlayer && !_cameraAnimationInProgress && _freeToRotate &&
            _lookAtGameEntity.IsNullOrDisposed();

        private void ApplySceneSettings(ScnSceneInfo sceneInfo,
            int? initTransformOption = null, Quaternion? initRotation = null)
        {
            switch (sceneInfo.SceneType)
            {
                case SceneType.OutDoor:
                    _lookAtPointYOffset = 0;
                    _camera.nearClipPlane = 2f;
                    _camera.farClipPlane = 800f;
                    ApplyDefaultSettings(initTransformOption ?? 0, initRotation);
                    break;
                case SceneType.InDoor:
                    _lookAtPointYOffset = SCENE_IN_DOOR_ROOM_FLOOR_HEIGHT;
                    _camera.nearClipPlane = 1f;
                    _camera.farClipPlane = 500f;
                    ApplyDefaultSettings(initTransformOption ?? 1, initRotation);
                    break;
                case SceneType.Maze:
                    _lookAtPointYOffset = 0;
                    _camera.nearClipPlane = 2f;
                    _camera.farClipPlane = 800f;
                    ApplyDefaultSettings(initTransformOption ?? 0, initRotation);
                    break;
                default:
                    _lookAtPointYOffset = 0;
                    _camera.nearClipPlane = 1f;
                    _camera.farClipPlane = 500f;
                    ApplyDefaultSettings(initTransformOption ?? 0, initRotation);
                    break;
            }

            _shouldResetVelocity = true;
        }

        private void ApplyDefaultSettings(int transformOption, Quaternion? initRotation = null)
        {
            _currentAppliedDefaultTransformOption = transformOption;

            float cameraDistance;
            float cameraFov;

            switch (transformOption)
            {
                case 0:
                    _freeToRotate = true;
                    cameraFov = HorizontalToVerticalFov(26.0f, 4f/3f);
                    cameraDistance = CAMERA_DEFAULT_DISTANCE;
                    break;
                case 1:
                    _freeToRotate = false;
                    cameraFov = HorizontalToVerticalFov(24.05f, 4f/3f);
                    cameraDistance = CAMERA_IN_DOOR_DISTANCE;
                    break;
                case 2:
                    _freeToRotate = false;
                    cameraFov = HorizontalToVerticalFov(24.05f, 4f/3f);
                    cameraDistance = CAMERA_IN_DOOR_DISTANCE;
                    break;
                case 3:
                    _freeToRotate = false;
                    cameraFov = HorizontalToVerticalFov(24.05f, 4f/3f);
                    cameraDistance = CAMERA_IN_DOOR_DISTANCE;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(transformOption));
            }

            Quaternion cameraRotation = initRotation ?? DefaultCameraRotations[transformOption];

            _camera.fieldOfView = cameraFov;

            Vector3 yOffset = new (0f, _lookAtPointYOffset, 0f);

            Vector3 cameraFacingDirection = (cameraRotation * Vector3.UnitZ).UnitOrZero();
            Vector3 cameraPosition = _lastLookAtPoint + cameraFacingDirection * -cameraDistance + yOffset;

            _cameraTransform.SetPositionAndRotation(cameraPosition, cameraRotation);
            _cameraOffset = cameraPosition - _lastLookAtPoint;
        }

        public float GetFieldOfView()
        {
            return _camera.fieldOfView;
        }

        public void Execute(CameraSetDefaultTransformCommand command)
        {
            if (!_asyncCameraAnimationCts.IsCancellationRequested) _asyncCameraAnimationCts.Cancel();

            if (_story.Player.LastKnownPosition.HasValue)
            {
                _lastLookAtPoint = _story.Player.LastKnownPosition.Value;
            }

            ApplyDefaultSettings(command.Option);
            _cameraFollowPlayer = true;
        }

        private static readonly bool s_DebugCamera =
            Environment.GetEnvironmentVariable("PAL3_DEBUG_CAMERA") == "1";

        public void Execute(CameraSetTransformCommand command)
        {
            if (!_asyncCameraAnimationCts.IsCancellationRequested) _asyncCameraAnimationCts.Cancel();

            _lookAtGameEntity = null;

            Vector3 cameraPosition = new GameBoxVector3(
                command.GameBoxXPosition,
                command.GameBoxYPosition,
                command.GameBoxZPosition).ToEnginePosition();
            Quaternion cameraRotation = UnrealPrimitivesConvertor.ToEngineQuaternion(command.Pitch, command.Yaw, 0f);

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
                _cameraFollowPlayer = false;
            }
        }

        public void Execute(CameraFollowPlayerCommand command)
        {
            if (!_asyncCameraAnimationCts.IsCancellationRequested) _asyncCameraAnimationCts.Cancel();

            _lookAtGameEntity = null;
            _cameraFollowPlayer = command.Follow == 1;
        }

        public void Execute(CameraShakeEffectCommand command)
        {
            if (!_asyncCameraAnimationCts.IsCancellationRequested) _asyncCameraAnimationCts.Cancel();

            WaitUntilCanceled waiter = new();
            _story.Execute(new ScriptRunnerAddWaiterRequest(waiter));
            CoroutineScheduler.Run(ShakeAsync(command.Duration,
                command.Amplitude.ToEngineDistance(),
                () => waiter.CancelWait()));
        }

        public void Execute(CameraOrbitCommand command)
        {
            if (!_asyncCameraAnimationCts.IsCancellationRequested) _asyncCameraAnimationCts.Cancel();

            WaitUntilCanceled waiter = new();
            _story.Execute(new ScriptRunnerAddWaiterRequest(waiter));
            Quaternion rotation = UnrealPrimitivesConvertor.ToEngineQuaternion(command.Pitch, command.Yaw, 0f);
            CoroutineScheduler.Run(OrbitAsync(rotation,
                command.Duration,
                (AnimationCurveType)command.CurveType,
                0f,
                () => waiter.CancelWait()));
        }

        public void Execute(CameraRotateCommand command)
        {
            if (!_asyncCameraAnimationCts.IsCancellationRequested) _asyncCameraAnimationCts.Cancel();

            if (!ActivePal3.IsPal3A || command.Synchronous == 1)
            {
                WaitUntilCanceled waiter = new();
                _story.Execute(new ScriptRunnerAddWaiterRequest(waiter));
                Quaternion rotation = UnrealPrimitivesConvertor.ToEngineQuaternion(command.Pitch, command.Yaw, 0f);
                CoroutineScheduler.Run(RotateAsync(rotation,
                    command.Duration,
                    (AnimationCurveType)command.CurveType,
                    () => waiter.CancelWait()));
            }
            else
            {
                _asyncCameraAnimationCts = new CancellationTokenSource();
                Quaternion rotation = UnrealPrimitivesConvertor.ToEngineQuaternion(command.Pitch, command.Yaw, 0f);
                CoroutineScheduler.Run(RotateAsync(rotation,
                    command.Duration,
                    (AnimationCurveType)command.CurveType,
                    onFinished: null,
                    _asyncCameraAnimationCts.Token));
            }
        }

        public void Execute(CameraFadeInCommand command)
        {
            if (!_cameraFadeAnimationCts.IsCancellationRequested) _cameraFadeAnimationCts.Cancel();
            _cameraFadeAnimationCts = new CancellationTokenSource();
            WaitUntilCanceled waiter = new();
            _story.Execute(new ScriptRunnerAddWaiterRequest(waiter));
            CoroutineScheduler.Run(FadeAsync(true,
                FADE_ANIMATION_DURATION,
                Color.black,
                () => waiter.CancelWait(),
                _cameraFadeAnimationCts.Token));
        }

        public void Execute(CameraFadeInWhiteCommand command)
        {
            if (!_cameraFadeAnimationCts.IsCancellationRequested) _cameraFadeAnimationCts.Cancel();
            _cameraFadeAnimationCts = new CancellationTokenSource();
            WaitUntilCanceled waiter = new();
            _story.Execute(new ScriptRunnerAddWaiterRequest(waiter));
            CoroutineScheduler.Run(FadeAsync(true,
                FADE_ANIMATION_DURATION,
                Color.white,
                () => waiter.CancelWait(),
                _cameraFadeAnimationCts.Token));
        }

        public void Execute(CameraFadeOutCommand command)
        {
            if (!_cameraFadeAnimationCts.IsCancellationRequested) _cameraFadeAnimationCts.Cancel();
            _cameraFadeAnimationCts = new CancellationTokenSource();
            WaitUntilCanceled waiter = new();
            _story.Execute(new ScriptRunnerAddWaiterRequest(waiter));
            CoroutineScheduler.Run(FadeAsync(false,
                FADE_ANIMATION_DURATION,
                Color.black,
                () => waiter.CancelWait(),
                _cameraFadeAnimationCts.Token));
        }

        public void Execute(CameraFadeOutWhiteCommand command)
        {
            if (!_cameraFadeAnimationCts.IsCancellationRequested) _cameraFadeAnimationCts.Cancel();
            _cameraFadeAnimationCts = new CancellationTokenSource();
            WaitUntilCanceled waiter = new();
            _story.Execute(new ScriptRunnerAddWaiterRequest(waiter));
            CoroutineScheduler.Run(FadeAsync(false,
                FADE_ANIMATION_DURATION,
                Color.white,
                () => waiter.CancelWait(),
                _cameraFadeAnimationCts.Token));
        }

        public void Execute(CameraPushCommand command)
        {
            if (!_asyncCameraAnimationCts.IsCancellationRequested) _asyncCameraAnimationCts.Cancel();

            if (!ActivePal3.IsPal3A || command.Synchronous == 1)
            {
                WaitUntilCanceled waiter = new();
                _story.Execute(new ScriptRunnerAddWaiterRequest(waiter));
                float distance = command.GameBoxDistance.ToEngineDistance();
                CoroutineScheduler.Run(PushAsync(distance,
                    command.Duration,
                    (AnimationCurveType)command.CurveType,
                    () => waiter.CancelWait()));
            }
            else
            {
                _asyncCameraAnimationCts = new CancellationTokenSource();
                float distance = command.GameBoxDistance.ToEngineDistance();
                CoroutineScheduler.Run(PushAsync(distance,
                    command.Duration,
                    (AnimationCurveType)command.CurveType,
                    onFinished: null,
                    _asyncCameraAnimationCts.Token));
            }
        }

        public void Execute(CameraMoveCommand command)
        {
            if (!_asyncCameraAnimationCts.IsCancellationRequested) _asyncCameraAnimationCts.Cancel();

            if (!ActivePal3.IsPal3A || command.Synchronous == 1)
            {
                WaitUntilCanceled waiter = new();
                _story.Execute(new ScriptRunnerAddWaiterRequest(waiter));
                Vector3 position = new GameBoxVector3(
                    command.GameBoxXPosition,
                    command.GameBoxYPosition,
                    command.GameBoxZPosition).ToEnginePosition();
                CoroutineScheduler.Run(MoveAsync(position,
                    command.Duration,
                    (AnimationCurveType)command.CurveType,
                    () => waiter.CancelWait()));
            }
            else
            {
                _asyncCameraAnimationCts = new CancellationTokenSource();
                Vector3 position = new GameBoxVector3(
                    command.GameBoxXPosition,
                    command.GameBoxYPosition,
                    command.GameBoxZPosition).ToEnginePosition();
                CoroutineScheduler.Run(MoveAsync(position,
                    command.Duration,
                    (AnimationCurveType)command.CurveType,
                    onFinished: null,
                    _asyncCameraAnimationCts.Token));
            }
        }

        public void Execute(CameraSetYawCommand command)
        {
            if (!_asyncCameraAnimationCts.IsCancellationRequested) _asyncCameraAnimationCts.Cancel();
            RotateToOrbitPoint(command.Yaw);
        }

        public void Execute(SceneLeavingCurrentSceneNotification command)
        {
            if (_sceneManager.GetCurrentScene() is not { } currentScene) return;

            // Remember the current scene's camera position and rotation
            if (_cameraFollowPlayer && currentScene.GetSceneInfo().SceneType != SceneType.InDoor)
            {
                _cameraLastKnownState.Add((
                    currentScene.GetSceneInfo(),
                    _cameraTransform.Rotation,
                    _currentAppliedDefaultTransformOption));

                if (_cameraLastKnownState.Count > CAMERA_LAST_KNOWN_STATE_LIST_MAX_LENGTH)
                {
                    _cameraLastKnownState.RemoveAt(0);
                }
            }
        }

        public void Execute(CameraSetInitialStateOnNextSceneLoadCommand command)
        {
            _initRotationOnSceneLoad = Quaternion.Euler(
                new Vector3(command.XEulerAngle, command.YEulerAngle, command.ZEulerAngle));
            _initTransformOptionOnSceneLoad = command.InitTransformOption;
        }

        public void Execute(ScenePreLoadingNotification notification)
        {
            Quaternion? initRotation = _initRotationOnSceneLoad;
            int? initTransformOption = _initTransformOptionOnSceneLoad;

            // Use the last known camera rotation based on last known state found in record.
            if (_cameraFollowPlayer && notification.NewSceneInfo.SceneType != SceneType.InDoor)
            {
                if (_cameraLastKnownState.Count > 0 && _cameraLastKnownState.Any(_ =>
                        _.sceneInfo.ModelEquals(notification.NewSceneInfo, ActivePal3.Profile)))
                {
                    (ScnSceneInfo _, Quaternion cameraRotation, int transformOption) =
                        _cameraLastKnownState.Last(_ => _.sceneInfo.ModelEquals(notification.NewSceneInfo, ActivePal3.Profile));

                    initRotation = cameraRotation;
                    initTransformOption = transformOption;
                }
            }

            ApplySceneSettings(notification.NewSceneInfo, initTransformOption, initRotation);

            // Reset
            _initTransformOptionOnSceneLoad = null;
            _initRotationOnSceneLoad = null;
        }

        public void Execute(CameraFocusOnActorCommand command)
        {
            if (!_asyncCameraAnimationCts.IsCancellationRequested) _asyncCameraAnimationCts.Cancel();
            GameEntity lookAtEntity = _sceneManager.GetCurrentScene().GetActorGameEntity(command.ActorId);
            if (!lookAtEntity.IsNullOrDisposed())
            {
                _lookAtGameEntity = lookAtEntity;
            }
        }

        public void Execute(CameraFocusOnSceneObjectCommand command)
        {
            if (!_asyncCameraAnimationCts.IsCancellationRequested) _asyncCameraAnimationCts.Cancel();
            GameEntity lookAtEntity = _sceneManager.GetCurrentScene().GetSceneObject(command.SceneObjectId).GetGameEntity();
            if (!lookAtEntity.IsNullOrDisposed())
            {
                _lookAtGameEntity = lookAtEntity;
            }
        }

        public void Execute(GameStateChangedNotification command)
        {
            if (command.NewState == GameState.Gameplay)
            {
                _cameraFollowPlayer = true;
            }
        }

        public void Execute(ResetGameStateCommand command)
        {
            if (!_asyncCameraAnimationCts.IsCancellationRequested) _asyncCameraAnimationCts.Cancel();

            SetCurtainColor(Color.black);
            _currentAppliedDefaultTransformOption = 0;
            _initTransformOptionOnSceneLoad = null;
            _initRotationOnSceneLoad = null;
            _cameraLastKnownState.Clear();
            _cameraFollowPlayer = true;
        }

        public void Execute(CameraSetFieldOfViewCommand command)
        {
            _camera.fieldOfView = command.FieldOfView;
        }

        public void Execute(CameraOrbitHorizontalCommand command)
        {
            if (!_asyncCameraAnimationCts.IsCancellationRequested) _asyncCameraAnimationCts.Cancel();

            float oldDistance = _cameraOffset.Length();
            float newDistance = command.GameBoxDistance.ToEngineDistance();
            float distanceDelta = newDistance - oldDistance;

            if (command.Synchronous == 1)
            {
                WaitUntilCanceled waiter = new();
                _story.Execute(new ScriptRunnerAddWaiterRequest(waiter));
                Quaternion rotation = UnrealPrimitivesConvertor.ToEngineQuaternion(command.Pitch, command.Yaw, 0f);
                // Port fix: pass the cancellation token so the menu's init-view orbit
                // can be aborted when the story starts (otherwise the in-flight 20 s
                // orbit lands its final write mid-cutscene and pollutes the follow
                // offset for the rest of the scene).
                CoroutineScheduler.Run(OrbitAsync(rotation,
                    command.Duration,
                    (AnimationCurveType)command.CurveType,
                    distanceDelta,
                    () => waiter.CancelWait(),
                    _asyncCameraAnimationCts.Token));
            }
            else
            {
                _asyncCameraAnimationCts = new CancellationTokenSource();
                Quaternion rotation = UnrealPrimitivesConvertor.ToEngineQuaternion(command.Pitch, command.Yaw, 0f);
                CoroutineScheduler.Run(OrbitAsync(rotation,
                    command.Duration,
                    (AnimationCurveType)command.CurveType,
                    distanceDelta,
                    onFinished: null,
                    _asyncCameraAnimationCts.Token));
            }
        }

        public void Execute(CameraOrbitVerticalCommand command)
        {
            if (!_asyncCameraAnimationCts.IsCancellationRequested) _asyncCameraAnimationCts.Cancel();

            float oldDistance = _cameraOffset.Length();
            float newDistance = command.GameBoxDistance.ToEngineDistance();
            float distanceDelta = newDistance - oldDistance;

            if (command.Synchronous == 1)
            {
                WaitUntilCanceled waiter = new();
                _story.Execute(new ScriptRunnerAddWaiterRequest(waiter));
                Quaternion rotation = UnrealPrimitivesConvertor.ToEngineQuaternion(command.Pitch, command.Yaw, 0f);
                CoroutineScheduler.Run(OrbitAsync(rotation,
                    command.Duration,
                    (AnimationCurveType)command.CurveType,
                    distanceDelta,
                    () => waiter.CancelWait()));
            }
            else
            {
                _asyncCameraAnimationCts = new CancellationTokenSource();
                Quaternion rotation = UnrealPrimitivesConvertor.ToEngineQuaternion(command.Pitch, command.Yaw, 0f);
                CoroutineScheduler.Run(OrbitAsync(rotation,
                    command.Duration,
                    (AnimationCurveType)command.CurveType,
                    distanceDelta,
                    onFinished: null,
                    _asyncCameraAnimationCts.Token));
            }
        }

        public void Execute(CameraMoveToLookAtPointCommand command)
        {
            if (!_asyncCameraAnimationCts.IsCancellationRequested) _asyncCameraAnimationCts.Cancel();

            _cameraFollowPlayer = false;
            const float duration = 1f;

            if (command.Synchronous == 1)
            {
                WaitUntilCanceled waiter = new();
                _story.Execute(new ScriptRunnerAddWaiterRequest(waiter));
                Vector3 position = _cameraOffset + new GameBoxVector3(
                    command.GameBoxXPosition,
                    command.GameBoxYPosition,
                    command.GameBoxZPosition).ToEnginePosition();
                CoroutineScheduler.Run(MoveAsync(position,
                    duration,
                    AnimationCurveType.Sine,
                    () => waiter.CancelWait()));
            }
            else
            {
                _asyncCameraAnimationCts = new CancellationTokenSource();
                Vector3 position = _cameraOffset + new GameBoxVector3(
                    command.GameBoxXPosition,
                    command.GameBoxYPosition,
                    command.GameBoxZPosition).ToEnginePosition();
                CoroutineScheduler.Run(MoveAsync(position,
                    duration,
                    AnimationCurveType.Sine,
                    onFinished: null,
                    _asyncCameraAnimationCts.Token));
            }
        }

        public void Execute(CameraMoveToDefaultLookAtPointCommand command)
        {
            if (!_asyncCameraAnimationCts.IsCancellationRequested) _asyncCameraAnimationCts.Cancel();

            WaitUntilCanceled waiter = new();
            _story.Execute(new ScriptRunnerAddWaiterRequest(waiter));

            if (_story.Player.LastKnownPosition.HasValue)
            {
                Vector3 position = _cameraOffset + _story.Player.LastKnownPosition.Value;
                CoroutineScheduler.Run(MoveAsync(position,
                    command.Duration,
                    AnimationCurveType.Sine,
                    () => waiter.CancelWait()));
            }
            else
            {
                _cameraFollowPlayer = true;
            }
        }
    }
}
