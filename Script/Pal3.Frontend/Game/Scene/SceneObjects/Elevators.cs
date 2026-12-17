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
    using Core.Primitives;
    using Data;
    using Engine.Animation;
    using Engine.Core.Abstraction;
    using Engine.Extensions;
    using State;
    using Color = Core.Primitives.Color;
    using Bounds = global::Pal3.Presentation.Bounds;

    public sealed class ElevatorObject : SceneObject
    {

        private TilemapTriggerController _triggerController;

        private readonly GameStateManager _gameStateManager;

        public ElevatorObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
            _gameStateManager = Owner.Story.State;
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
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
            // To prevent looping interaction between two elevators during the transition
            if (_gameStateManager.GetCurrentState() != GameState.Gameplay) return;

            RequestForInteraction();
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            var route = MechanismRoutes.Elevator(ctx.CurrentScene.GetTilemap(), ObjectInfo);
            var movement = ctx.PlayerActorGameEntity.GetComponent<ActorMovementController>();
            yield return movement.MoveDirectlyToAsync(route.Entry, 0, true);
            PlaySfx("wc014");
            yield return ctx.PlayerActorGameEntity.Transform.MoveAsync(route.End, route.Seconds, AnimationCurveType.Sine);
            movement.SetNavLayer(route.Layer);
            yield return movement.MoveDirectlyToAsync(route.Exit, 0, true);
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

    public sealed class ElevatorDoorObject : SceneObject
    {
        private SceneObjectMeshCollider _meshCollider;

        public ElevatorDoorObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
        {
            if (IsActivated) return GetGameEntity();
            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);
            // Add collider to block player
            _meshCollider = sceneObjectGameEntity.Attach(new SceneObjectMeshCollider());
            return sceneObjectGameEntity;
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            if (!IsInteractableBasedOnTimesCount()) yield break;

            PlaySfx("wg005");

            GameEntity doorEntity = GetGameEntity();
            Vector3 currentPosition = doorEntity.Transform.Position;
            Vector3 toPosition = currentPosition +
                (ObjectInfo.SwitchState == 0 ? (-Vector3.UnitY) : Vector3.UnitY) * (GetMeshBounds().size.Y + 0.5f);

            yield return doorEntity.Transform.MoveAsync(toPosition, 2f);

            FlipAndSaveSwitchState();
            SaveCurrentPosition();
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

    public sealed class ElevatorPedalObject : SceneObject
    {

        private StandingPlatformController _platformController;

        private readonly GameStateManager _gameStateManager;

        public ElevatorPedalObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
            _gameStateManager = Owner.Story.State;
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
        {
            if (IsActivated) return GetGameEntity();

            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            Bounds bounds = GetMeshBounds();

            _platformController = sceneObjectGameEntity.Attach(new StandingPlatformController(Owner.Story.Player));
            _platformController.Init(bounds, ObjectInfo.LayerIndex);
            _platformController.OnPlayerActorEntered += OnPlayerActorEntered;

            Tilemap tilemap = Owner.GetTilemap();
            var stop = MechanismRoutes.PedalStop(tilemap, ObjectInfo, ObjectInfo.LayerIndex);
            sceneObjectGameEntity.Transform.Position = sceneObjectGameEntity.Transform.Position with
                { Y = stop.Y + bounds.size.Y / 2f };
            return sceneObjectGameEntity;
        }

        private void OnPlayerActorEntered(object sender, GameEntity playerActorGameEntity)
        {
            // Prevent duplicate triggers
            if (_gameStateManager.GetCurrentState() != GameState.Gameplay) return;

            if (!IsInteractableBasedOnTimesCount()) return;

            FlipAndSaveSwitchState();

            RequestForInteraction();
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            Tilemap tilemap = ctx.CurrentScene.GetTilemap();

            var bounds = _platformController.GetCollider().bounds;
            var route = MechanismRoutes.Pedal(tilemap, ObjectInfo, bounds.center, bounds.size.Y / 2f);
            var movement = ctx.PlayerActorGameEntity.GetComponent<ActorMovementController>();
            yield return movement.MoveDirectlyToAsync(route.Entry, 0, true);
            yield return GetGameEntity().Transform.MoveAsync(route.End, route.Seconds, AnimationCurveType.Sine);
            ChangeAndSaveNavLayerIndex(route.Layer);
            movement.SetNavLayer(route.Layer);
            yield return movement.MoveDirectlyToAsync(route.Exit, 0, true);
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
