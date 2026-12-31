// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Script
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Command;
    using Command.Extensions;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Constants;
    using Core.DataReader.Sce;
    using Waiter;

    public sealed class ScriptManager : IDisposable,
        ICommandExecutor<ScriptExecuteCommand>,
        ICommandExecutor<ResetGameStateCommand>
    {
        private readonly Runtime.Pal3StoryController _story;
        private IPal3ScriptHost Host => _story.Host;
        private readonly SceFile _systemSceFile;
        private readonly SceFile _worldMapSceFile;
        private SceFile? _currentSceFile;

        private readonly Queue<PalScriptRunner> _pendingScripts = new ();
        private readonly List<PalScriptRunner> _runningScripts = new ();
        private readonly List<PalScriptRunner> _finishedScripts = new ();

        private sealed record LoadTicket(PalScriptRunner Runner, WaitUntilCanceled Waiter, Task<Exception?> Result);
        private LoadTicket? _load;
        internal bool WaitingForScene => _load != null;

        internal ScriptManager(Runtime.Pal3StoryController story, SceFile systemScripts, SceFile worldMapScripts)
        {
            _story = story;
            _systemSceFile = systemScripts;
            _worldMapSceFile = worldMapScripts;
            story.Session.Executors.Register(this);
        }

        public void Dispose()
        {
            _story.Session.Executors.UnRegister(this);
            Clear();
        }

        private void Clear()
        {
            _load = null;
            _currentSceFile = null;
            foreach (var pending in _pendingScripts) Release(pending);
            _pendingScripts.Clear();
            foreach (var running in _runningScripts) Release(running);
            _runningScripts.Clear();
            _finishedScripts.Clear();
        }

        private void Release(PalScriptRunner runner)
        {
            runner.OnCommandExecutionRequested -= OnCommandExecutionRequested;
            runner.Dispose();
        }

        public int GetNumberOfRunningScripts()
        {
            return _pendingScripts.Count + _runningScripts.Count(script => !script.IsDisposed);
        }

        public sealed record ScriptStatus(uint Id, string Type, string Description, bool Pending,
            string? LastCommand, long? LastCommandOffset, string? Waiter);

        public ScriptStatus[] GetScriptStatus()
        {
            return _pendingScripts.Where(script => !script.IsDisposed).Select(script => Describe(script, true))
                .Concat(_runningScripts.Where(script => !script.IsDisposed).Select(script => Describe(script, false)))
                .ToArray();

            static ScriptStatus Describe(PalScriptRunner script, bool pending) =>
                new(script.ScriptId, script.ScriptType.ToString(), script.ScriptDescription, pending,
                    script.LastCommand, script.LastCommandOffset, script.CurrentWaiter);
        }

        public bool AddScript(uint scriptId, bool isWorldMapScript = false)
        {
            if (scriptId == ScriptConstants.InvalidScriptId) return false;

            if (IsScriptScheduled(scriptId))
            {
                Host.ReportScriptError($"Script is already running: {scriptId}");
                return false;
            }

            var scriptType = isWorldMapScript ? PalScriptType.WorldMap : GetScriptType(scriptId);
            var sceFile = scriptType switch
            {
                PalScriptType.WorldMap => _worldMapSceFile,
                PalScriptType.System => _systemSceFile,
                _ => _currentSceFile
            };
            if (sceFile == null || !sceFile.ScriptBlocks.ContainsKey(scriptId))
            {
                Host.ReportScriptError($"Missing {scriptType} script: {scriptId}");
                return false;
            }
            var scriptRunner = PalScriptRunner.Create(sceFile, scriptType, scriptId, _story);
            scriptRunner.OnCommandExecutionRequested += OnCommandExecutionRequested;
            _pendingScripts.Enqueue(scriptRunner);
            return true;
        }

        public static PalScriptType GetScriptType(uint scriptId) =>
            scriptId < ScriptConstants.SystemScriptIdMax ? PalScriptType.System : PalScriptType.Scene;

        /// <summary>
        /// Whether the script is pending or currently running. Callers that need to
        /// wait for a script's completion notification use this to detect the case
        /// where it already finished (the notification is not replayed).
        /// </summary>
        public bool IsScriptScheduled(uint scriptId) =>
            _pendingScripts.Any(script => script.ScriptId == scriptId) ||
            _runningScripts.Any(script => script.ScriptId == scriptId && !script.IsDisposed);

        private void OnCommandExecutionRequested(object? sender, ICommand command)
        {
            _story.Execute(command);
            if (sender is not PalScriptRunner runner || runner.IsDisposed) return;
            var result = _story.WatchScene();
            // A host may reset the story from inside a load request.
            if (result == null || runner.IsDisposed) return;
            var waiter = new WaitUntilCanceled();
            _load = new(runner, waiter, result);
            runner.WaitForSceneLoad(waiter);
        }

        internal void Update(float deltaTime)
        {
            if (_load is { } load)
            {
                if (!load.Result.IsCompleted) return;
                _load = null;
                if (load.Result.Result is { } failure)
                {
                    var runner = load.Runner;
                    _runningScripts.Remove(runner);
                    Release(runner);
                    Host.ReportScriptError(failure.Message);
                    _story.Execute(new ScriptFailedToRunNotification(runner.ScriptId, runner.ScriptType));
                    return;
                }
                load.Waiter.CancelWait();
            }

            while (_pendingScripts.TryDequeue(out var pending)) _runningScripts.Insert(0, pending);
            // A command can reset the story during a tick. Clear() invalidates current runners.
            for (int i = 0; i < _runningScripts.Count; i++)
            {
                var script = _runningScripts[i];
                if (!script.Update(deltaTime) && !script.IsDisposed) _finishedScripts.Add(script);
                if (_load != null) break;
            }
            for (int i = 0; i < _finishedScripts.Count; i++)
            {
                var script = _finishedScripts[i];
                _runningScripts.Remove(script);
                Release(script);
                _story.Execute(new ScriptFinishedRunningNotification(script.ScriptId, script.ScriptType));
            }
            _finishedScripts.Clear();
        }

        public bool TryAddSceneScript(SceFile sceFile, string sceneScriptDescription, out uint sceneScriptId)
        {
            sceneScriptId = ScriptConstants.InvalidScriptId;

            _currentSceFile = sceFile;

            foreach (KeyValuePair<uint, SceScriptBlock> scriptBlock in _currentSceFile.ScriptBlocks
                         .Where(scriptBlock =>
                             string.Equals(scriptBlock.Value.Description,
                                 sceneScriptDescription,
                                 StringComparison.OrdinalIgnoreCase)))
            {
                sceneScriptId = scriptBlock.Key;
                AddScript(sceneScriptId);
                return true;
            }

            return false;
        }

        public void Execute(ScriptExecuteCommand command)
        {
            uint scriptId = (uint)command.ScriptId;
            // A caller waiting on an existing run should receive that run's outcome.
            if (!IsScriptScheduled(scriptId) && !AddScript(scriptId))
            {
                _story.Execute(new ScriptFailedToRunNotification(scriptId, GetScriptType(scriptId)));
            }
        }

        public void Execute(ResetGameStateCommand command) => Clear();
    }
}
