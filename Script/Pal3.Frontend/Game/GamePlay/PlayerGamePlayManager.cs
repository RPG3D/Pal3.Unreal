// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.GamePlay
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Actor;
    using Actor.Controllers;
    using Camera;
    using Command;
    using Command.Extensions;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Constants;
    using Core.Contract.Enums;
    using Core.DataReader.Scn;
    using Core.Utilities;
    using Data;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Engine.Extensions;
    using Engine.Logging;
    using GameSystems.Team;
    using Runtime;
    using Scene;
    using Scene.SceneObjects;
    using State;

    using Quaternion = global::Pal3.Presentation.Quaternion;

    public partial class PlayerGamePlayManager : IDisposable,
        ICommandExecutor<ActorEnablePlayerControlCommand>,
        ICommandExecutor<ActorSetTilePositionCommand>,
        ICommandExecutor<PlayerEnableInputCommand>,
        ICommandExecutor<LongKuiSwitchModeCommand>,
        ICommandExecutor<SceneLeavingCurrentSceneNotification>,
        ICommandExecutor<ScenePostLoadingNotification>,
        ICommandExecutor<PlayerActorLookAtSceneObjectCommand>,
        ICommandExecutor<ResetGameStateCommand>
    {
        private readonly GameResourceProvider _resourceProvider;
        private readonly Pal3StoryController _story;
        private readonly Pal3Input _inputActions;
        private readonly SceneManager _sceneManager;
        private readonly CameraManager _cameraManager;

        private string _currentMovementSfxAudioName = string.Empty;

        private bool _isTilePositionPendingNotify;

        private string _lastKnownPlayerActorAction = string.Empty;

        private int _longKuiLastKnownMode = 0;

        private GameActor _playerActor;
        private GameEntity _playerActorGameEntity;
        private ActorController _playerActorController;
        private ActorActionController _playerActorActionController;
        private ActorMovementController _playerActorMovementController;

        private const int LAST_KNOWN_SCENE_STATE_LIST_MAX_LENGTH = 2;
        private readonly List<(ScnSceneInfo sceneInfo,
            int actorNavIndex,
            TileCoord actorTilePosition,
            Vector3 actorFacing)> _playerActorLastKnownSceneState = new ();

        public PlayerGamePlayManager(GameResourceProvider resourceProvider,
            Pal3StoryController story,
            Pal3Input inputActions,
            SceneManager sceneManager,
            CameraManager cameraManager)
        {
            _resourceProvider = Requires.IsNotNull(resourceProvider, nameof(resourceProvider));
            _story = story;
            _inputActions = Requires.IsNotNull(inputActions, nameof(inputActions));
            _sceneManager = Requires.IsNotNull(sceneManager, nameof(sceneManager));
            _cameraManager = Requires.IsNotNull(cameraManager, nameof(cameraManager));

            _inputActions.Interact += InteractionPerformed;
            _inputActions.MovementStopped += MovementCanceled;
            _inputActions.SwitchPrevious += SwitchToPreviousPlayerActorPerformed;
            _inputActions.SwitchNext += SwitchToNextPlayerActorPerformed;

            ActivePal3.Session.Executors.Register(this);
        }

        public void Dispose()
        {
            _inputActions.Interact -= InteractionPerformed;
            _inputActions.MovementStopped -= MovementCanceled;
            _inputActions.SwitchPrevious -= SwitchToPreviousPlayerActorPerformed;
            _inputActions.SwitchNext -= SwitchToNextPlayerActorPerformed;
            ActivePal3.Session.Executors.UnRegister(this);
        }

        public void Update(float deltaTime)
        {
            if (_playerActorGameEntity.IsNullOrDisposed()) return;

            bool isPlayerInControl = false;

            if (_story.State.GetCurrentState() == GameState.Gameplay &&
                _story.Player.IsPlayerInputEnabled() &&
                _story.Player.IsPlayerActorControlEnabled())
            {
                isPlayerInControl = true;
                ReadInputAndMovePlayerIfNeeded(deltaTime);
            }

            bool shouldUpdatePlayerActorMovementSfx = false;

            Vector3 position = _playerActorGameEntity.Transform.Position;
            int layerIndex = _playerActorMovementController.GetCurrentLayerIndex();

            if (!(position == _story.Player.LastKnownPosition &&
                  layerIndex == _story.Player.LastKnownLayerIndex))
            {
                _story.Player.LastKnownPosition = position;
                TileCoord tilePosition = _playerActorMovementController.GetTilePosition();
                if (!(tilePosition == _story.Player.LastKnownTilePosition &&
                      layerIndex == _story.Player.LastKnownLayerIndex))
                {
                    shouldUpdatePlayerActorMovementSfx = true;
                    _story.Player.LastKnownTilePosition = tilePosition;
                    PlayerActorTilePositionChanged(layerIndex, tilePosition, !isPlayerInControl);
                }
                else if (_isTilePositionPendingNotify)
                {
                    PlayerActorTilePositionChanged(layerIndex, tilePosition, !isPlayerInControl);
                    _isTilePositionPendingNotify = false;
                }
            }

            _story.Player.LastKnownLayerIndex = layerIndex;

            string currentAction = _playerActorActionController.GetCurrentAction();
            if (currentAction != _lastKnownPlayerActorAction)
            {
                _lastKnownPlayerActorAction = currentAction;
                shouldUpdatePlayerActorMovementSfx = true;
            }

            if (shouldUpdatePlayerActorMovementSfx)
            {
                UpdatePlayerActorMovementSfx(_lastKnownPlayerActorAction);
            }
        }

        private void PlayerActorTilePositionChanged(int layerIndex, TileCoord tilePosition, bool movedByScript)
        {
            _story.Execute(new PlayerActorTilePositionUpdatedNotification(
                    tilePosition.X,
                    tilePosition.Y,
                    layerIndex,
                    movedByScript));
        }

        private void MovementCanceled()
        {
            _playerActorActionController.PerformAction(ActorActionType.Stand);
        }

        public void Execute(PlayerActorLookAtSceneObjectCommand command)
        {
            UETransform actorTransform = _playerActorGameEntity.Transform;
            SceneObject sceneObject = _sceneManager.GetCurrentScene().GetSceneObject(command.SceneObjectId);

            if (sceneObject?.GetGameEntity() is { } sceneObjectGameEntity)
            {
                Vector3 objectPosition = sceneObjectGameEntity.Transform.Position;

                actorTransform.LookAt(new Vector3(
                    objectPosition.X,
                    actorTransform.Position.Y,
                    objectPosition.Z));
            }
        }

        public void Execute(ActorEnablePlayerControlCommand command)
        {
            // Check if actor is player actor.
            if (!Enum.IsDefined(typeof(PlayerActorId), command.ActorId))
            {
                EngineLogger.LogError("Cannot enable player control for actor " +
                               $"{command.ActorId} since actor is not a player actor");
                return;
            }

            // Stop & dispose current player actor movement sfx
            if (!_playerActorGameEntity.IsNullOrDisposed())
            {
                _currentMovementSfxAudioName = string.Empty;
                _story.Execute(new StopSfxPlayingAtGameEntityRequest(_playerActorGameEntity,
                        AudioConstants.PlayerActorMovementSfxAudioSourceName,
                        disposeSource: true));
            }

            // Reset & dispose current player actor's jump indicators
            int jumpableAreaEnterCount = _jumpableAreaEnterCount;
            ResetAndDisposeJumpIndicators();

            Vector3? lastActivePlayerActorPosition = null;
            Quaternion? lastActivePlayerActorRotation = null;
            int? lastActivePlayerActorNavLayerIndex = null;

            // Deactivate current player actor
            if (!_playerActorGameEntity.IsNullOrDisposed() &&
                _playerActor.Id != command.ActorId &&
                _playerActorController != null &&
                _playerActorController.IsActive)
            {
                lastActivePlayerActorNavLayerIndex = _playerActorMovementController.GetCurrentLayerIndex();
                _playerActorGameEntity.Transform.GetPositionAndRotation(out Vector3 currentPosition, out Quaternion currentRotation);
                lastActivePlayerActorPosition = currentPosition;
                lastActivePlayerActorRotation = currentRotation;
                _story.Execute(new ActorActivateCommand(_playerActor.Id, 0));
            }

            // Set target actor as player actor
            _playerActorController = _sceneManager.GetCurrentScene().Controllers[command.ActorId];
            _playerActor = _playerActorController.GetActor();
            _playerActorGameEntity = _playerActorController.GameEntity;
            _playerActorActionController = _playerActorController.Action;
            _playerActorMovementController = _playerActorController.Movement;

            if (!ActivePal3.IsPal3A)
            {
                // LongKui should stay blue form when player control is enabled
                if (command.ActorId == (int)PlayerActorId.LongKui)
                {
                    _story.Execute(new LongKuiSwitchModeCommand(0));
                }
            }

            // Just to make sure the new actor is activated
            if (!_playerActorController.IsActive)
            {
                _story.Execute(new ActorActivateCommand(_playerActor.Id, 1));

                // Inherent nav layer index
                if (lastActivePlayerActorNavLayerIndex.HasValue)
                {
                    _playerActorMovementController.SetNavLayer(lastActivePlayerActorNavLayerIndex.Value);
                }
                // Inherent position
                if (lastActivePlayerActorPosition.HasValue)
                {
                    _playerActorGameEntity.Transform.Position = lastActivePlayerActorPosition.Value;
                }
                // Inherent rotation
                if (lastActivePlayerActorRotation.HasValue)
                {
                    _playerActorGameEntity.Transform.Rotation = lastActivePlayerActorRotation.Value;
                }
            }

            // Reset states
            _story.Player.LastKnownPosition = null;
            _story.Player.LastKnownTilePosition = null;
            _story.Player.LastKnownLayerIndex = null;
            _lastKnownPlayerActorAction = string.Empty;

            // Inherent jumpable state
            if (jumpableAreaEnterCount > 0)
            {
                PlayerActorEnteredJumpableArea();
                // Inherent jumpable area enter count
                _jumpableAreaEnterCount = jumpableAreaEnterCount;
            }
        }

        public void Execute(PlayerEnableInputCommand command)
        {
            if (command.Enable == 0)
            {
                if (_playerActorMovementController != null)
                {
                    _playerActorMovementController.CancelMovement();
                }

                if (_playerActorActionController != null &&
                    !string.IsNullOrEmpty(_playerActorActionController.GetCurrentAction()) &&
                    !string.Equals(ActivePal3.Profile.Actors.ActionToNameMap[ActorActionType.Stand],
                        _playerActorActionController.GetCurrentAction(),
                        StringComparison.OrdinalIgnoreCase))
                {
                    _playerActorActionController.PerformAction(ActorActionType.Stand);
                }

                _story.Player.LastKnownPosition = null;
                _story.Player.LastKnownTilePosition = null;
                _story.Player.LastKnownLayerIndex = null;
            }
        }

        public void Execute(ActorSetTilePositionCommand command)
        {
            if (_playerActor != null && _playerActor.Id == command.ActorId)
            {
                _isTilePositionPendingNotify = true;
            }
        }

        public void Execute(SceneLeavingCurrentSceneNotification command)
        {
            if (_sceneManager.GetCurrentScene() is not { } currentScene) return;

            // Stop current player actor movement sfx
            if (!_playerActorGameEntity.IsNullOrDisposed())
            {
                _currentMovementSfxAudioName = string.Empty;
                _story.Execute(new StopSfxPlayingAtGameEntityRequest(_playerActorGameEntity,
                        AudioConstants.PlayerActorMovementSfxAudioSourceName,
                        disposeSource: true));
            }

            // Remove game play indicators
            ResetAndDisposeJumpIndicators();

            _playerActorLastKnownSceneState.Add((
                currentScene.GetSceneInfo(),
                _playerActorMovementController.GetCurrentLayerIndex(),
                _playerActorMovementController.GetTilePosition(),
                !_playerActorGameEntity.IsNullOrDisposed()
                    ? _playerActorGameEntity.Transform.Forward
                    : Vector3.UnitZ));

            if (_playerActorLastKnownSceneState.Count > LAST_KNOWN_SCENE_STATE_LIST_MAX_LENGTH)
            {
                _playerActorLastKnownSceneState.RemoveAt(0);
            }
        }

        public void Execute(ScenePostLoadingNotification notification)
        {
            int playerActorId = _story.Player.GetPlayerActorId();

            _story.Execute(new ActorActivateCommand(playerActorId, 1));

            if (_playerActorLastKnownSceneState.Count > 0 && _playerActorLastKnownSceneState.Any(_ =>
                        _.sceneInfo.ModelEquals(notification.NewSceneInfo, ActivePal3.Profile)))
            {
                (ScnSceneInfo _, int actorNavIndex, TileCoord actorTilePosition, Vector3 actorFacing) =
                    _playerActorLastKnownSceneState.Last(_ => _.sceneInfo.ModelEquals(notification.NewSceneInfo, ActivePal3.Profile));

                _story.Execute(new ActorSetNavLayerCommand(playerActorId, actorNavIndex));
                _story.Execute(new ActorSetTilePositionCommand(playerActorId, actorTilePosition.X, actorTilePosition.Y));

                _sceneManager.GetCurrentScene()
                    .GetActorGameEntity(playerActorId).Transform.Forward = actorFacing;
            }

            if (_story.Player.IsPlayerActorControlEnabled())
            {
                _story.Execute(new ActorEnablePlayerControlCommand(playerActorId));
            }

            if (_story.Player.IsPlayerInputEnabled())
            {
                _story.Execute(new PlayerEnableInputCommand(1));
            }

            if (!ActivePal3.IsPal3A)
            {
                _story.Execute(new LongKuiSwitchModeCommand(_longKuiLastKnownMode));
            }

            _isTilePositionPendingNotify = true;
        }

        public void Execute(ResetGameStateCommand command)
        {
            ResetAndDisposeJumpIndicators();

            _playerActorLastKnownSceneState.Clear();

            _currentMovementSfxAudioName = string.Empty;

            _lastKnownPlayerActorAction = string.Empty;
            _isTilePositionPendingNotify = false;

            if (!ActivePal3.IsPal3A)
            {
                _longKuiLastKnownMode = 0;
            }

            _playerActor = null;
            _playerActorGameEntity = null;
            _playerActorController = null;
            _playerActorActionController = null;
            _playerActorMovementController = null;
        }

        public void Execute(LongKuiSwitchModeCommand command)
        {
            _longKuiLastKnownMode = command.Mode;
        }
    }
}
