// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Command.Extensions
{
    using Core.Command;
    using State;
    using Core.DataReader.Scn;
    using Script;
    using Script.Waiter;

    public sealed class GameStateChangedNotification(GameState previousState, GameState newState) : ICommand
    {
        public GameState PreviousState { get; } = previousState;
        public GameState NewState { get; } = newState;
    }

    public sealed class GameStateChangeRequest(GameState newState) : ICommand
    {
        public GameState NewState { get; } = newState;
    }

    [AvailableInConsole]
    public sealed class ResetGameStateCommand : ICommand { }

    public sealed class DialogueRenderingStartedNotification : ICommand { }

    public sealed class ScenePreLoadingNotification(ScnSceneInfo sceneInfo) : ICommand
    {
        public ScnSceneInfo NewSceneInfo { get; } = sceneInfo;
    }

    public sealed class ScenePostLoadingNotification(ScnSceneInfo sceneInfo, uint sceneScriptId) : ICommand
    {
        public ScnSceneInfo NewSceneInfo { get; } = sceneInfo;
        public uint SceneScriptId { get; } = sceneScriptId;
    }

    public sealed class SceneLeavingCurrentSceneNotification : ICommand { }

    [AvailableInConsole]
    public sealed class ToggleWorldMapRequest : ICommand { }

    public sealed class ThreePhaseSwitchStateChangedNotification(
        int objectId,
        int previousState,
        int currentState,
        bool isBridgeMovingAlongYAxis) : ICommand
    {
        public int ObjectId { get; } = objectId;
        public int PreviousState { get; } = previousState;
        public int CurrentState { get; } = currentState;
        public bool IsBridgeMovingAlongYAxis { get; } = isBridgeMovingAlongYAxis;
    }

    public sealed class ScriptFailedToRunNotification(uint scriptId, PalScriptType scriptType) : ICommand
    {
        public uint ScriptId { get; } = scriptId;
        public PalScriptType ScriptType { get; } = scriptType;
    }

    public sealed class ScriptFinishedRunningNotification(uint scriptId, PalScriptType scriptType) : ICommand
    {
        public uint ScriptId { get; } = scriptId;
        public PalScriptType ScriptType { get; } = scriptType;
    }

    public sealed class ScriptRunnerAddWaiterRequest(IScriptRunnerWaiter waiter) : ICommand
    {
        public IScriptRunnerWaiter Waiter { get; } = waiter;
    }
}
