// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.GameSystems.Combat.Actor
{
    using Core.Contract.Constants;
    using Core.Contract.Enums;
    using Core.DataReader.Gdb;
    using Data;
    using Game.Actor;
    using System;
    using Combat;
    using Controllers;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Game.Actor.Controllers;
    using Color = Core.Primitives.Color;

    public sealed class CombatActor : ActorBase
    {
        public CombatActorInfo Info { get; }

        public CombatActor(GameResourceProvider resourceProvider, Runtime.Pal3StoryController story, CombatActorInfo actorInfo) :
            base(resourceProvider, story, (int)actorInfo.Id,
                actorInfo.Type == CombatActorType.MainActor ? actorInfo.Id.ToString() : actorInfo.ModelId)
        {
            Info = actorInfo;
        }

        public string GetPreAttackAction()
        {
            return Info.Type == CombatActorType.MainActor ?
                ActivePal3.Profile.Actors.ActionToNameMap[ActorActionType.PreAttack] :
                ActivePal3.Profile.Actors.ActionToNameMap[ActorActionType.NpcStand1];
        }

        public string GetAttackAction()
        {
            return Info.Type == CombatActorType.MainActor ?
                ActivePal3.Profile.Actors.ActionToNameMap[ActorActionType.Attack1] :
                ActivePal3.Profile.Actors.ActionToNameMap[ActorActionType.NpcAttack];
        }

        public string GetMovementAction()
        {
            return Info.Type == CombatActorType.MainActor ?
                ActivePal3.Profile.Actors.ActionToNameMap[ActorActionType.AttackMove] :
                ActivePal3.Profile.Actors.ActionToNameMap[ActorActionType.NpcRun];
        }

        public float GetMovementSpeed()
        {
            return 12f;
        }
    }

    public static class CombatActorFactory
    {
        public static GameEntity CreateCombatActorGameEntity(GameResourceProvider resourceProvider,
            CombatActor actor,
            ElementPosition elementPosition,
            bool isDropShadowEnabled)
        {
            GameEntity actorGameEntity = GameEntityFactory.Create($"CombatActor_{actor.Id}_{actor.Name}");

            // Attach CombatActorInfo to the GameEntity for better debuggability
            ActorActionController actionController;
            switch (actor.AnimationType)
            {
                case ActorAnimationType.Vertex:
                {
                    VertexAnimationActorActionController vertexActionController =
                        actorGameEntity.Attach(new VertexAnimationActorActionController());
                    vertexActionController.Init(resourceProvider,
                        actor,
                        hasColliderAndRigidBody: false, // combat actor has no collider and rigidbody
                        isDropShadowEnabled,
                        autoStand: true, // combat actor always auto stand
                        canPerformHoldAnimation: false); // combat actor can't perform hold animation
                    actionController = vertexActionController;
                    break;
                }
                case ActorAnimationType.Skeletal:
                default:
                    throw new NotSupportedException($"Unsupported actor animation type: {actor.AnimationType}");
            }

            CombatActorController actorController = actorGameEntity.Attach(new CombatActorController());
            actorController.Init(actor, actionController, elementPosition);
            actorController.IsActive = true; // combat actor is always active

            return actorGameEntity;
        }
    }
}
