// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.GameSystems.WorldMap
{
    using System;
    using Command;
    using Command.Extensions;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Constants;
    using Core.Contract.Enums;
    using Core.Utilities;
    using Runtime;
    using Script;
    using Scene;
    using State;

    public sealed class WorldMapManager : IDisposable,
        ICommandExecutor<ResetGameStateCommand>,
        ICommandExecutor<GameSwitchRenderingStateCommand>,
        ICommandExecutor<GameSwitchToMainMenuCommand>,
        ICommandExecutor<ToggleWorldMapRequest>
    {
        private readonly Pal3Input _playerInputActions;
        private readonly SceneManager _sceneManager;
        private bool _isVisible;

        private readonly Guid _stateLockerGuid = Guid.NewGuid();

        private readonly Pal3StoryController _game;

        public WorldMapManager(Pal3StoryController game, SceneManager sceneManager, Pal3Input input)
        {
            _game = game;
            _sceneManager = Requires.IsNotNull(sceneManager, nameof(sceneManager));
            _playerInputActions = input;

            _playerInputActions.ToggleWorldMap += ToggleWorldMap;

            ActivePal3.Session.Executors.Register(this);
        }

        public void Dispose()
        {
            Hide();
            ActivePal3.Session.Executors.UnRegister(this);
            _playerInputActions.ToggleWorldMap -= ToggleWorldMap;
        }

        public bool IsVisible()
        {
            return _isVisible;
        }

        private void ToggleWorldMap()
        {
            if (_sceneManager.GetCurrentScene() == null) return;

            if (_isVisible)
            {
                Close();
            }
            else if (_game.State.GetCurrentState() == GameState.Gameplay)
            {
                // Only enable world map toggling in non-maze scenes.
                if (_sceneManager.GetCurrentScene().GetSceneInfo().SceneType != SceneType.Maze)
                {
                    Show();
                }
            }
        }

        private void Show()
        {
            if (_isVisible) return;
            if (!_game.HasWorldMapRegions)
            {
                _game.Execute(new UIDisplayNoteCommand("大地图尚未开启"));
                return;
            }

            _game.State.TryGoToState(GameState.UI);
            // Keep UI active when the exit script finishes and requests Gameplay.
            _game.State.AddGamePlayStateLocker(_stateLockerGuid);
            _isVisible = true;
            _game.Execute(new ActorStopActionAndStandCommand(ActorConstants.PlayerActorVirtualID));
        }

        public bool CanTravelTo(int region) => _game.CanTravelTo(region);

        public bool TryTravel(int region)
        {
            if (!_isVisible || !CanTravelTo(region) || !_game.Scripts.AddScript((uint)(100 + region), true))
                return false;

            _game.Execute(new StopScriptMusicCommand());
            Close();
            return true;
        }

        public void Close()
        {
            if (!_isVisible) return;
            Hide();
            _game.State.TryGoToState(GameState.Gameplay);
        }

        private void Hide()
        {
            if (!_isVisible) return;
            _isVisible = false;
            _game.State.RemoveGamePlayStateLocker(_stateLockerGuid);
        }

        public void Execute(ResetGameStateCommand command)
        {
            Hide();
        }

        public void Execute(GameSwitchRenderingStateCommand command)
        {
            if ((RenderingState)command.State == RenderingState.WorldMap)
            {
                Show();
            }
        }

        public void Execute(ToggleWorldMapRequest command)
        {
            ToggleWorldMap();
        }

        public void Execute(GameSwitchToMainMenuCommand command)
        {
            Hide();
        }
    }
}
