// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------


namespace Pal3.Game.Scene.SceneObjects
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using Actor.Controllers;
    using Command;
    using Command.Extensions;
    using Common;
    using Core.Command;
    using Core.Contract.Constants;
    using Core.Contract.Enums;
    using Core.DataReader.Nav;
    using Core.DataReader.Scn;
    using Data;
    using Engine.Animation;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Engine.Extensions;
    using State;

    using Bounds = global::Pal3.Presentation.Bounds;
    using Color = Core.Primitives.Color;
    using Quaternion = global::Pal3.Presentation.Quaternion;

    public sealed class PushableObject : SceneObject
    {
        private const float PUSH_ANIMATION_DURATION = 1.7f;

        private BoundsTriggerController _triggerController;
        private StandingPlatformController _standingPlatformController;

        private readonly Tilemap _tilemap;

        private bool _isInteractionInProgress;

        public PushableObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
            _tilemap = Owner.GetTilemap();
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
        {
            if (IsActivated) return GetGameEntity();

            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            Bounds meshBounds = GetMeshBounds();

            // For pushable object player can stand on
            // Boxes in PAL3 M24-3 scene
            if (ObjectInfo.Parameters[0] == 1)
            {
                meshBounds = new Bounds
                {
                    center = new Vector3(0f, 1.1f, 0f),
                    size = new Vector3(2.5f, 2f, 2.5f),
                };
            }

            _triggerController = sceneObjectGameEntity.Attach(new BoundsTriggerController(Owner.Story.Player));
            _triggerController.SetBounds(meshBounds, false);
            _triggerController.OnPlayerActorEntered += OnPlayerActorEntered;

            // For pushable object player can stand on
            // Boxes in PAL3 M24-3 scene
            if (ObjectInfo.Parameters[0] == 1)
            {
                Bounds platformBounds = new()
                {
                    center = new Vector3(0f, 2.8f, 0f),
                    size = new Vector3(3.5f, 0.7f, 1.3f),
                };

                // Hack for object 13 in PAL3 M24-3 scene,
                // to block player from walking over the box without pushing it
                if (ObjectInfo.Id == 13)
                {
                    Vector3 currentPosition = sceneObjectGameEntity.Transform.Position;
                    if (MathF.Abs(currentPosition.X - (-49.04671f)) < 0.01f)
                    {
                        sceneObjectGameEntity.Transform.Position = new Vector3(-47.5f,
                            currentPosition.Y,
                            currentPosition.Z);
                    }
                    platformBounds.center = new Vector3(0f, 2.8f, 0f);
                    platformBounds.size = new Vector3(1.3f, 0.7f, 3.5f);
                }

                _standingPlatformController = sceneObjectGameEntity.Attach(new StandingPlatformController(Owner.Story.Player));
                _standingPlatformController.Init(platformBounds, ObjectInfo.LayerIndex, -0.4f);
            }

            return sceneObjectGameEntity;
        }

        private Runtime.PushPlan? Plan(GameEntity player)
        {
            var transform = GetGameEntity().Transform;
            return Owner.Story.PlanPush(SceneInfo, ObjectInfo, _tilemap, player.Transform.Position,
                transform.Position, transform.Forward, transform.Right, GetMeshBounds().size);
        }

        private void OnPlayerActorEntered(object? sender, GameEntity player)
        {
            if (_isInteractionInProgress || Plan(player) == null) return;
            _isInteractionInProgress = true;
            RequestForInteraction();
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            try
            {
                if (Plan(ctx.PlayerActorGameEntity) is { } plan) yield return Push(ctx, plan);
            }
            finally { _isInteractionInProgress = false; }
        }

        private IEnumerator Push(InteractionContext ctx, Runtime.PushPlan plan)
        {
            UETransform playerActorTransform = ctx.PlayerActorGameEntity.Transform;
            UETransform pushableObjectTransform = GetGameEntity().Transform;
            Vector3 movingDirection = plan.Direction;
            float movingDistance = plan.Distance;
            ActorMovementController actorMovementController = ctx.PlayerActorGameEntity.GetComponent<ActorMovementController>();
            actorMovementController.CancelMovement();
            yield return actorMovementController.MoveDirectlyToAsync(plan.Grip, 0, false);
            var gap = actorMovementController.GetWorldPosition() - plan.Grip;
            if (gap.X * gap.X + gap.Z * gap.Z > 0.01f || !IsInteractableBasedOnTimesCount()) yield break;

            playerActorTransform.Forward = movingDirection;
            ActorActionController actorActionController = ctx.PlayerActorGameEntity.GetComponent<ActorActionController>();
            actorActionController.PerformAction(ActivePal3.Profile.Actors.ActionToNameMap[ActorActionType.Push],
                overwrite: true, loopCount: -1);

            Vector3 actorInitPosition = playerActorTransform.Position;
            Vector3 objectInitPosition = pushableObjectTransform.Position;

            PlaySfx("we025", 3);

            yield return CoreAnimation.EnumerateValueAsync(0f, movingDistance, PUSH_ANIMATION_DURATION,
                AnimationCurveType.Linear, value =>
                {
                    pushableObjectTransform.Position = objectInitPosition + movingDirection * value;
                    playerActorTransform.Position = actorInitPosition + movingDirection * value;
                });

            Owner.Story.FinishPush(SceneInfo, ObjectInfo, plan);

            // Move player actor back a bit to avoid collision with the pushable object again.
            Vector3 actorFinalPosition = actorInitPosition + movingDirection * (movingDistance - 1f);
            yield return actorMovementController.MoveDirectlyToAsync(actorFinalPosition, 0, true);

            yield return ExecuteScriptAndWaitForFinishIfAnyAsync();

            if (plan.SwitchState.HasValue) yield return ActivateOrInteractWithObjectIfAnyAsync(ctx, plan.Link);

            if (ObjectInfo.ScriptId == ScriptConstants.InvalidScriptId &&
                !SceneInfo.IsCity("m02"))
            {
                SaveCurrentPosition();
            }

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

            if (_standingPlatformController != null)
            {
                _standingPlatformController.Destroy();
                _standingPlatformController = null;
            }

            base.Deactivate();
        }
    }
}
