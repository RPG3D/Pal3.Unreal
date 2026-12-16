// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Scene.SceneObjects
{
    using System.Collections;
    using Common;
    using Core.Contract.Enums;
    using Core.DataReader.Scn;
    using System.Collections.Generic;
    using Command;
    using Command.Extensions;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Constants;
    using Engine.Coroutine;
    using GameSystems.Inventory;

    public sealed class PaperweightObject : SceneObject
    {
        public PaperweightObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => false;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            yield break;
        }
    }

    public sealed class PaperweightDeskObject : SceneObject
    {
        private const float MAX_INTERACTION_DISTANCE = 2f;

        private readonly Dictionary<int, int> _deskIdToRequiredItemIdMap = new()
        {
            [20] = 6657,
            [21] = 6659,
            [22] = 6658,
        };

        private readonly InventoryManager _inventoryManager;

        public PaperweightDeskObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
            _inventoryManager = Owner.Story.Inventory;
        }

        public override bool IsDirectlyInteractable(float distance)
        {
            return IsActivated &&
                   distance < MAX_INTERACTION_DISTANCE &&
                   ObjectInfo.Times > 0;
        }

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            if (!_deskIdToRequiredItemIdMap.TryGetValue(ObjectInfo.Id, out int requiredItemId)) yield break;

            if (_inventoryManager.HaveItem(requiredItemId))
            {
                if (!IsInteractableBasedOnTimesCount()) yield break;

                Owner.Story.Execute(new ActorStopActionAndStandCommand(ActorConstants.PlayerActorVirtualID));
                Owner.Story.Execute(new PlayerActorLookAtSceneObjectCommand(ObjectInfo.Id));
                Owner.Story.Execute(new ActorPerformActionCommand(ActorConstants.PlayerActorVirtualID,
                        ActivePal3.Profile.Actors.ActionToNameMap[ActorActionType.Check], 1));

                yield return CoroutineYieldInstruction.WaitForSeconds(0.8f); // Wait for actor animation to finish

                yield return ActivateOrInteractWithObjectIfAnyAsync(ctx, ObjectInfo.LinkedObjectId);
            }
            else
            {
                Owner.Story.Execute(new UIDisplayNoteCommand("还没有找到合适的东西"));
            }
        }
    }
}
