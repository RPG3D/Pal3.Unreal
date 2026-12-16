// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Command.Extensions
{
    using Core.Command;
    using Core.DataReader.Scn;
    using Engine.Core.Abstraction;
    using System.Text.Json.Serialization;

    public sealed class CombatActorCollideWithPlayerActorNotification(int combatActorId, int playerActorId) : ICommand
    {
        public int CombatActorId { get; } = combatActorId;
        public int PlayerActorId { get; } = playerActorId;
    }

    public sealed class PlayerActorTilePositionUpdatedNotification(
        int tileXPosition,
        int tileYPosition,
        int layerIndex,
        bool movedByScript) : ICommand
    {
        public int TileXPosition { get; } = tileXPosition;
        public int TileYPosition { get; } = tileYPosition;
        public int LayerIndex { get; } = layerIndex;
        public bool MovedByScript { get; } = movedByScript;
    }

    public sealed class SceneLeavingCurrentSceneNotification : ICommand { }

    public sealed class ScenePostLoadingNotification(ScnSceneInfo sceneInfo, uint sceneScriptId) : ICommand
    {
        public ScnSceneInfo NewSceneInfo { get; } = sceneInfo;
        public uint SceneScriptId { get; } = sceneScriptId;
    }

    [AvailableInConsole]
    public sealed class SwitchPlayerActorRequest : ICommand { }

    [AvailableInConsole]
    public sealed class ToggleWorldMapRequest : ICommand { }

    public sealed class AttachSfxToGameEntityRequest(
        GameEntity parent,
        string sfxName,
        string audioSourceName,
        int loopCount,
        float volume,
        float startDelayInSeconds,
        float interval) : ICommand
    {
        [JsonIgnore] public GameEntity Parent { get; } = parent;
        public string SfxName { get; } = sfxName;
        public string AudioSourceName { get; } = audioSourceName;
        public int LoopCount { get; } = loopCount;
        public float Volume { get; } = volume;
        public float StartDelayInSeconds { get; } = startDelayInSeconds;
        public float Interval { get; } = interval;
    }

    public sealed class StopSfxPlayingAtGameEntityRequest(
        GameEntity parent,
        string audioSourceName,
        bool disposeSource) : ICommand
    {
        [JsonIgnore] public GameEntity Parent { get; } = parent;
        public string AudioSourceName { get; } = audioSourceName;
        public bool DisposeSource { get; } = disposeSource;
    }
}
