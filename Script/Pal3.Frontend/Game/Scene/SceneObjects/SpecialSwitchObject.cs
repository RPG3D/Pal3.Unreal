// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------


namespace Pal3.Game.Scene.SceneObjects
{
    using System;
    using System.Collections;
    using Actor.Controllers;
    using Command;
    using Command.Extensions;
    using Common;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Constants;
    using Core.Contract.Enums;
    using Core.DataReader.Scn;
    using Data;
    using Engine.Core.Abstraction;
    using Engine.Coroutine;
    using Engine.Extensions;

    using Color = Core.Primitives.Color;

    public sealed class SpecialSwitchObject : SceneObject
    {
        private const float MAX_INTERACTION_DISTANCE = 4f;

        private SceneObjectMeshCollider _meshCollider;

        public SpecialSwitchObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
        {
            if (IsActivated) return GetGameEntity();
            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            // Add collider to block player, also make the bounds of the collider a little bit bigger
            // to make sure the player can't walk through the collider
            Vector3 boundsSizeOffset = (PlayerActorId) ObjectInfo.Parameters[0] switch
            {
                PlayerActorId.JingTian => new Vector3(1.5f, 0f, 1.5f),
                PlayerActorId.XueJian => new Vector3(1f, 0f, 1f),
                PlayerActorId.LongKui => new Vector3(2.5f, 0f, 2.5f),
                PlayerActorId.ZiXuan => new Vector3(0.8f, 0f, 0.8f),
                PlayerActorId.ChangQing => new Vector3(2.3f, 0f, 2.3f),
                _ => Vector3.One
            };

            _meshCollider = sceneObjectGameEntity.Attach(new SceneObjectMeshCollider());
            _meshCollider.Init(boundsSizeOffset);

            return sceneObjectGameEntity;
        }

        public override bool IsDirectlyInteractable(float distance)
        {
            return IsActivated && distance < MAX_INTERACTION_DISTANCE;
        }

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            PlayerActorId actorId = (PlayerActorId)ctx.PlayerActorGameEntity
                .GetComponent<ActorController>().GetActor().Id;

            if (!Owner.Story.BeginSkillSwitch(ObjectInfo, actorId, out string sfxName)) yield break;
            yield return CoroutineYieldInstruction.WaitForSeconds(1.2f);
            if (!string.IsNullOrEmpty(sfxName))
            {
                PlaySfx(sfxName);
            }

            if (ModelType == SceneObjectModelType.CvdModel)
            {
                yield return GetCvdModelRenderer().PlayOneTimeAnimationAsync(true);
            }

            ChangeAndSaveActivationState(false);
        }

        public override void Deactivate()
        {
            if (_meshCollider != null)
            {
                _meshCollider.Destroy();
                _meshCollider = null;
            }

            base.Deactivate();
        }
    }
}
