// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Command.Extensions
{
    using Core.Command;

    [Core.EditionOnly(Core.Pal3Edition.Original)]
    [AvailableInConsole]
    public sealed class SceneSaveGlobalBidirectionalPushableObjectStateCommand(
        string cityName,
        string sceneName,
        int objectId,
        int state) : ICommand
    {
        public string CityName { get; } = cityName;
        public string SceneName { get; } = sceneName;
        public int ObjectId { get; } = objectId;
        public int State { get; } = state;
    }

    [AvailableInConsole]
    public sealed class SceneSaveGlobalObjectActivationStateCommand(
        string cityName,
        string sceneName,
        int objectId,
        bool isActivated) : ICommand
    {
        public string CityName { get; } = cityName;
        public string SceneName { get; } = sceneName;
        public int ObjectId { get; } = objectId;
        public bool IsActivated { get; } = isActivated;
    }

    [AvailableInConsole]
    public sealed class SceneSaveGlobalObjectLayerIndexCommand(
        string cityName,
        string sceneName,
        int objectId,
        byte layerIndex) : ICommand
    {
        public string CityName { get; } = cityName;
        public string SceneName { get; } = sceneName;
        public int ObjectId { get; } = objectId;
        public byte LayerIndex { get; } = layerIndex;
    }

    [AvailableInConsole]
    public sealed class SceneSaveGlobalObjectPositionCommand(
        string cityName,
        string sceneName,
        int objectId,
        float gameBoxXPosition,
        float gameBoxYPosition,
        float gameBoxZPosition) : ICommand
    {
        public string CityName { get; } = cityName;
        public string SceneName { get; } = sceneName;
        public int ObjectId { get; } = objectId;
        public float GameBoxXPosition { get; } = gameBoxXPosition;
        public float GameBoxYPosition { get; } = gameBoxYPosition;
        public float GameBoxZPosition { get; } = gameBoxZPosition;
    }

    [AvailableInConsole]
    public sealed class SceneSaveGlobalObjectSwitchStateCommand(
        string cityName,
        string sceneName,
        int objectId,
        byte switchState) : ICommand
    {
        public string CityName { get; } = cityName;
        public string SceneName { get; } = sceneName;
        public int ObjectId { get; } = objectId;
        public byte SwitchState { get; } = switchState;
    }

    [AvailableInConsole]
    public sealed class SceneSaveGlobalObjectTimesCountCommand(
        string cityName,
        string sceneName,
        int objectId,
        byte timesCount) : ICommand
    {
        public string CityName { get; } = cityName;
        public string SceneName { get; } = sceneName;
        public int ObjectId { get; } = objectId;
        public byte TimesCount { get; } = timesCount;
    }

    [AvailableInConsole]
    public sealed class SceneSaveGlobalObjectYRotationCommand(
        string cityName,
        string sceneName,
        int objectId,
        float gameBoxYRotation) : ICommand
    {
        public string CityName { get; } = cityName;
        public string SceneName { get; } = sceneName;
        public int ObjectId { get; } = objectId;
        public float GameBoxYRotation { get; } = gameBoxYRotation;
    }

    [Core.EditionOnly(Core.Pal3Edition.SideStory)]
    [AvailableInConsole]
    public sealed class SceneSaveGlobalThreePhaseSwitchStateCommand(
        string cityName,
        string sceneName,
        int objectId,
        int previousState,
        int currentState) : ICommand
    {
        public string CityName { get; } = cityName;
        public string SceneName { get; } = sceneName;
        public int ObjectId { get; } = objectId;
        public int PreviousState { get; } = previousState;
        public int CurrentState { get; } = currentState;
    }
}
