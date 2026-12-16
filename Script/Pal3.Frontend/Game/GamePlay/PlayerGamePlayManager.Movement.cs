// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.GamePlay
{
    using System.Collections.Generic;
    using Actor.Controllers;
    using Command;
    using Command.Extensions;
    using Core.Command;
    using Core.Contract.Constants;
    using Core.Contract.Enums;
    using Core.DataReader.Nav;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Scene;
    using Scene.SceneObjects.Common;

    using Quaternion = global::Pal3.Presentation.Quaternion;

    public partial class PlayerGamePlayManager
    {
        private const float PLAYER_ACTOR_MOVEMENT_SFX_WALK_VOLUME = 0.6f;
        private const float PLAYER_ACTOR_MOVEMENT_SFX_RUN_VOLUME = 1.0f;

        private void ReadInputAndMovePlayerIfNeeded(float deltaTime)
        {
            var axis = _inputActions.Movement;
            Vector2 movement = new(axis.X, axis.Y);
            if (movement.Length() <= 0.01f) return;

            MovementMode movementMode = movement.Length() < 0.7f ? MovementMode.Walk : MovementMode.Run;
            ActorActionType movementAction = movementMode == MovementMode.Walk ? ActorActionType.Walk : ActorActionType.Run;
            _playerActorMovementController.CancelMovement();
            UETransform cameraTransform = _cameraManager.GetCameraTransform();
            Vector2 normalizedDirection = movement.UnitOrZero();
            Vector3 inputDirection = cameraTransform.Forward * normalizedDirection.Y +
                                     cameraTransform.Right * normalizedDirection.X;
            MovementResult result = PlayerActorMoveTowards(inputDirection, movementMode, deltaTime);
            _playerActorActionController.PerformAction(result == MovementResult.Blocked
                ? ActorActionType.Stand
                : movementAction);
        }

        /// <summary>
        /// Adjust some degrees to the inputDirection to prevent player actor
        /// from hitting into the wall and gets blocked.
        /// This process is purely for improving the gameplay experience.
        /// </summary>
        /// <param name="inputDirection">User input direction in game space</param>
        /// <param name="movementMode">Player actor movement mode</param>
        /// <param name="deltaTime">Delta time</param>
        /// <returns>MovementResult</returns>
        private MovementResult PlayerActorMoveTowards(Vector3 inputDirection, MovementMode movementMode, float deltaTime)
        {
            Vector3 playerActorPosition = _playerActorGameEntity.Transform.Position;

            float maxDistanceDelta = _playerActor.GetMovementSpeed(movementMode) * deltaTime;
            float maxRadiansDelta = _playerActor.GetRotationSpeed() * deltaTime;

            MovementResult result = _playerActorMovementController.MoveTowards(
                playerActorPosition + inputDirection,
                movementMode,
                ignoreObstacle: false,
                maxDistanceDelta,
                maxRadiansDelta);

            if (result != MovementResult.Blocked) return result;

            if (_playerActorMovementController.IsDuringCollision()) return result;

            // Don't adjust direction if player actor is inside jumpable area
            if (IsPlayerActorInsideJumpableArea()) return result;

            // Try change direction a little bit to see if it works
            for (int degrees = 2; degrees <= 80; degrees+= 2)
            {
                // + degrees
                {
                    Vector3 newDirection = Quaternion.Euler(0f, degrees, 0f) * inputDirection;
                    result = _playerActorMovementController.MoveTowards(
                        playerActorPosition + newDirection,
                        movementMode,
                        ignoreObstacle: false,
                        maxDistanceDelta,
                        maxRadiansDelta);
                    if (result != MovementResult.Blocked) return result;
                }
                // - degrees
                {
                    Vector3 newDirection = Quaternion.Euler(0f, -degrees, 0f) * inputDirection;
                    result = _playerActorMovementController.MoveTowards(
                        playerActorPosition + newDirection,
                        movementMode,
                        ignoreObstacle: false,
                        maxDistanceDelta,
                        maxRadiansDelta);
                    if (result != MovementResult.Blocked) return result;
                }
            }

            return result;
        }

        private string GetMovementSfxName(ActorActionType movementAction)
        {
            if (movementAction is not (ActorActionType.Walk or ActorActionType.Run)) return string.Empty;

            if (!ActivePal3.IsPal3A)
            {
                string sfxPrefix = movementAction == ActorActionType.Walk ?
                    AudioConstants.MainActorWalkSfxNamePrefix : AudioConstants.MainActorRunSfxNamePrefix;

                Tilemap tileMap = _sceneManager.GetCurrentScene().GetTilemap();
                if ((_story.Player.LastKnownPosition.HasValue &&
                     _story.Player.LastKnownLayerIndex.HasValue) &&
                    tileMap.TryGetTile(_story.Player.LastKnownPosition.Value,
                        _story.Player.LastKnownLayerIndex.Value, out NavTile tile))
                {
                    return tile.FloorType switch
                    {
                        FloorType.Grass => sfxPrefix + 'b',
                        FloorType.Snow => sfxPrefix + 'c',
                        FloorType.Sand => sfxPrefix + 'd',
                        _ => sfxPrefix + 'a'
                    };
                }
                else
                {
                    return sfxPrefix + 'a';
                }
            }
            else
            {
                if (movementAction == ActorActionType.Walk)
                {
                    return AudioConstants.MainActorWalkSfxName;
                }
                else
                {
                    return _playerActor.Id == (int)PlayerActorId.WangPengXu ?
                        AudioConstants.WangPengXuFlySfxName : AudioConstants.MainActorRunSfxName;
                }
            }
        }

        private void UpdatePlayerActorMovementSfx(string playerActorAction)
        {
            string newMovementSfxAudioFileName = string.Empty;
            ActorActionType actionType = ActorActionType.Walk;

            if (string.Equals(playerActorAction, ActivePal3.Profile.Actors.ActionToNameMap[ActorActionType.Walk]))
            {
                newMovementSfxAudioFileName = GetMovementSfxName(ActorActionType.Walk);
                actionType = ActorActionType.Walk;
            }
            else if (string.Equals(playerActorAction, ActivePal3.Profile.Actors.ActionToNameMap[ActorActionType.Run]))
            {
                newMovementSfxAudioFileName = GetMovementSfxName(ActorActionType.Run);
                actionType = ActorActionType.Run;
            }

            if (string.Equals(_currentMovementSfxAudioName, newMovementSfxAudioFileName)) return;

            _currentMovementSfxAudioName = newMovementSfxAudioFileName;

            if (string.IsNullOrEmpty(_currentMovementSfxAudioName))
            {
                _story.Execute(new StopSfxPlayingAtGameEntityRequest(_playerActorGameEntity,
                        AudioConstants.PlayerActorMovementSfxAudioSourceName,
                        disposeSource: false));
            }
            else
            {
                _story.Execute(new AttachSfxToGameEntityRequest(_playerActorGameEntity,
                        newMovementSfxAudioFileName,
                        AudioConstants.PlayerActorMovementSfxAudioSourceName,
                        loopCount: -1,
                        actionType == ActorActionType.Walk
                            ? PLAYER_ACTOR_MOVEMENT_SFX_WALK_VOLUME
                            : PLAYER_ACTOR_MOVEMENT_SFX_RUN_VOLUME,
                        startDelayInSeconds: 0f,
                        interval: 0f));
            }
        }
    }
}
