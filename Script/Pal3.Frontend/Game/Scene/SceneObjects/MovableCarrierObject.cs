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
    using Common;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Enums;
    using Core.DataReader.Scn;
    using Data;
    using Engine.Animation;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Engine.Extensions;

    using Bounds = global::Pal3.Presentation.Bounds;
    using Color = Core.Primitives.Color;

    public sealed class MovableCarrierObject : SceneObject
    {

        private StandingPlatformController _platformController;

        private bool _isInteractionInProgress;

        public MovableCarrierObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
        {
            if (IsActivated) return GetGameEntity();

            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            Bounds bounds = GetMeshBounds();
            bounds.size += new Vector3(0.6f, 0.2f, 0.6f); // Extend the bounds a little bit

            if (!ActivePal3.IsPal3A)
            {
                if (SceneInfo.Is("m23", "5") &&
                    ObjectInfo.Name.Equals("_d.pol", StringComparison.OrdinalIgnoreCase))
                {
                    bounds = new Bounds
                    {
                        center = bounds.center,
                        size = new Vector3(8.5f, 13.5f, 8.5f),
                    };
                }
            }
            else
            {
                if (SceneInfo.Is("m10", "2") &&
                    (ObjectInfo.Name.Equals("_f.pol", StringComparison.OrdinalIgnoreCase) ||
                     ObjectInfo.Name.Equals("_g.pol", StringComparison.OrdinalIgnoreCase)))
                {
                    bounds = new Bounds
                    {
                        center = new Vector3(0f, -0.3f, 0f),
                        size = new Vector3(6f, 0.7f, 6f),
                    };
                }
            }

            _platformController = sceneObjectGameEntity.Attach(new StandingPlatformController(Owner.Story.Player));
            _platformController.Init(bounds, ObjectInfo.LayerIndex);
            _platformController.OnPlayerActorEntered += OnPlayerActorEntered;

            return sceneObjectGameEntity;
        }

        private void OnPlayerActorEntered(object sender, GameEntity playerActorGameEntity)
        {
            if (_isInteractionInProgress) return;

            // Make sure player is at the same height as the platform
            if (MathF.Abs(playerActorGameEntity.Transform.Position.Y -
                          _platformController.GetPlatformHeight()) <= 0.5f)
            {
                _isInteractionInProgress = true;
                RequestForInteraction();
            }
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            if (!ActivePal3.IsPal3A)
            {
                if (SceneInfo.Is("m23", "5") &&
                    ObjectInfo.Name.Equals("_d.pol", StringComparison.OrdinalIgnoreCase))
                {
                    // TODO: Remove this and implement the correct logic
                    Owner.Story.Execute(new UIDisplayNoteCommand("中途不停车哦~"));
                }
            }

            try
            {
                var transform = GetGameEntity().Transform;
                var route = new CarrierRoute(ActivePal3.Profile, SceneInfo, ObjectInfo, transform.Position);
                if (route.Count < 2) yield break;
                if (ctx.InitObjectId != ObjectInfo.Id)
                {
                    transform.Position = route[route.Count - 1];
                    SaveCurrentPosition();
                    yield break;
                }

                if (route.SyncGroup)
                {
                    foreach (var other in ctx.CurrentScene.GetAllSceneObjects().Values)
                    {
                        if (other.IsActivated && other.ObjectInfo.Type == ObjectInfo.Type &&
                            other.ObjectInfo.LinkedObjectGroupId == ObjectInfo.LinkedObjectGroupId &&
                            ctx.Chain.Visit(other.ObjectInfo.Id))
                            yield return other.InteractAsync(ctx);
                    }
                }

                var movement = ctx.PlayerActorGameEntity.GetComponent<ActorMovementController>();
                var start = _platformController.Transform.Position with { Y = _platformController.GetPlatformHeight() };
                yield return movement.MoveDirectlyToAsync(start, 0, true);
                for (int i = 1; i < route.Count; i++)
                    yield return transform.MoveAsync(route[i], route.TravelTime(transform.Position, i));

                var size = _platformController.GetCollider().bounds.size;
                var player = ctx.PlayerActorGameEntity.Transform;
                var standing = player.Position;
                var exit = route.Exit(standing, size, false);
                yield return movement.MoveDirectlyToAsync(exit, 0, route.IgnoreExitObstacles);
                var gap = exit - player.Position;
                if (gap.X * gap.X + gap.Z * gap.Z >= 0.01f)
                {
                    yield return movement.MoveDirectlyToAsync(standing, 0, true);
                    for (int i = route.Count - 2; i >= 0; i--)
                        yield return transform.MoveAsync(route[i], route.TravelTime(transform.Position, i));
                    yield return movement.MoveDirectlyToAsync(route.Exit(player.Position, size, true), 0, true);
                }
                SaveCurrentPosition();
            }
            finally { _isInteractionInProgress = false; }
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
