// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.GameSystems.Team
{
    using System;
    using System.Collections.Generic;
    using Actor.Controllers;
    using Command;
    using Command.Extensions;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Enums;
    using Engine.Core.Abstraction;
    using GamePlay;
    using Scene;

    using Quaternion = global::Pal3.Presentation.Quaternion;

    internal sealed class TeamPresentation : IDisposable,
        ICommandExecutor<TeamOpenCommand>, ICommandExecutor<TeamCloseCommand>
    {
        private readonly SceneManager _sceneManager;

        private readonly Runtime.Pal3StoryController _story;

        public TeamPresentation(Runtime.Pal3StoryController story, SceneManager sceneManager)
        {
            _story = story;
            _sceneManager = sceneManager;
            ActivePal3.Session.Executors.Register(this);
        }

        public void Dispose() => ActivePal3.Session.Executors.UnRegister(this);

        public void Execute(TeamOpenCommand command)
        {
            int playerActorId = _story.Player.GetPlayerActorId();
            GameEntity playerActor = _sceneManager.GetCurrentScene().GetActorGameEntity(playerActorId);
            int currentNavLayer = playerActor.GetComponent<ActorMovementController>().GetCurrentLayerIndex();

            Tilemap tilemap = _sceneManager.GetCurrentScene().GetTilemap();

            foreach (var (actor, angle) in _story.Team.Formation(playerActorId))
            {
                GameEntity actorEntity = _sceneManager.GetCurrentScene().GetActorGameEntity((int)actor);
                actorEntity.GetComponent<ActorController>().IsActive = true;
                Vector3 spawnPosition = playerActor.Transform.Position +
                    Quaternion.AngleAxis(angle, Vector3.UnitY) * -playerActor.Transform.Forward * 2.5f;
                TileCoord tilePosition = tilemap.GetTilePosition(spawnPosition, currentNavLayer);
                actorEntity.Transform.Position = tilemap.GetWorldPosition(tilePosition, currentNavLayer);
                ActorMovementController actorMovementController = actorEntity.GetComponent<ActorMovementController>();
                actorMovementController.SetNavLayer(currentNavLayer);
            }

            if (_story.Team.FollowLeaderLayer)
                _sceneManager.GetCurrentScene().GetActorGameEntity((int)PlayerActorId.HuaYing)
                    .GetComponent<ActorMovementController>().SetNavLayer(currentNavLayer);
        }

        public void Execute(TeamCloseCommand command)
        {
            int leader = _story.Player.GetPlayerActorId();
            if (ActivePal3.IsPal3A)
            {
                var scene = _sceneManager.GetCurrentScene();
                var origin = scene.GetActorGameEntity(leader).Transform.Position;
                foreach (var (id, entity) in scene.Controllers)
                    if (entity.IsActive)
                        _story.Team.Gather(id, Vector3.Distance(origin, entity.Transform.Position));
            }

            foreach (var (actor, _) in _story.Team.Formation(leader))
                _story.Execute(new ActorActivateCommand((int)actor, 0));
        }
    }
}
