// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Scene.SceneObjects.Common
{
    using System;
    using Actor.Controllers;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Engine.Extensions;
    using GamePlay;
    using global::Pal3.Presentation;
    using Command;
    using Command.Extensions;
    using Core.Command;
    using Core.Primitives;

    public sealed class BoundsTriggerController(PlayerActorManager player) : GameEntityScript
    {
        public event EventHandler<GameEntity> OnPlayerActorEntered;
        public event EventHandler<GameEntity> OnPlayerActorExited;

        private bool _hasCollided;
        private BoxCollider _collider;

        public void SetBounds(Bounds bounds, bool isTrigger)
        {
            if (_collider == null)
            {
                _collider = GameEntity.Attach(new BoxCollider());
            }

            _collider.center = bounds.center;
            _collider.size = bounds.size;
            _collider.isTrigger = isTrigger;
        }

        protected override void OnDisableGameEntity()
        {
            if (_collider != null)
            {
                _collider = null;
            }
        }

        protected override void OnCollisionEnterGameEntity(GameEntity otherGameEntity)
        {
            if (otherGameEntity.GetComponent<ActorController>() is {} actorController &&
                actorController.GetActor().Id == player.GetPlayerActorId())
            {
                OnPlayerActorEntered?.Invoke(this, otherGameEntity);
            }
        }

        protected override void OnTriggerEnterGameEntity(GameEntity otherGameEntity)
        {
            if (otherGameEntity.GetComponent<ActorController>() is {} actorController &&
                actorController.GetActor().Id == player.GetPlayerActorId())
            {
                OnPlayerActorEntered?.Invoke(this, otherGameEntity);
            }
        }

        protected override void OnCollisionExitGameEntity(GameEntity otherGameEntity)
        {
            if (otherGameEntity.GetComponent<ActorController>() is {} actorController &&
                actorController.GetActor().Id == player.GetPlayerActorId())
            {
                OnPlayerActorExited?.Invoke(this, otherGameEntity);
            }
        }

        protected override void OnTriggerExitGameEntity(GameEntity otherGameEntity)
        {
            if (otherGameEntity.GetComponent<ActorController>() is {} actorController &&
                actorController.GetActor().Id == player.GetPlayerActorId())
            {
                OnPlayerActorExited?.Invoke(this, otherGameEntity);
            }
        }
    }

    public sealed class TilemapTriggerController : GameEntityScript,
        ICommandExecutor<PlayerActorTilePositionUpdatedNotification>
    {
        public event EventHandler<(int x, int y)> OnPlayerActorEntered;
        public event EventHandler<(int x, int y)> OnPlayerActorExited;

        private SceneTrigger? _trigger;

        protected override void OnEnableGameEntity()
        {
            ActivePal3.Session.Executors.Register(this);
        }

        protected override void OnDisableGameEntity()
        {
            ActivePal3.Session.Executors.UnRegister(this);
        }

        public void Init(GameBoxRect tileMapTriggerRect, int layerIndex)
        {
            Init(tileMapTriggerRect, layerIndex, GameClock.RealSeconds);
        }

        public void Init(GameBoxRect tileMapTriggerRect, int layerIndex, double effectiveTime)
        {
            _trigger = new SceneTrigger(tileMapTriggerRect, layerIndex, effectiveTime);
        }

        public void Execute(PlayerActorTilePositionUpdatedNotification notification)
        {
            var tile = new TileCoord(notification.TileXPosition, notification.TileYPosition);
            var crossing = _trigger?.Visit(tile, notification.LayerIndex, notification.MovedByScript,
                GameClock.RealSeconds);
            if (crossing == Crossing.Enter) OnPlayerActorEntered?.Invoke(this, (tile.X, tile.Y));
            if (crossing == Crossing.Exit) OnPlayerActorExited?.Invoke(this, (tile.X, tile.Y));
        }
    }

    public sealed class StandingPlatformController(PlayerActorManager player) : GameEntityScript
    {
        public event EventHandler<GameEntity> OnPlayerActorEntered;
        public event EventHandler<GameEntity> OnPlayerActorExited;

        public int LayerIndex { get; private set; }

        private BoxCollider _collider;
        private Bounds _triggerBounds;
        private float _platformHeightOffset;

        protected override void OnDisableGameEntity()
        {
            if (_collider != null)
            {
                _collider = null;
            }
        }

        public void Init(Bounds triggerBounds, int layerIndex, float platformHeightOffset = 0f)
        {
            _triggerBounds = triggerBounds;
            LayerIndex = layerIndex;
            _platformHeightOffset = platformHeightOffset;

            if (_collider == null)
            {
                _collider = GameEntity.Attach(new BoxCollider());
            }

            _collider.center = _triggerBounds.center;
            _collider.size = _triggerBounds.size;
            _collider.isTrigger = true;
        }

        public Collider GetCollider()
        {
            return _collider;
        }

        public float GetPlatformHeight()
        {
            // A little bit lower than the collider bounds just to make sure
            // the actor is always inside the collider when standing on the platform.
            return _collider.bounds.max.Y + _platformHeightOffset - 0.05f;
        }

        protected override void OnTriggerEnterGameEntity(GameEntity otherGameEntity)
        {
            if (otherGameEntity.GetComponent<ActorController>() is { } actorController &&
                actorController.GetActor().Id == player.GetPlayerActorId())
            {
                OnPlayerActorEntered?.Invoke(this, otherGameEntity);
            }
        }

        protected override void OnTriggerExitGameEntity(GameEntity otherGameEntity)
        {
            if (otherGameEntity.GetComponent<ActorController>() is { } actorController &&
                actorController.GetActor().Id == player.GetPlayerActorId())
            {
                OnPlayerActorExited?.Invoke(this, otherGameEntity);
            }
        }
    }
}
