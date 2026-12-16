// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Scene.SceneObjects
{
    using System.Collections;
    using Actor.Controllers;
    using Command;
    using Common;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Enums;
    using Core.DataReader.Scn;
    using Data;
    using Engine.Animation;
    using Engine.Core.Abstraction;
    using Engine.Extensions;
    using GameSystems.Team;
    using Bounds = global::Pal3.Presentation.Bounds;
    using Color = Core.Primitives.Color;
    using System;
    using State;

    public sealed class GravitySwitchObject : SceneObject
    {
        private const float DESCENDING_HEIGHT = 0.5f;
        private const float DESCENDING_ANIMATION_DURATION = 2.5f;

        private StandingPlatformController _platformController;

        private readonly TeamManager _teamManager;

        public GravitySwitchObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
            _teamManager = Owner.Story.Team;
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
        {
            if (IsActivated) return GetGameEntity();

            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            // wz06.cvd
            Bounds bounds = new()
            {
                center = new Vector3(0f, 0.8f, 0f),
                size = new Vector3(4f, 1f, 4f),
            };

            _platformController = sceneObjectGameEntity.Attach(new StandingPlatformController(Owner.Story.Player));
            _platformController.Init(bounds, ObjectInfo.LayerIndex);
            _platformController.OnPlayerActorEntered += OnPlayerActorEntered;

            // Set to final position if it is already activated
            if (ObjectInfo.Times == 0)
            {
                Vector3 finalPosition = sceneObjectGameEntity.Transform.Position;
                finalPosition.Y -= DESCENDING_HEIGHT;
                sceneObjectGameEntity.Transform.Position = finalPosition;
            }

            return sceneObjectGameEntity;
        }

        private void OnPlayerActorEntered(object sender, GameEntity playerActorGameEntity)
        {
            // Check if total team members are equal to or greater than required headcount
            if (_teamManager.GetActorsInTeam().Count >= ObjectInfo.Parameters[0])
            {
                // Gravity switch can only be activated once, but there is one in PAL3 M24-3
                // scene that can be activated multiple times, we should fix it here.
                if (ObjectInfo.Times == INFINITE_TIMES_COUNT) ObjectInfo.Times = 1;

                if (!IsInteractableBasedOnTimesCount()) return;
                RequestForInteraction();
            }
            else if (ObjectInfo.Times > 0)
            {
                Owner.Story.Execute(new UIDisplayNoteCommand("重量不足，无法激活"));
            }
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            GameEntity gravityTriggerEntity = GetGameEntity();
            Vector3 platformPosition = _platformController.Transform.Position;
            Vector3 actorStandingPosition = new(
                platformPosition.X,
                _platformController.GetPlatformHeight(),
                platformPosition.Z);

            ActorMovementController actorMovementController = ctx.PlayerActorGameEntity.GetComponent<ActorMovementController>();

            yield return actorMovementController.MoveDirectlyToAsync(actorStandingPosition, 0, true);

            PlaySfx("we026");

            yield return GetCvdModelRenderer().PlayOneTimeAnimationAsync(true);

            PlaySfx("wg005");

            Vector3 finalPosition = gravityTriggerEntity.Transform.Position;
            finalPosition.Y -= DESCENDING_HEIGHT;
            yield return gravityTriggerEntity.Transform.MoveAsync(finalPosition,
                DESCENDING_ANIMATION_DURATION,
                AnimationCurveType.Sine);

            yield return ActivateOrInteractWithObjectIfAnyAsync(ctx, ObjectInfo.LinkedObjectId);

            ExecuteScriptIfAny();
        }

        public override void Deactivate()
        {
            if (_platformController != null)
            {
                _platformController.OnPlayerActorEntered -= OnPlayerActorEntered;
                _platformController.Destroy();
                _platformController = null;
            }

            base.Deactivate();
        }
    }

    public sealed class PedalSwitchObject : SceneObject
    {
        private const float DESCENDING_HEIGHT = 0.25f;
        private const float DESCENDING_ANIMATION_DURATION = 2f;

        private StandingPlatformController _platformController;

        private readonly GameStateManager _gameStateManager;

        private bool _isInteractionInProgress;

        public PedalSwitchObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
            _gameStateManager = Owner.Story.State;
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
        {
            if (IsActivated) return GetGameEntity();

            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            Bounds bounds = GetMeshBounds();

            if (!ActivePal3.IsPal3A)
            {
                if (SceneInfo.IsCity("m11") &&
                    ObjectInfo.Name.Equals("_h1.pol", StringComparison.OrdinalIgnoreCase))
                {
                    bounds = new Bounds
                    {
                        center = new Vector3(0f, -0.2f, 0f),
                        size = new Vector3(3f, 0.5f, 3f),
                    };
                }
                else if ((SceneInfo.Is("m15", "2") || SceneInfo.Is("m15", "3")) &&
                    ObjectInfo.Name.Equals("_c.pol", StringComparison.OrdinalIgnoreCase))
                {
                    bounds = new Bounds
                    {
                        center = new Vector3(0f, -0.2f, -0.5f),
                        size = new Vector3(3.5f, 0.5f, 6f),
                    };
                }
            }

            _platformController = sceneObjectGameEntity.Attach(new StandingPlatformController(Owner.Story.Player));
            _platformController.Init(bounds, ObjectInfo.LayerIndex);
            _platformController.OnPlayerActorEntered += OnPlayerActorEntered;

            // Set to final position if it is already activated
            if (ObjectInfo.Times == 0)
            {
                Vector3 finalPosition = sceneObjectGameEntity.Transform.Position;
                finalPosition.Y -= DESCENDING_HEIGHT;
                sceneObjectGameEntity.Transform.Position = finalPosition;
            }

            return sceneObjectGameEntity;
        }

        private void OnPlayerActorEntered(object sender, GameEntity playerActorGameEntity)
        {
            // Prevent duplicate triggers
            if (_gameStateManager.GetCurrentState() != GameState.Gameplay) return;

            if (!IsInteractableBasedOnTimesCount()) return;

            if (_isInteractionInProgress) return;
            _isInteractionInProgress = true;

            RequestForInteraction();
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            GameEntity pedalSwitchEntity = GetGameEntity();
            Vector3 platformCenterPosition = _platformController.GetCollider().bounds.center;
            Vector3 actorStandingPosition = new(
                platformCenterPosition.X,
                _platformController.GetPlatformHeight(),
                platformCenterPosition.Z);

            ActorMovementController actorMovementController = ctx.PlayerActorGameEntity.GetComponent<ActorMovementController>();

            yield return actorMovementController.MoveDirectlyToAsync(actorStandingPosition, 0, true);

            // Play descending animation
            Vector3 finalPosition = pedalSwitchEntity.Transform.Position;
            finalPosition.Y -= DESCENDING_HEIGHT;

            yield return pedalSwitchEntity.Transform.MoveAsync(finalPosition,
                DESCENDING_ANIMATION_DURATION,
                AnimationCurveType.Sine);

            yield return ExecuteScriptAndWaitForFinishIfAnyAsync();

            yield return ActivateOrInteractWithObjectIfAnyAsync(ctx, ObjectInfo.LinkedObjectId);

            if (ActivePal3.IsPal3A)
            {
                FlipAndSaveSwitchState();
            }

            _isInteractionInProgress = false;
        }

        public override void Deactivate()
        {
            if (_platformController != null)
            {
                _platformController.OnPlayerActorEntered -= OnPlayerActorEntered;
                _platformController.Destroy();
                _platformController = null;
            }

            base.Deactivate();
        }
    }
}
