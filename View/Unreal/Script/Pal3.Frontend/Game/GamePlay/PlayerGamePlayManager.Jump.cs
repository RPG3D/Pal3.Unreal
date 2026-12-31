// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.GamePlay
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.Linq;
    using Core.Contract.Constants;
    using Core.Contract.Enums;
    using Core.DataReader.Nav;
    using Core.Primitives;
    using Engine.Animation;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Engine.Coroutine;
    using Engine.Extensions;
    using Engine.Renderer;
    using Scene;
    using State;


    public partial class PlayerGamePlayManager
    {
        private const float JUMP_HEIGHT = 6f;

        private bool TryCrossRiver()
        {
            if (!TryGetRiverLanding(out TileCoord landing, out int layer)) return false;

            var movement = _playerActorMovementController;
            Vector3 position = _sceneManager.GetCurrentScene().GetTilemap().GetWorldPosition(landing, layer);
            Vector3 direction = position - movement.GetWorldPosition();
            direction.Y = 0f;
            movement.CancelMovement();
            _playerActorGameEntity.Transform.Forward = direction.UnitOrZero();
            _playerActorGameEntity.Transform.Position = position;
            _playerActorActionController.PerformAction(ActorActionType.Stand);
            return true;
        }

        public Vector3? GetRiverCrossingHint()
        {
            if (!TryGetRiverLanding(out _, out _)) return null;
            var bounds = _playerActorActionController.GetRendererBounds();
            return bounds.center + Vector3.UnitY * (bounds.extents.Y + .25f);
        }

        private bool TryGetRiverLanding(out TileCoord landing, out int layer)
        {
            landing = default;
            layer = 0;
            var scene = _sceneManager.GetCurrentScene();
            if (scene == null || _sceneManager.IsLoading || _playerActorGameEntity.IsNullOrDisposed() ||
                _story.State.GetCurrentState() != GameState.Gameplay) return false;

            layer = _playerActorMovementController.GetCurrentLayerIndex();
            TileCoord origin = _playerActorMovementController.GetTilePosition();
            return Pal3Traversal.TryRiverLanding(scene.GetTilemap(), scene.GetSceneInfo(),
                scene.ActiveJumpAreas(), origin, layer, out landing);
        }

        private int _jumpableAreaEnterCount;

        private GameEntity _jumpIndicatorGameEntity;
        private AnimatedBillboardRenderer _jumpIndicatorRenderer;

        public void PlayerActorEnteredJumpableArea()
        {
            if (_jumpIndicatorGameEntity.IsNullOrDisposed())
            {
                ISprite[] sprites = _resourceProvider.GetJumpIndicatorSprites();

                _jumpIndicatorGameEntity = GameEntityFactory.Create($"JumpIndicator",
                    _playerActorGameEntity, worldPositionStays: false);
                _jumpIndicatorGameEntity.Transform.LocalScale = new Vector3(3f, 3f, 3f);
                _jumpIndicatorGameEntity.Transform.LocalPosition = new Vector3(0f,
                    _playerActorActionController.GetActorHeight() + 1f, 0f);

                _jumpIndicatorRenderer = _jumpIndicatorGameEntity.Attach(new AnimatedBillboardRenderer());
                _jumpIndicatorRenderer.Init(sprites, 4);
            }

            if (_jumpableAreaEnterCount == 0)
            {
                _jumpIndicatorRenderer.StartAnimation(-1);
            }

            _jumpableAreaEnterCount++;
        }

        public void PlayerActorExitedJumpableArea()
        {
            _jumpableAreaEnterCount--;

            if (_jumpableAreaEnterCount == 0 && _jumpIndicatorRenderer != null)
            {
                _jumpIndicatorRenderer.StopAnimation();
            }
        }

        private bool IsPlayerActorInsideJumpableArea()
        {
            return _jumpableAreaEnterCount > 0;
        }

        private void ResetAndDisposeJumpIndicators()
        {
            _jumpableAreaEnterCount = 0;

            if (_jumpIndicatorRenderer != null)
            {
                _jumpIndicatorRenderer.StopAnimation();
                _jumpIndicatorRenderer.Destroy();
                _jumpIndicatorRenderer = null;
            }

            if (_jumpIndicatorGameEntity != null)
            {
                _jumpIndicatorGameEntity.Destroy();
                _jumpIndicatorGameEntity = null;
            }
        }

        private IEnumerator JumpAsync()
        {
            _story.State.TryGoToState(GameState.Cutscene);
            _playerActorMovementController.CancelMovement();

            Vector3 currentPosition = _playerActorMovementController.GetWorldPosition();

            GameScene currentScene = _sceneManager.GetCurrentScene();
            Tilemap tilemap = currentScene.GetTilemap();

            Vector3 jumpDirection = _playerActorGameEntity.Transform.Forward;
            var (jumpTargetPosition, jumpTargetLayer) = Pal3Traversal.JumpTarget(tilemap, ActivePal3.Profile,
                currentScene.GetSceneInfo(), currentPosition, _playerActorMovementController.GetCurrentLayerIndex(),
                jumpDirection, currentScene.IsPositionInsideJumpableArea);

            _playerActorActionController.PerformAction(ActivePal3.Profile.Actors.ActionToNameMap[ActorActionType.Jump],
                 overwrite: true, loopCount: 1);
            yield return CoroutineYieldInstruction.WaitForSeconds(0.7f);

            float xzOffset = Vector2.Distance(
                new Vector2(jumpTargetPosition.X, jumpTargetPosition.Z),
                new Vector2(currentPosition.X, currentPosition.Z));
            float startingYPosition = currentPosition.Y;
            float yOffset = jumpTargetPosition.Y - currentPosition.Y;

            yield return CoreAnimation.EnumerateValueAsync(0f, 1f, 1.1f, AnimationCurveType.Sine,
                value =>
                {
                    Vector3 calculatedPosition = currentPosition + jumpDirection * (xzOffset * value);
                    calculatedPosition.Y = startingYPosition + (0.5f - MathF.Abs(value - 0.5f)) * JUMP_HEIGHT + yOffset * value;
                    _playerActorGameEntity.Transform.Position = calculatedPosition;
                });
            yield return CoroutineYieldInstruction.WaitForSeconds(0.7f);

            _playerActorMovementController.SetNavLayer(jumpTargetLayer);

            PlayerActorTilePositionChanged(jumpTargetLayer,
                tilemap.GetTilePosition(jumpTargetPosition, jumpTargetLayer), false);

            _story.State.TryGoToState(GameState.Gameplay);
        }
    }
}
