// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.GamePlay
{
    using Engine.Core.Implementation;
    using System;
    using System.Collections;
    using Command;
    using Command.Extensions;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Constants;
    using Core.Contract.Enums;
    using Core.Primitives;
    using Engine.Core.Abstraction;
    using Engine.Extensions;
    using Engine.Logging;
    using Engine.Renderer;
    using global::Pal3.Presentation;
    using Scene;
    using Scene.SceneObjects;
    using Script.Waiter;

    using Quaternion = global::Pal3.Presentation.Quaternion;

    public partial class PlayerGamePlayManager :
        ICommandExecutor<ActorPerformClimbActionCommand>
    {
        public void Execute(ActorPerformClimbActionCommand command)
        {
            GameScene scene = _sceneManager.GetCurrentScene();
            SceneObject climbableSceneObject = scene.GetSceneObject(command.ObjectId);
            GameEntity climbableEntity = climbableSceneObject.GetGameEntity();
            if (climbableEntity.IsNullOrDisposed())
            {
                EngineLogger.LogError($"Scene object not found or not activated yet: {command.ObjectId}");
                return;
            }

            Vector3 climbableObjectPosition = climbableEntity.Transform.Position;
            Vector3 climbableObjectFacing = new GameBoxVector3(0f, climbableSceneObject.ObjectInfo.GameBoxYRotation, 0f)
                .ToEngineQuaternion() * Vector3.UnitZ;

            Vector3 lowerPosition = climbableObjectFacing.UnitOrZero() * 0.5f + climbableObjectPosition;
            Vector3 lowerStandingPosition = climbableObjectFacing.UnitOrZero() * 1.5f + climbableObjectPosition;
            Vector3 upperPosition = -climbableObjectFacing.UnitOrZero() * 0.5f + climbableObjectPosition;
            Vector3 upperStandingPosition = -climbableObjectFacing.UnitOrZero() * 1.5f + climbableObjectPosition;

            int currentPlayerLayer = _playerActorMovementController.GetCurrentLayerIndex();

            bool climbUp = (command.ClimbUp == 1);
            float climbableHeight = climbableEntity.GetComponentInChildren<StaticMeshRenderer>()
                                      .GetRendererBounds().max.Y / 2f; // Half is enough for the animation

            Vector3 playerCurrentPosition = _playerActorGameEntity.Transform.Position;
            if (command.ClimbUp == 1)
            {
                lowerPosition.Y = playerCurrentPosition.Y;
                lowerStandingPosition.Y = playerCurrentPosition.Y;
                upperPosition.Y = playerCurrentPosition.Y + climbableHeight;
                upperStandingPosition.Y = playerCurrentPosition.Y + climbableHeight;
            }
            else
            {
                lowerPosition.Y = playerCurrentPosition.Y - climbableHeight;
                lowerStandingPosition.Y = playerCurrentPosition.Y - climbableHeight;
                upperPosition.Y = playerCurrentPosition.Y;
                upperStandingPosition.Y = playerCurrentPosition.Y;
            }

            WaitUntilCanceled waiter = new();
            _story.Execute(new ScriptRunnerAddWaiterRequest(waiter));

            bool climbAnimationOnly = command.ClimbUp != -1;
            CoroutineScheduler.Run(PlayerActorMoveToClimbableObjectAndClimbAsync(climbableEntity,
                climbUp,
                climbAnimationOnly,
                climbableHeight,
                lowerPosition,
                lowerStandingPosition,
                upperPosition,
                upperStandingPosition,
                currentPlayerLayer,
                currentPlayerLayer,
                () => waiter.CancelWait()));
        }

        public IEnumerator PlayerActorMoveToClimbableObjectAndClimbAsync(
            GameEntity climbableGameEntity,
            bool climbUp,
            bool climbOnly,
            float climbableHeight,
            Vector3 lowerPosition,
            Vector3 lowerStandingPosition,
            Vector3 upperPosition,
            Vector3 upperStandingPosition,
            int lowerLayer,
            int upperLayer,
            Action onFinished = null)
        {
            yield return _playerActorMovementController
                .MoveDirectlyToAsync(climbUp ? lowerPosition : upperPosition, 0, true);

            _playerActorActionController.PerformAction(climbUp ? ActorActionType.Climb : ActorActionType.ClimbDown);

            Vector3 newPosition = new Vector3(lowerPosition.X, _playerActorGameEntity.Transform.Position.Y, lowerPosition.Z);
            float objectRotationY = climbableGameEntity.Transform.EulerAngles.Y;
            Quaternion newRotation = Quaternion.Euler(0f, objectRotationY + 180f, 0f);

            _playerActorGameEntity.Transform.SetPositionAndRotation(newPosition, newRotation);

            if (climbUp)
            {
                float currentHeight = 0f;
                while (currentHeight < climbableHeight)
                {
                    float deltaHeight = GameClock.DeltaTime * ActorConstants.PlayerActorClimbSpeed;
                    currentHeight += deltaHeight;
                    _playerActorGameEntity.Transform.Position += new Vector3(0f, deltaHeight, 0f);
                    yield return null;
                }

                if (!climbOnly)
                {
                    _playerActorMovementController.SetNavLayer(upperLayer);
                    yield return _playerActorMovementController
                        .MoveDirectlyToAsync(upperStandingPosition, MovementMode.Walk, ignoreObstacle: true);
                    _playerActorGameEntity.Transform.Position = upperStandingPosition;
                }
            }
            else
            {
                float currentHeight = climbableHeight;
                while (currentHeight > 0f)
                {
                    float deltaHeight = GameClock.DeltaTime * ActorConstants.PlayerActorClimbSpeed;
                    currentHeight -= deltaHeight;
                    _playerActorGameEntity.Transform.Position -= new Vector3(0f, deltaHeight, 0f);
                    yield return null;
                }

                if (!climbOnly)
                {
                    _playerActorMovementController.SetNavLayer(lowerLayer);
                    yield return _playerActorMovementController
                        .MoveDirectlyToAsync(lowerStandingPosition, MovementMode.Walk, ignoreObstacle: true);
                    _playerActorGameEntity.Transform.Position = lowerStandingPosition;
                }
            }

            onFinished?.Invoke();
        }
    }
}