// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.State
{
    using System;
    using System.Collections.Generic;
    using Command.Extensions;
    using Core.Command;
    using Core.DataReader.Scn;
    using Core.Primitives;

    public sealed class SceneObjectStateOverride
    {
        // In-game state overrides
        public bool? IsActivated { get; set; }

        // ScnObjectInfo overrides
        public byte? SwitchState { get; set; }
        public byte? TimesCount { get; set; }
        public byte? LayerIndex { get; set; }
        public GameBoxVector3? GameBoxPosition { get; set; }
        public float? GameBoxYRotation { get; set; }

        // Special object states
        public int? BidirectionalPushableObjectState { get; set; }
        public int? ThreePhaseSwitchPreviousState { get; set; }
        public int? ThreePhaseSwitchCurrentState { get; set; }

        public ScnObjectInfo ApplyOverrides(ScnObjectInfo objectInfo)
        {
            if (SwitchState.HasValue) objectInfo.SwitchState = SwitchState.Value;
            if (TimesCount.HasValue) objectInfo.Times = TimesCount.Value;
            if (LayerIndex.HasValue) objectInfo.LayerIndex = LayerIndex.Value;
            if (GameBoxPosition.HasValue) objectInfo.GameBoxPosition = GameBoxPosition.Value;
            if (GameBoxYRotation.HasValue) objectInfo.GameBoxYRotation = GameBoxYRotation.Value;
            return objectInfo;
        }

        public IEnumerable<ICommand> ToCommands((string cityName, string sceneName, int objectId) info, Core.Pal3Profile profile)
        {
            if (IsActivated.HasValue)
            {
                yield return new SceneSaveGlobalObjectActivationStateCommand(
                    info.cityName, info.sceneName, info.objectId, IsActivated.Value);
            }
            if (SwitchState.HasValue)
            {
                yield return new SceneSaveGlobalObjectSwitchStateCommand(
                    info.cityName, info.sceneName, info.objectId, SwitchState.Value);
            }
            if (TimesCount.HasValue)
            {
                yield return new SceneSaveGlobalObjectTimesCountCommand(
                    info.cityName, info.sceneName, info.objectId, TimesCount.Value);
            }
            if (LayerIndex.HasValue)
            {
                yield return new SceneSaveGlobalObjectLayerIndexCommand(
                    info.cityName, info.sceneName, info.objectId, LayerIndex.Value);
            }
            if (GameBoxPosition.HasValue)
            {
                yield return new SceneSaveGlobalObjectPositionCommand(
                    info.cityName, info.sceneName, info.objectId,
                    GameBoxPosition.Value.X, GameBoxPosition.Value.Y, GameBoxPosition.Value.Z);
            }
            if (GameBoxYRotation.HasValue)
            {
                yield return new SceneSaveGlobalObjectYRotationCommand(
                    info.cityName, info.sceneName, info.objectId, GameBoxYRotation.Value);
            }
            if (!profile.IsPal3A)
            {
                if (BidirectionalPushableObjectState.HasValue)
                {
                    yield return new SceneSaveGlobalBidirectionalPushableObjectStateCommand(
                        info.cityName, info.sceneName, info.objectId, BidirectionalPushableObjectState.Value);
                }
            }
            else
            {
                if (ThreePhaseSwitchPreviousState.HasValue && ThreePhaseSwitchCurrentState.HasValue)
                {
                    yield return new SceneSaveGlobalThreePhaseSwitchStateCommand(
                        info.cityName, info.sceneName, info.objectId,
                        ThreePhaseSwitchPreviousState.Value, ThreePhaseSwitchCurrentState.Value);
                }
            }
        }
    }

    public sealed class SceneStateManager :
        ICommandExecutor<SceneSaveGlobalObjectActivationStateCommand>,
        ICommandExecutor<SceneSaveGlobalObjectSwitchStateCommand>,
        ICommandExecutor<SceneSaveGlobalObjectTimesCountCommand>,
        ICommandExecutor<SceneSaveGlobalObjectLayerIndexCommand>,
        ICommandExecutor<SceneSaveGlobalObjectPositionCommand>,
        ICommandExecutor<SceneSaveGlobalObjectYRotationCommand>,
        ICommandExecutor<SceneSaveGlobalBidirectionalPushableObjectStateCommand>,
        ICommandExecutor<SceneSaveGlobalThreePhaseSwitchStateCommand>,
        ICommandExecutor<ResetGameStateCommand>
    {
        private readonly Dictionary<(string cityName, string sceneName, int objectId), SceneObjectStateOverride>
            _sceneObjectStateOverrides = new ();

        internal IEnumerable<ICommand> SaveCommands(Core.Pal3Profile profile)
        {
            foreach (var (key, state) in _sceneObjectStateOverrides)
                foreach (var command in state.ToCommands(key, profile))
                    yield return command;
        }

        public bool TryGetSceneObjectStateOverride(string cityName,
            string sceneName,
            int objectId,
            out SceneObjectStateOverride stateOverride)
        {
            return _sceneObjectStateOverrides.TryGetValue(Key(cityName, sceneName, objectId), out stateOverride!);
        }

        private static (string, string, int) Key(string city, string scene, int id)
            => (city.ToLowerInvariant(), scene.ToLowerInvariant(), id);

        private SceneObjectStateOverride GetOrCreate(string city, string scene, int id)
        {
            var key = Key(city, scene, id);
            if (!_sceneObjectStateOverrides.TryGetValue(key, out var state))
                _sceneObjectStateOverrides.Add(key, state = new());
            return state;
        }

        public void Execute(SceneSaveGlobalObjectActivationStateCommand command)
        {
            var state = GetOrCreate(command.CityName, command.SceneName, command.ObjectId);
            state.IsActivated = command.IsActivated;
        }

        public void Execute(SceneSaveGlobalObjectSwitchStateCommand command)
        {
            var state = GetOrCreate(command.CityName, command.SceneName, command.ObjectId);
            state.SwitchState = command.SwitchState;
        }

        public void Execute(SceneSaveGlobalObjectTimesCountCommand command)
        {
            var state = GetOrCreate(command.CityName, command.SceneName, command.ObjectId);
            state.TimesCount = command.TimesCount;
        }

        public void Execute(SceneSaveGlobalObjectLayerIndexCommand command)
        {
            var state = GetOrCreate(command.CityName, command.SceneName, command.ObjectId);
            state.LayerIndex = command.LayerIndex;
        }

        public void Execute(SceneSaveGlobalObjectPositionCommand command)
        {
            var state = GetOrCreate(command.CityName, command.SceneName, command.ObjectId);
            state.GameBoxPosition =
                new GameBoxVector3(command.GameBoxXPosition, command.GameBoxYPosition, command.GameBoxZPosition);
        }

        public void Execute(SceneSaveGlobalObjectYRotationCommand command)
        {
            var state = GetOrCreate(command.CityName, command.SceneName, command.ObjectId);
            state.GameBoxYRotation = command.GameBoxYRotation;
        }

        public void Execute(SceneSaveGlobalBidirectionalPushableObjectStateCommand command)
        {
            var state = GetOrCreate(command.CityName, command.SceneName, command.ObjectId);
            state.BidirectionalPushableObjectState = command.State;
        }
        public void Execute(SceneSaveGlobalThreePhaseSwitchStateCommand command)
        {
            var state = GetOrCreate(command.CityName, command.SceneName, command.ObjectId);
            state.ThreePhaseSwitchPreviousState = command.PreviousState;
            state.ThreePhaseSwitchCurrentState = command.CurrentState;
        }

        public void Execute(ResetGameStateCommand command)
        {
            _sceneObjectStateOverrides.Clear();
        }
    }
}
