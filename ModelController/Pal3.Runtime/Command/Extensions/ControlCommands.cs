// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Command.Extensions
{
    using Core.Command;

    [AvailableInConsole]
    public sealed class ActorSetFacingCommand(int actorId, int degrees) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
        public int Degrees { get; } = degrees;
    }

    [AvailableInConsole]
    public sealed class ActorSetWorldPositionCommand(int actorId, float xPosition, float zPosition) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
        public float XPosition { get; } = xPosition;
        public float ZPosition { get; } = zPosition;
    }

    [AvailableInConsole]
    public sealed class PlayerActorLookAtSceneObjectCommand(int sceneObjectId) : ICommand
    {
        public int SceneObjectId { get; } = sceneObjectId;
    }

    [AvailableInConsole]
    public sealed class PlayerInteractionRequest : ICommand { }

    [AvailableInConsole]
    public sealed class CameraSetFieldOfViewCommand(float fieldOfView) : ICommand
    {
        public float FieldOfView { get; } = fieldOfView;
    }

    [AvailableInConsole]
    public sealed class CameraSetInitialStateOnNextSceneLoadCommand(
        float xEulerAngle,
        float yEulerAngle,
        float zEulerAngle,
        int initTransformOption) : ICommand
    {
        public float XEulerAngle { get; } = xEulerAngle;
        public float YEulerAngle { get; } = yEulerAngle;
        public float ZEulerAngle { get; } = zEulerAngle;
        public int InitTransformOption { get; } = initTransformOption;
    }
}
