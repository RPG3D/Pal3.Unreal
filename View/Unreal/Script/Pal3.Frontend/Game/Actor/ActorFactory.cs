// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Actor
{
    using System;
    using System.Collections.Generic;
    using Controllers;
    using Core.Contract.Enums;
    using Data;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Scene;
    using Color = Core.Primitives.Color;
    using System.Linq;
    using Core.Contract.Constants;
    using Core.DataReader.Scn;
    using Core.Primitives;
    using Engine.Extensions;

    public static class ActorFactory
    {
        public static ActorController CreateActor(GameResourceProvider resourceProvider, GameScene scene,
            GameActor actor,
            Tilemap tilemap,
            bool isDropShadowEnabled,
            Color tintColor,
            float movementMaxYDifferential,
            float movementMaxYDifferentialCrossLayer,
            float movementMaxYDifferentialCrossPlatform,
            Func<int, int[], HashSet<TileCoord>> getAllActiveActorBlockingTilePositions)
        {
            GameEntity actorGameEntity = GameEntityFactory.Create($"Actor_{actor.Id}_{actor.Name}");

            // Attach ScnNpcInfo to the GameEntity for better debuggability
            bool hasColliderAndRigidBody = actor.HasColliderAndRigidBody();

            ActorActionController actionController;
            switch (actor.AnimationType)
            {
                case ActorAnimationType.Vertex:
                {
                    bool autoStand = actor.Info.InitBehaviour != ActorBehaviourType.Hold;
                    bool canPerformHoldAnimation = actor.Info is {InitBehaviour: ActorBehaviourType.Hold, LoopAction: 0};
                    VertexAnimationActorActionController vertexActionController =
                        actorGameEntity.Attach(new VertexAnimationActorActionController());
                    vertexActionController.Init(resourceProvider,
                        actor,
                        hasColliderAndRigidBody,
                        isDropShadowEnabled,
                        autoStand,
                        canPerformHoldAnimation,
                        tintColor);
                    actionController = vertexActionController;
                    break;
                }
                case ActorAnimationType.Skeletal:
                {
                    SkeletalAnimationActorActionController skeletalActionController =
                        actorGameEntity.Attach(new SkeletalAnimationActorActionController());
                    skeletalActionController.Init(resourceProvider,
                        actor,
                        hasColliderAndRigidBody,
                        isDropShadowEnabled,
                        tintColor);
                    actionController = skeletalActionController;
                    break;
                }
                default:
                    throw new NotSupportedException($"Unsupported actor animation type: {actor.AnimationType}");
            }

            ActorMovementController movementController = actorGameEntity.Attach(new ActorMovementController());
            movementController.Init(actor,
                tilemap,
                actionController,
                movementMaxYDifferential,
                movementMaxYDifferentialCrossLayer,
                movementMaxYDifferentialCrossPlatform,
                getAllActiveActorBlockingTilePositions);

            ActorController actorController = actorGameEntity.Attach(new ActorController());
            actorController.Init(actor, actionController, movementController);

            // Attach additional controller(s) to special actor
            if (!ActivePal3.IsPal3A)
            {
                switch ((PlayerActorId)actor.Id)
                {
                    case PlayerActorId.HuaYing:
                        actorGameEntity.Attach(new HuaYingController()).Init(actor, actorController, actionController, scene);
                        break;
                    case PlayerActorId.LongKui:
                        actorGameEntity.Attach(new LongKuiController()).Init(actor, actionController);
                        break;
                }
            }
            else
            {
                switch ((PlayerActorId)actor.Id)
                {
                    case PlayerActorId.TaoZi:
                        actorGameEntity.Attach(new FlyingActorController()).Init(actor, actorController, actionController);
                        break;
                }
            }

            return actorController;
        }
    }

    public static class NpcInfoFactory
    {
        // This is a position that is far away from the camera to prevent glitches.
        public static readonly Vector3 ActorInitPosition = new (77f, 77f, 77f); // Unity position

        public static IEnumerable<ScnNpcInfo> CreateAllPlayerActorNpcInfos()
        {
            return from actorId in ActivePal3.Profile.Actors.MainActorNameMap.Keys
                select CreateActorNpcInfo((byte) actorId, ActivePal3.Profile.Actors.MainActorNameMap[actorId], ActorType.MainActor);
        }

        public static IEnumerable<ScnNpcInfo> CreateAllFengYaSongNpcInfos()
        {
            return from actorId in (FengYaSongActorId[]) Enum.GetValues(typeof(FengYaSongActorId))
                select CreateActorNpcInfo((byte)actorId, ActivePal3.Profile.Actors.FengYaSongActorNameMap[actorId], ActorType.StoryNpc);
        }

        private static ScnNpcInfo CreateActorNpcInfo(byte actorId, string actorName, ActorType actorType)
        {
            GameBoxVector3 gameBoxInitPosition = ActorInitPosition.ToGameBoxPosition();

            return new ScnNpcInfo
            {
                Id = actorId,
                Name = actorName,
                Type = actorType,
                InitActive = 0,
                InitAction = ActivePal3.Profile.Actors.ActionToNameMap[ActorActionType.Stand],
                InitBehaviour = ActorBehaviourType.None,
                GameBoxXPosition = gameBoxInitPosition.X,
                GameBoxYPosition = gameBoxInitPosition.Y,
                GameBoxZPosition = gameBoxInitPosition.Z,
            };
        }
    }
}
