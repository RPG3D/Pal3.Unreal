// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Scene.SceneObjects
{
    using System.Collections;
    using Command;
    using Common;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Constants;
    using Core.Contract.Enums;
    using Core.DataReader.Scn;
    using Data;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Engine.Extensions;
    using Color = Core.Primitives.Color;
    using Quaternion = global::Pal3.Presentation.Quaternion;
    using Engine.Coroutine;
    using Core.Primitives;
    using Engine.Animation;
    using global::Pal3.Presentation;

    public sealed class AutoTriggerObject : SceneObject
    {
        private TilemapTriggerController _triggerController;
        private bool _isInteractionInProgress;

        public AutoTriggerObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider,
            Color tintColor)
        {
            if (IsActivated) return GetGameEntity();

            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            if (ObjectInfo.TileMapTriggerRect.IsEmpty)
            {
                if (ModelType == SceneObjectModelType.CvdModel)
                {
                    GetCvdModelRenderer().LoopAnimation();
                }
            }
            else
            {
                double effectiveTime = SceneTrigger.EnabledAt(ObjectInfo.ScriptId, GameClock.RealSeconds);
                _triggerController = sceneObjectGameEntity.Attach(new TilemapTriggerController());
                _triggerController.Init(ObjectInfo.TileMapTriggerRect, ObjectInfo.LayerIndex, effectiveTime);
                _triggerController.OnPlayerActorEntered += OnPlayerActorEntered;
            }

            if (ActivePal3.IsPal3A)
            {
                if (ObjectInfo.Parameters[2] == 1 && GraphicsEffectType == GraphicsEffectType.Portal)
                {
                    sceneObjectGameEntity.Transform.Rotation *= Quaternion.Euler(180, 0, 0);
                }
            }

            return sceneObjectGameEntity;
        }

        private void OnPlayerActorEntered(object sender, (int x, int y) tilePosition)
        {
            if (_isInteractionInProgress || !IsInteractableBasedOnTimesCount()) return;
            _isInteractionInProgress = true;

            RequestForInteraction();
        }

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            if (ObjectInfo.LinkedObjectId != INVALID_SCENE_OBJECT_ID)
            {
                Owner.Story.Execute(new ActorStopActionAndStandCommand(ActorConstants.PlayerActorVirtualID));
                ExecuteScriptIfAny();
                yield return ActivateOrInteractWithObjectIfAnyAsync(ctx, ObjectInfo.LinkedObjectId);
            }
            else
            {
                yield return ExecuteScriptAndWaitForFinishIfAnyAsync();
            }

            _isInteractionInProgress = false;
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted()
        {
            // If object has a linked object, we should go to cutscene
            // else we should not.
            return ObjectInfo.LinkedObjectId != INVALID_SCENE_OBJECT_ID;
        }

        public override void Deactivate()
        {
            _isInteractionInProgress = false;

            if (_triggerController != null)
            {
                _triggerController.OnPlayerActorEntered -= OnPlayerActorEntered;
                _triggerController.Destroy();
                _triggerController = null;
            }

            base.Deactivate();
        }
    }

    public sealed class InvestigationTriggerObject : SceneObject
    {
        private const float MAX_INTERACTION_DISTANCE = 4f;

        public InvestigationTriggerObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
        {
            if (IsActivated) return GetGameEntity();
            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);
            if (ObjectInfo.IsNonBlocking == 0)
            {
                sceneObjectGameEntity.Attach(new SceneObjectMeshCollider()); // Add collider to block player
            }
            return sceneObjectGameEntity;
        }

        public override bool IsDirectlyInteractable(float distance)
        {
            return IsActivated && ObjectInfo.Times > 0 && distance < MAX_INTERACTION_DISTANCE;
        }

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            if (!IsInteractableBasedOnTimesCount()) yield break;

            if (ctx.StartedByPlayer && ctx.InitObjectId == ObjectInfo.Id)
            {
                Owner.Story.Execute(new ActorStopActionAndStandCommand(ActorConstants.PlayerActorVirtualID));
            }

            if (ActivePal3.IsPal3A)
            {
                if (ObjectInfo.Parameters[0] == 1)
                {
                    Owner.Story.Execute(new ActorPerformActionCommand(ActorConstants.PlayerActorVirtualID,
                            ActivePal3.Profile.Actors.ActionToNameMap[ActorActionType.Check], 1));
                    yield return CoroutineYieldInstruction.WaitForSeconds(1);
                }
            }

            yield return ExecuteScriptAndWaitForFinishIfAnyAsync();
        }
    }

    public sealed class TrapObject : SceneObject
    {
        private TilemapTriggerController _triggerController;

        public TrapObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider,
            Color tintColor)
        {
            if (IsActivated) return GetGameEntity();
            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            // Make trap trigger rect a bit smaller for better game experience
            GameBoxRect triggerRect = new()
            {
                Left = ObjectInfo.TileMapTriggerRect.Left + 1,
                Right = ObjectInfo.TileMapTriggerRect.Right - 1,
                Top = ObjectInfo.TileMapTriggerRect.Top + 1,
                Bottom = ObjectInfo.TileMapTriggerRect.Bottom - 1
            };

            _triggerController = sceneObjectGameEntity.Attach(new TilemapTriggerController());
            _triggerController.Init(triggerRect, ObjectInfo.LayerIndex);
            _triggerController.OnPlayerActorEntered += OnPlayerActorEntered;

            return sceneObjectGameEntity;
        }

        private void OnPlayerActorEntered(object sender, (int x, int y) tilePosition)
        {
            RequestForInteraction();
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            Owner.Story.Execute(new ActorStopActionAndStandCommand(ActorConstants.PlayerActorVirtualID));

            if (!ActivePal3.IsPal3A)
            {
                PlaySfx("wg007");
            }
            else
            {
                PlaySfxIfAny();
            }

            // Let player actor fall down
            if (ctx.PlayerActorGameEntity.GetComponent<Rigidbody>() is { } rigidbody)
            {
                rigidbody.useGravity = true;
                rigidbody.constraints = RigidbodyConstraints.FreezeRotation;
                rigidbody.isKinematic = false;
            }

            if (ModelType == SceneObjectModelType.CvdModel)
            {
                yield return GetCvdModelRenderer().PlayOneTimeAnimationAsync(true);
            }
            else
            {
                if (ActivePal3.IsPal3A)
                {
                    UETransform transform = GetGameEntity().Transform;
                    float yOffset = ((float)ObjectInfo.Parameters[2]).ToEngineDistance();
                    Vector3 finalPosition = transform.Position + new Vector3(0f, -yOffset, 0f);
                    yield return transform.MoveAsync(finalPosition, 0.5f);
                }
            }

            yield return ExecuteScriptAndWaitForFinishIfAnyAsync();
        }

        public override void Deactivate()
        {
            if (_triggerController != null)
            {
                _triggerController.OnPlayerActorEntered -= OnPlayerActorEntered;
                _triggerController.Destroy();
                _triggerController = null;
            }

            base.Deactivate();
        }
    }
}
