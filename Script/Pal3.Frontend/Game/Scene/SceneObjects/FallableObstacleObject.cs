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
    using Core.DataReader.Nav;
    using Core.DataReader.Scn;
    using Data;
    using Engine.Animation;
    using Engine.Core.Abstraction;
    using Engine.Extensions;

    using Color = Core.Primitives.Color;

    public sealed class FallableObstacleObject : SceneObject
    {
        private const float FALLING_DURATION = 1.1f;

        private SceneObjectMeshCollider _meshCollider;
        private TilemapTriggerController _triggerController;

        public FallableObstacleObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider,
            Color tintColor)
        {
            if (IsActivated) return GetGameEntity();

            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            // Add collider to block player
            _meshCollider = sceneObjectGameEntity.Attach(new SceneObjectMeshCollider());

            _triggerController = sceneObjectGameEntity.Attach(new TilemapTriggerController());
            _triggerController.Init(ObjectInfo.TileMapTriggerRect, ObjectInfo.LayerIndex);
            _triggerController.OnPlayerActorEntered += OnPlayerActorEntered;

            return sceneObjectGameEntity;
        }

        private void OnPlayerActorEntered(object sender, (int x, int y) tilePosition)
        {
            if (!IsInteractableBasedOnTimesCount()) return;
            RequestForInteraction();
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            Owner.Story.Execute(new ActorStopActionAndStandCommand(ActorConstants.PlayerActorVirtualID));

            PlaySfx("wg009");

            GameEntity obstacleEntity = GetGameEntity();

            Vector3 currentPosition = obstacleEntity.Transform.Position;

            var finalYPosition = ctx.PlayerActorGameEntity.Transform.Position.Y;
            if (ctx.CurrentScene.GetTilemap().TryGetTile(currentPosition,
                    ObjectInfo.LayerIndex,
                    out NavTile tile))
            {
                finalYPosition = tile.GameBoxYPosition.ToEngineYPosition();
            }

            yield return obstacleEntity.Transform.MoveAsync(
                new Vector3(currentPosition.X, finalYPosition, currentPosition.Z),
                FALLING_DURATION);

            SaveCurrentPosition();

            yield return ExecuteScriptAndWaitForFinishIfAnyAsync();
        }

        public override void Deactivate()
        {
            if (_meshCollider != null)
            {
                _meshCollider.Destroy();
                _meshCollider = null;
            }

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
