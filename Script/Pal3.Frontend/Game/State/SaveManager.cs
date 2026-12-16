// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.State
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using Actor;
    using Actor.Controllers;
    using Audio;
    using Camera;
    using Command;
    using Command.Extensions;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Constants;
    using Core.Contract.Enums;
    using Core.DataReader.Scn;
    using Core.Primitives;
    using Core.Utilities;
    using Effect.PostProcessing;
    using Engine.Core.Abstraction;
    using Engine.Extensions;
    using Engine.Logging;
    using global::Pal3.Presentation;
    using GamePlay;
    using Scene;
    using Script;
    using UI;


    using Quaternion = global::Pal3.Presentation.Quaternion;

    public enum SaveLevel
    {
        Minimal = 0,
        Full
    }

    public sealed class SaveManager : IDisposable,
        ICommandExecutor<GameStateChangedNotification>,
        ICommandExecutor<GameSwitchToMainMenuCommand>
    {
        public const int AutoSaveSlotIndex = 0;
        public const int ManualSlotCount = 99;
        public bool IsAutoSaveEnabled { get; set; } = false;
        public bool IsRestoring => _game.IsRestoring;
        public string? LastLoadError { get; private set; }

        private const string SAVE_FILE_FORMAT = "slot_{0}_v1.txt";
        private const string SAVE_FOLDER_NAME = "Saves";
        private const float AUTO_SAVE_MIN_DURATION = 120f; // 2 minutes

        private readonly SceneManager _sceneManager;
        private readonly Runtime.Pal3StoryController _game;
        private readonly CameraManager _cameraManager;
        private readonly InformationManager _information;
        private readonly AudioManager _audioManager;
        private readonly PostProcessManager _postProcessManager;

        private double _lastAutoSaveTime = -AUTO_SAVE_MIN_DURATION;
        private readonly string _saveFolder;
        public SaveManager(SceneManager sceneManager,
            Runtime.Pal3StoryController game,
            CameraManager cameraManager,
            AudioManager audioManager,
            PostProcessManager postProcessManager, InformationManager information)
        {
            _information = information;
            _sceneManager = Requires.IsNotNull(sceneManager, nameof(sceneManager));
            _game = game;
            _cameraManager = Requires.IsNotNull(cameraManager, nameof(cameraManager));
            _audioManager = Requires.IsNotNull(audioManager, nameof(audioManager));
            _postProcessManager = Requires.IsNotNull(postProcessManager, nameof(postProcessManager));

            // UnrealSharp hosts both games in one application. Preserve PAL3's existing
            // slots while giving PAL3A its own auto-save and 99 manual slots.
            _saveFolder = Path.Combine(UnrealSharp.SharpDemo.UProjectStorageLibrary.ResolveWritableSavedDirectory(),
                Constants.GameConstants.IsPal3A ? Constants.GameConstants.AppName : string.Empty,
                SAVE_FOLDER_NAME);
            Directory.CreateDirectory(_saveFolder);

            ActivePal3.Session.Executors.Register(this);
        }

        public void Dispose()
        {
            ActivePal3.Session.Executors.UnRegister(this);
        }

        private string GetSaveFilePath(int slotIndex)
        {
            if (slotIndex < AutoSaveSlotIndex || slotIndex > ManualSlotCount)
            {
                throw new ArgumentOutOfRangeException(nameof(slotIndex));
            }
            return Path.Combine(_saveFolder, string.Format(SAVE_FILE_FORMAT, slotIndex));
        }

        public bool SaveSlotExists(int slotIndex)
        {
            return File.Exists(GetSaveFilePath(slotIndex));
        }

        public DateTime GetSaveSlotLastWriteTime(int slotIndex)
        {
            return File.GetLastWriteTime(GetSaveFilePath(slotIndex));
        }

        public bool SaveGameStateToSlot(int slotIndex, IList<ICommand> stateCommands)
        {
            string saveFilePath = GetSaveFilePath(slotIndex);
            string temporaryPath = saveFilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporaryPath, string.Join('\n', stateCommands.Select(ActivePal3.Session.Commands.Format)));
                File.Move(temporaryPath, saveFilePath, overwrite: true);
                EngineLogger.Log($"Game state saved to: {saveFilePath}");
                return true;
            }
            catch (Exception ex)
            {
                EngineLogger.LogException(ex);
                return false;
            }
            finally
            {
                try { File.Delete(temporaryPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        public string LoadFromSaveSlot(int slotIndex)
        {
            return SaveSlotExists(slotIndex) ? File.ReadAllText(GetSaveFilePath(slotIndex)) : null;
        }

        public void Restore(string content, Action beforeRestore)
        {
            _game.Restore(content, scene =>
            {
                Pal3Boot.CheckSceneResources(scene.SceneCityName, scene.SceneName);
                beforeRestore();
                LastLoadError = null;
                IsAutoSaveEnabled = false;
                _information.EnableNoteDisplay(false);
            }, position =>
            {
                var current = _sceneManager.GetCurrentScene();
                var actor = current.GetActorGameEntity(position.ActorId);
                int layer = actor.GetComponent<ActorMovementController>().GetCurrentLayerIndex();
                var point = new Vector3(position.XPosition, actor.Transform.Position.Y, position.ZPosition);
                if (!current.GetTilemap().TryGetTile(point, layer, out _))
                    throw new FormatException("The saved actor position is outside the navigation map.");
                actor.Transform.Position = point;
            }, error =>
            {
                _information.EnableNoteDisplay(true);
                IsAutoSaveEnabled = error == null;
                if (error == null) return;
                LastLoadError = error.GetBaseException().Message;
                _cameraManager.SetCurtainColor(global::Pal3.Presentation.Color.clear);
                Pal3Boot.ReturnToSaveMenu();
                EngineLogger.LogException(error);
            });
        }

        public List<ICommand> ConvertCurrentGameStateToCommands(SaveLevel saveLevel)
        {
            if (_sceneManager.GetCurrentScene() is not { } currentScene) return null;

            int currentPlayerActorId = _game.Player.GetPlayerActorId();
            var movement = currentScene.Controllers[currentPlayerActorId].Movement;
            var commands = new List<ICommand>();
            foreach (var (actorId, controller) in currentScene.Controllers)
                if (actorId != currentPlayerActorId) SaveNpcActorState(commands, actorId, controller);

            if (!ActivePal3.IsPal3A)
            {
                // Save LongKui state
                int longKuiCurrentMode = currentScene.GetActorGameEntity((int) PlayerActorId.LongKui)
                    .GetComponent<LongKuiController>()
                    .GetCurrentMode();
                if (longKuiCurrentMode != 0)
                {
                    commands.Add(new LongKuiSwitchModeCommand(longKuiCurrentMode));
                }

                // Save HuaYing state
                GameEntity huaYingGameEntity = currentScene.GetActorGameEntity((int) PlayerActorId.HuaYing);
                int huaYingCurrentMode = huaYingGameEntity.GetComponent<HuaYingController>().GetCurrentMode();
                if (huaYingCurrentMode != 1)
                {
                    commands.Add(new HuaYingSwitchBehaviourModeCommand(huaYingCurrentMode));
                }
                if (huaYingCurrentMode == 2 && huaYingGameEntity.GetComponent<ActorController>().IsActive)
                {
                    commands.Add(new ActorActivateCommand((int) PlayerActorId.HuaYing, 1));
                    ActorMovementController huaYingMovementController = huaYingGameEntity.GetComponent<ActorMovementController>();
                    commands.Add(new ActorSetNavLayerCommand((int)PlayerActorId.HuaYing,
                        huaYingMovementController.GetCurrentLayerIndex()));
                    Vector3 position = huaYingMovementController.GetWorldPosition();
                    GameBoxVector3 gameBoxPosition = position.ToGameBoxPosition();
                    commands.Add(new ActorSetWorldPositionCommand((int)PlayerActorId.HuaYing, position.X, position.Z));
                    commands.Add(new ActorSetYPositionCommand((int)PlayerActorId.HuaYing, gameBoxPosition.Y));
                    commands.Add(new ActorSetFacingCommand((int)PlayerActorId.HuaYing,
                        (int)huaYingGameEntity.Transform.EulerAngles.Y));
                }
            }
            var angles = _cameraManager.GetCameraTransform().EulerAngles;
            return _game.CaptureSave(movement.GetWorldPosition(), movement.GetCurrentLayerIndex(),
                (int)movement.GameEntity.Transform.EulerAngles.Y, saveLevel == SaveLevel.Minimal,
                _audioManager.GetCurrentScriptMusic(), _postProcessManager.GetCurrentAppliedEffectMode(),
                new CameraSetInitialStateOnNextSceneLoadCommand(angles.X, angles.Y, angles.Z,
                    _cameraManager.GetCurrentAppliedDefaultTransformOption()), commands);
        }

        // Save npc actor activation state changed by the script
        // + actor position changed by the script
        // + actor rotation changed by the script
        // + actor layer changed by the script
        // + actor script id changed by the script
        private static void SaveNpcActorState(List<ICommand> commands,
            int actorId,
            ActorController actorController)
        {
            var actor = actorController.GetActor();
            // Save activation state if changed by the script
            if (!actorController.IsActive && actor.Info.InitActive == 1)
            {
                commands.Add(new ActorActivateCommand(actorId, 0));
                return;
            }

            if (!actorController.IsActive) return; // Skip inactive actor


            if (actor.Info.InitActive == 0)
            {
                commands.Add(new ActorActivateCommand(actorId, 1));
            }

            ActorMovementController actorMovementController = actorController.Movement;

            // Save position and rotation if not in initial state
            // Only save position and rotation if the actor behavior is None or Hold
            if (actor.Info.InitBehaviour is ActorBehaviourType.None or ActorBehaviourType.Hold)
            {
                if (actorMovementController.GetCurrentLayerIndex() != actor.Info.LayerIndex)
                {
                    commands.Add(new ActorSetNavLayerCommand(actorId,
                        actorMovementController.GetCurrentLayerIndex()));
                }

                Vector3 currentPosition = actorController.Transform.Position;
                GameBoxVector3 currentGameBoxPosition = currentPosition.ToGameBoxPosition();

                if (MathF.Abs(currentGameBoxPosition.X - actor.Info.GameBoxXPosition) > 0.01f ||
                    MathF.Abs(currentGameBoxPosition.Z - actor.Info.GameBoxZPosition) > 0.01f)
                {
                    commands.Add(new ActorSetWorldPositionCommand(actorId,
                        currentPosition.X, currentPosition.Z));
                }

                if (MathF.Abs(currentGameBoxPosition.Y - actor.Info.GameBoxYPosition) > 0.01f)
                {
                    commands.Add(new ActorSetYPositionCommand(actorId,
                        currentGameBoxPosition.Y));
                }

                if (Quaternion.Euler(0, -actor.Info.FacingDirection, 0) !=
                    actorController.Transform.Rotation)
                {
                    commands.Add(new ActorSetFacingCommand(actorId,
                        (int) actorController.Transform.EulerAngles.Y));
                }
            }

            // Save script id if changed by the script
            if (actor.IsScriptIdChanged())
            {
                commands.Add(new ActorSetScriptCommand(actorId,
                    (int)actor.GetScriptId()));
            }
        }

        public void Execute(GameStateChangedNotification command)
        {
            if (!IsAutoSaveEnabled || IsRestoring) return;

            // Auto save game state in auto-save slot when entering gameplay state
            // and no script is running
            if (command.NewState == GameState.Gameplay && _game.CanSave &&
                GameClock.RealSeconds - _lastAutoSaveTime > AUTO_SAVE_MIN_DURATION)
            {
                IList<ICommand> gameStateCommands = ConvertCurrentGameStateToCommands(SaveLevel.Full);

                if (SaveGameStateToSlot(AutoSaveSlotIndex, gameStateCommands))
                {
                    _lastAutoSaveTime = GameClock.RealSeconds;
                    EngineLogger.LogWarning($"Game state auto-saved to slot {AutoSaveSlotIndex}");
                }
            }
        }

        public void Execute(GameSwitchToMainMenuCommand command)
        {
            IsAutoSaveEnabled = false;
        }
    }
}
