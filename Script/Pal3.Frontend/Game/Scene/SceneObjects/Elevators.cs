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
        private const float ELEVATOR_SPEED = 9f;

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
            GameBoxRect tileRect = ObjectInfo.TileMapTriggerRect;
            TileCoord fromCenterTilePosition = new TileCoord(
                (tileRect.Left + tileRect.Right) / 2,
                (tileRect.Top + tileRect.Bottom) / 2);
            byte fromNavLayer = ObjectInfo.LayerIndex;
            int toNavLayer = ObjectInfo.Parameters[0];

            Tilemap tilemap = ctx.CurrentScene.GetTilemap();

            Vector3 fromCenterPosition = tilemap.GetWorldPosition(fromCenterTilePosition, fromNavLayer);
            TileCoord toCenterTilePosition = tilemap.GetTilePosition(fromCenterPosition, toNavLayer);
            Vector3 toCenterPosition = tilemap.GetWorldPosition(toCenterTilePosition, toNavLayer);

            ActorMovementController actorMovementController = ctx.PlayerActorGameEntity.GetComponent<ActorMovementController>();

            // Move the player to the center of the elevator
            yield return actorMovementController.MoveDirectlyToAsync(fromCenterPosition, 0, true);

            float duration = Vector3.Distance(fromCenterPosition, toCenterPosition) / ELEVATOR_SPEED;

            PlaySfx("wc014");

            // Lifting up/down
            yield return ctx.PlayerActorGameEntity.Transform.MoveAsync(toCenterPosition,
                duration, AnimationCurveType.Sine);

            actorMovementController.SetNavLayer(toNavLayer);

            const float zOffset = 5f; // Move player actor outside the elevator tilemap rect
            Vector3 finalPosition = new (toCenterPosition.X, toCenterPosition.Y, toCenterPosition.Z + zOffset);
            finalPosition.Y = tilemap.TryGetTile(finalPosition, toNavLayer, out var tile)
                ? tile.GameBoxYPosition.ToEngineYPosition()
                : finalPosition.Y;

            yield return actorMovementController.MoveDirectlyToAsync(finalPosition, 0, true);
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
        private const float ELEVATOR_SPPED = 3f;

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
            // Set to init position based on layer index
            if (ObjectInfo.LayerIndex == 0)
            {
                TileCoord tilePosition = new(ObjectInfo.Parameters[0], ObjectInfo.Parameters[1]);
                Vector3 position = sceneObjectGameEntity.Transform.Position;
                position.Y = tilemap.GetWorldPosition(tilePosition, 0).Y + bounds.size.Y / 2f;
                sceneObjectGameEntity.Transform.Position = position;
            }
            else
            {
                TileCoord tilePosition = new(ObjectInfo.Parameters[2], ObjectInfo.Parameters[3]);
                Vector3 position = sceneObjectGameEntity.Transform.Position;
                position.Y = tilemap.GetWorldPosition(tilePosition, 1).Y + bounds.size.Y / 2f;
                sceneObjectGameEntity.Transform.Position = position;
            }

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

            byte fromLayer = ObjectInfo.LayerIndex;
            byte toLayer = (byte) ((fromLayer + 1) % 2);

            TileCoord[] tilePositions = new TileCoord[2];
            Vector3[] positions = new Vector3[2];

            tilePositions[0] = new TileCoord(ObjectInfo.Parameters[0], ObjectInfo.Parameters[1]);
            tilePositions[1] = new TileCoord(ObjectInfo.Parameters[2], ObjectInfo.Parameters[3]);

            positions[0] = tilemap.GetWorldPosition(tilePositions[0], 0);
            positions[1] = tilemap.GetWorldPosition(tilePositions[1], 1);

            ActorMovementController actorMovementController = ctx.PlayerActorGameEntity.GetComponent<ActorMovementController>();

            GameEntity elevatorEntity = GetGameEntity();
            Vector3 platformCenterPosition = _platformController.GetCollider().bounds.center;
            float platformHeight = _platformController.GetCollider().bounds.size.Y / 2f;

            Vector3 actorStandingPosition = new(platformCenterPosition.X, positions[fromLayer].Y, platformCenterPosition.Z);
            Vector3 platformFinalPosition = new(platformCenterPosition.X, positions[toLayer].Y + platformHeight, platformCenterPosition.Z);

            yield return actorMovementController.MoveDirectlyToAsync(actorStandingPosition, 0, true);

            float duration = Vector3.Distance(positions[fromLayer], positions[toLayer]) / ELEVATOR_SPPED;
            yield return elevatorEntity.Transform.MoveAsync(platformFinalPosition,
                duration, AnimationCurveType.Sine);

            ChangeAndSaveNavLayerIndex(toLayer);
            actorMovementController.SetNavLayer(toLayer);

            yield return actorMovementController.MoveDirectlyToAsync(positions[toLayer], 0, true);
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
