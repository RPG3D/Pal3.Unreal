// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Scene.SceneObjects
{
    using System.Collections;
    using Actor.Controllers;
    using Common;
    using Core.Contract.Enums;
    using Core.DataReader.Scn;
    using Data;
    using Engine.Core.Abstraction;
    using Engine.Extensions;

    using Color = Core.Primitives.Color;

    public sealed class SlideWayObject : SceneObject
    {
        private const uint ACTOR_SLIDE_SPEED = 25;

        private TilemapTriggerController _triggerController;
        private bool _isInteractionInProgress;

        public SlideWayObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider,
            Color tintColor)
        {
            if (IsActivated) return GetGameEntity();

            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            _triggerController = sceneObjectGameEntity.Attach(new TilemapTriggerController());
            _triggerController.Init(ObjectInfo.TileMapTriggerRect, ObjectInfo.LayerIndex);
            _triggerController.OnPlayerActorEntered += OnPlayerActorEntered;

            return sceneObjectGameEntity;
        }

        private void OnPlayerActorEntered(object sender, (int x, int y) tilePosition)
        {
            if (_isInteractionInProgress) return; // Prevent re-entry
            _isInteractionInProgress = true;
            RequestForInteraction();
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            GameEntity playerActorGameEntity = ctx.PlayerActorGameEntity;

            Vector3[] waypoints = new Vector3[ObjectInfo.Path.NumberOfWaypoints];
            for (int i = 0; i < ObjectInfo.Path.NumberOfWaypoints; i++)
            {
                waypoints[i] = ObjectInfo.Path.GameBoxWaypoints[i].ToEnginePosition();
            }

            ActorMovementController movementController = playerActorGameEntity.GetComponent<ActorMovementController>();
            movementController.CancelMovement();

            ActorController actorController = playerActorGameEntity.GetComponent<ActorController>();

            // Temporarily set the speed to a higher value to make the actor slide faster
            actorController.GetActor().ChangeMoveSpeed(ACTOR_SLIDE_SPEED);

            movementController.SetupPath(waypoints, MovementMode.Run, EndOfPathActionType.Idle, ignoreObstacle: true);

            while (movementController.IsMovementInProgress())
            {
                yield return null;
            }

            // Restore the original speed
            actorController.GetActor().ResetMoveSpeed();

            ExecuteScriptIfAny();
            _isInteractionInProgress = false;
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
}