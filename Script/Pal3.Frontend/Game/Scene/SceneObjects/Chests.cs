// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Scene.SceneObjects
{
    using System.Collections;
    using Command;
    using Command.Extensions;
    using Common;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Constants;
    using Core.Contract.Enums;
    using Core.DataReader.Scn;
    using Core.Primitives;
    using Data;
    using Engine.Core.Abstraction;
    using Engine.Extensions;
    using Color = Core.Primitives.Color;

    public sealed class ChestObject : SceneObject
    {
        private const float MAX_INTERACTION_DISTANCE = 3f;

        private SceneObjectMeshCollider _meshCollider;

        public ChestObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
        }

        public override bool IsDirectlyInteractable(float distance)
        {
            return IsActivated && distance < MAX_INTERACTION_DISTANCE;
        }

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override GameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
        {
            if (IsActivated) return GetGameEntity();
            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);
            _meshCollider = sceneObjectGameEntity.Attach(new SceneObjectMeshCollider());
            return sceneObjectGameEntity;
        }

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            if (!IsInteractableBasedOnTimesCount()) yield break;

            Owner.Story.Execute(new ActorStopActionAndStandCommand(ActorConstants.PlayerActorVirtualID));
            Owner.Story.Execute(new PlayerActorLookAtSceneObjectCommand(ObjectInfo.Id));
            Owner.Story.Execute(new ActorPerformActionCommand(ActorConstants.PlayerActorVirtualID,
                    ActivePal3.Profile.Actors.ActionToNameMap[ActorActionType.Check], 1));

            PlaySfx("wg011");

            if (ModelType == SceneObjectModelType.CvdModel)
            {
                yield return GetCvdModelRenderer().PlayOneTimeAnimationAsync(true);
                ExecuteScriptIfAny();
                ChangeAndSaveActivationState(false);
            }
            else
            {
                ExecuteScriptIfAny();
                ChangeAndSaveActivationState(false);
            }

            for (int i = 0; i < 4; i++)
            {
                if (ObjectInfo.Parameters[i] != 0)
                {
                    Owner.Story.Execute(new InventoryAddItemCommand(ObjectInfo.Parameters[i], 1));
                }
            }

            if (ActivePal3.IsPal3A)
            {
                if (ObjectInfo.Parameters[5] != 0) // money
                {
                    Owner.Story.Execute(new InventoryAddMoneyCommand(ObjectInfo.Parameters[5]));
                }
            }

            PlaySfx("wa006");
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

    public sealed class RareChestObject : SceneObject
    {
        private const float MAX_INTERACTION_DISTANCE = 3f;

        private SceneObjectMeshCollider _meshCollider;

        public RareChestObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
        }

        public override bool IsDirectlyInteractable(float distance)
        {
            return IsActivated && distance < MAX_INTERACTION_DISTANCE;
        }

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override GameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
        {
            if (IsActivated) return GetGameEntity();
            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);
            _meshCollider = sceneObjectGameEntity.Attach(new SceneObjectMeshCollider());
            return sceneObjectGameEntity;
        }

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            Owner.Story.Execute(new ActorStopActionAndStandCommand(ActorConstants.PlayerActorVirtualID));
            Owner.Story.Execute(new PlayerActorLookAtSceneObjectCommand(ObjectInfo.Id));
            Owner.Story.Execute(new ActorPerformActionCommand(ActorConstants.PlayerActorVirtualID,
                    ActivePal3.Profile.Actors.ActionToNameMap[ActorActionType.Check], 1));

            PlaySfx("wg011");

            if (ModelType == SceneObjectModelType.CvdModel)
            {
                yield return GetCvdModelRenderer().PlayOneTimeAnimationAsync(true);
            }

            PlaySfx("wa006");

            for (int i = 0; i < 6; i++)
            {
                if (ObjectInfo.Parameters[i] != 0)
                {
                    Owner.Story.Execute(new InventoryAddItemCommand(ObjectInfo.Parameters[i], 1));
                }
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

    public sealed class CollectableObject : SceneObject
    {
        private const float MAX_INTERACTION_DISTANCE = 3.8f;

        public CollectableObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
        }

        public override bool IsDirectlyInteractable(float distance)
        {
            return IsActivated && distance < MAX_INTERACTION_DISTANCE;
        }

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => false;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            if (!IsInteractableBasedOnTimesCount()) yield break;

            if (ObjectInfo.Parameters[0] != 0) // Game item
            {
                Owner.Story.Execute(new InventoryAddItemCommand(ObjectInfo.Parameters[0], 1));
            }
            else if (ObjectInfo.Parameters[1] != 0 && ObjectInfo.Parameters[1] != 1)
            {
                Owner.Story.Execute(new InventoryAddMoneyCommand(ObjectInfo.Parameters[1]));
            }
            else if (ObjectInfo.Parameters[2] != 0)
            {
                Owner.Story.Execute(new InventoryAddMoneyCommand(ObjectInfo.Parameters[2]));
            }

            PlaySfx("wa006");
            ChangeAndSaveActivationState(false);
        }
    }
}
