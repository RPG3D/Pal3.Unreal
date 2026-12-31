// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------


namespace Pal3.Game.GameSystems.Task
{
    using System;
    using System.Collections.Generic;
    using Command.Extensions;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Constants;
    using State;
    using Task = Core.DataReader.Txt.Task;

    public sealed class TaskManager :
        ICommandExecutor<TaskOpenCommand>,
        ICommandExecutor<TaskCompleteCommand>,
        ICommandExecutor<GameStateChangedNotification>,
        ICommandExecutor<ResetGameStateCommand>
    {
        private readonly Dictionary<string, Task> _tasks = new();

        private readonly List<string> _openedTasks = new();
        private readonly HashSet<string> _completedTasks = new ();

        // The last opened main task owns the HUD. HashSet iteration order changes when
        // a completed slot is reused. Keep the order in the existing v1 command stream.
        private string? _mainTaskId;
        public string CurrentMainTaskDescription => _mainTaskId != null ? _tasks[_mainTaskId].Description : string.Empty;
        public bool IsTaskInfoEnabled { get; private set; }

        internal TaskManager(Core.DataReader.Txt.TaskDefinitionFile definitions)
        {
            foreach (var task in definitions.Tasks) _tasks[task.Id] = task;
        }

        // Keep unknown IDs in saves even when an edition's text file lacks a definition.
        public IEnumerable<ICommand> SaveCommands()
        {
            foreach (string id in _openedTasks) yield return new TaskOpenCommand(id);
            foreach (string id in _completedTasks) yield return new TaskCompleteCommand(id);
        }

        public void Execute(TaskOpenCommand command)
        {
            // Special handling for completing the initial task
            if (command.TaskId.Equals(TaskConstants.SecondTaskId, StringComparison.Ordinal))
            {
                Execute(new TaskCompleteCommand(TaskConstants.InitTaskId));
            }

            _completedTasks.Remove(command.TaskId);
            _openedTasks.Remove(command.TaskId);
            _openedTasks.Add(command.TaskId);

            if (_tasks.TryGetValue(command.TaskId, out Task task) && task.IsMainTask)
            {
                _mainTaskId = task.Id;
            }
        }

        public void Execute(TaskCompleteCommand command)
        {
            _openedTasks.Remove(command.TaskId);
            _completedTasks.Add(command.TaskId);
            if (_mainTaskId == command.TaskId)
                _mainTaskId = _openedTasks.FindLast(id => _tasks.TryGetValue(id, out var task) && task.IsMainTask);
        }

        public void Execute(GameStateChangedNotification command)
        {
            IsTaskInfoEnabled = command.NewState == GameState.Gameplay;
        }

        public void Execute(ResetGameStateCommand command)
        {
            _openedTasks.Clear();
            _completedTasks.Clear();
            _mainTaskId = null;
        }
    }
}
