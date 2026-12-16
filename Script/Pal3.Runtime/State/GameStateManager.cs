// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.State
{
    using System;
    using System.Collections.Generic;
    using Command;
    using Command.Extensions;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Utilities;
    using Runtime;
    using Script;

    public enum GameState
    {
        UI,
        Gameplay,
        Cutscene,
        VideoPlaying,
        Combat,
        Debug,
    }

    public sealed class GameStateManager : IDisposable,
        ICommandExecutor<PlayerEnableInputCommand>,
        ICommandExecutor<GameStateChangeRequest>,
        ICommandExecutor<DialogueRenderingStartedNotification>,
        ICommandExecutor<ScriptFinishedRunningNotification>,
        ICommandExecutor<ScriptFailedToRunNotification>,
        ICommandExecutor<GameSwitchToMainMenuCommand>,
        ICommandExecutor<ResetGameStateCommand>
    {
        private GameState _previousState;
        private GameState _currentState;
        private readonly Pal3Session _session;
        private readonly Action<ICommand> _execute;
        private readonly ScriptManager _scriptManager;
        private readonly HashSet<Guid> _gamePlayStateLockers = new ();

        internal GameStateManager(Pal3Session session, ScriptManager scriptManager, Action<ICommand> execute)
        {
            _session = session;
            _execute = execute;
            _scriptManager = Requires.IsNotNull(scriptManager, nameof(scriptManager));
            _previousState = GameState.UI; // Initial state
            _currentState = GameState.UI; // Initial state
            _session.Executors.Register(this);
        }

        public void Dispose()
        {
            _session.Executors.UnRegister(this);
        }

        public GameState GetCurrentState()
        {
            return _currentState;
        }

        /// <summary>
        /// Add a locker to prevent the game from entering GamePlay state.
        /// </summary>
        public void AddGamePlayStateLocker(Guid lockerId)
        {
            _gamePlayStateLockers.Add(lockerId);
        }

        public void RemoveGamePlayStateLocker(Guid lockerId)
        {
            _gamePlayStateLockers.Remove(lockerId);
        }

        public bool TryGoToState(GameState newState)
        {
            if (_currentState == newState) return true;

            if (newState == GameState.Gameplay)
            {
                if (_gamePlayStateLockers.Count > 0 ||
                    _scriptManager.GetNumberOfRunningScripts() > 0)
                {
                    // Do not allow to switch to Gameplay state if there are running scripts
                    // or there are GamePlay state lockers.
                    return false;
                }
            }


            _previousState = _currentState;
            _currentState = newState;

            _execute(new GameStateChangedNotification(_previousState, _currentState));

            return true;
        }

        public void GoToPreviousState()
        {
            TryGoToState(_previousState);
        }

        public void Execute(PlayerEnableInputCommand command)
        {
            if (command.Enable == 0)
            {
                TryGoToState(GameState.Cutscene);
            }
            else if (command.Enable == 1)
            {
                TryGoToState(GameState.Gameplay);
            }
        }

        public void Execute(GameStateChangeRequest request)
        {
            TryGoToState(request.NewState);
        }

        public void Execute(DialogueRenderingStartedNotification command)
        {
            TryGoToState(GameState.Cutscene);
        }

        public void Execute(ScriptFinishedRunningNotification notification)
        {
            TryGoToState(GameState.Gameplay);
        }

        public void Execute(ScriptFailedToRunNotification notification)
        {
            TryGoToState(GameState.Gameplay);
        }

        public void Execute(GameSwitchToMainMenuCommand command)
        {
            _execute(new ResetGameStateCommand());
        }

        public void Execute(ResetGameStateCommand command)
        {
            _gamePlayStateLockers.Clear();
        }
    }
}
