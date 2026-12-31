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

            var facing = new GameBoxVector3(0, climbableSceneObject.ObjectInfo.GameBoxYRotation, 0)
                .ToEngineQuaternion() * Vector3.UnitZ;
            float height = climbableEntity.GetComponentInChildren<StaticMeshRenderer>().GetRendererBounds().max.Y / 2f;
            var route = MechanismRoutes.ScriptClimb(climbableEntity.Transform.Position, facing,
                _playerActorGameEntity.Transform.Position.Y, _playerActorMovementController.GetCurrentLayerIndex(),
                height, command.ClimbUp == 1);

            WaitUntilCanceled waiter = new();
            _story.Execute(new ScriptRunnerAddWaiterRequest(waiter));

            CoroutineScheduler.Run(ClimbAsync(climbableEntity, route, command.ClimbUp != -1, waiter.CancelWait));
        }

        internal IEnumerator ClimbAsync(GameEntity entity, ClimbRoute route, bool climbOnly, Action? onFinished = null)
        {
            try
            {
                yield return _playerActorMovementController.MoveDirectlyToAsync(route.Entry, 0, true);
                _playerActorActionController.PerformAction(route.Up ? ActorActionType.Climb : ActorActionType.ClimbDown);
                var transform = _playerActorGameEntity.Transform;
                var start = route.Lower with { Y = transform.Position.Y };
                transform.SetPositionAndRotation(start, Quaternion.Euler(0, entity.Transform.EulerAngles.Y + 180, 0));
                for (float elapsed = 0; elapsed * ActorConstants.PlayerActorClimbSpeed < route.Height;)
                {
                    elapsed += GameClock.DeltaTime;
                    transform.Position = start + Vector3.UnitY * route.HeightAt(elapsed);
                    yield return null;
                }
                if (!climbOnly)
                {
                    _playerActorMovementController.SetNavLayer(route.ExitLayer);
                    yield return _playerActorMovementController.MoveDirectlyToAsync(route.Exit, MovementMode.Walk, ignoreObstacle: true);
                    transform.Position = route.Exit;
                }
            }
            finally { onFinished?.Invoke(); }
        }
    }
}
