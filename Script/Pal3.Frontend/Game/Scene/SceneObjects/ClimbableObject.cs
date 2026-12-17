// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Scene.SceneObjects
{
    using System;
    using System.Collections;
    using Actor.Controllers;
    using Common;
    using Core.Contract.Constants;
    using Core.Contract.Enums;
    using Core.DataReader.Cpk;
    using Core.DataReader.Cvd;
    using Core.DataReader.Scn;
    using Core.Primitives;
    using Core.Utilities;
    using Data;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Engine.Extensions;
    using GamePlay;
    using Rendering.Material;
    using Rendering.Renderer;

    using Bounds = global::Pal3.Presentation.Bounds;
    using Color = Core.Primitives.Color;

    public sealed class ClimbableObject : SceneObject
    {
        private const float MAX_INTERACTION_DISTANCE = 5f;

        private readonly PlayerGamePlayManager _playerGamePlayManager;

        private const string INTERACTION_INDICATOR_MODEL_FILE_NAME = "g02.cvd";

        private CvdModelRenderer _upperInteractionIndicatorRenderer;
        private CvdModelRenderer _lowerInteractionIndicatorRenderer;

        private GameEntity _upperInteractionIndicatorGameEntity;
        private GameEntity _lowerInteractionIndicatorGameEntity;

        public ClimbableObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
            _playerGamePlayManager = Owner.PlayerControl;
        }

        public override bool IsDirectlyInteractable(float distance)
        {
            return IsActivated && distance < MAX_INTERACTION_DISTANCE;
        }

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override GameEntity Activate(GameResourceProvider resourceProvider,
            Color tintColor)
        {
            if (IsActivated) return GetGameEntity();
            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            Vector3 climbablePosition = sceneObjectGameEntity.Transform.Position;
            Bounds bounds = GetRendererBounds();

            Vector3 upperPosition = new Vector3(climbablePosition.X, bounds.max.Y, climbablePosition.Z) +
                                    sceneObjectGameEntity.Transform.Forward * 0.7f;


            string indicatorModelPath = FileConstants.GetGameObjectModelFileVirtualPath(INTERACTION_INDICATOR_MODEL_FILE_NAME);
            CvdFile indicatorCvdFile = resourceProvider.GetGameResourceFile<CvdFile>(indicatorModelPath);
            ITextureResourceProvider textureProvider = resourceProvider.CreateTextureResourceProvider(
                CoreUtility.GetDirectoryName(indicatorModelPath, CpkConstants.DirectorySeparatorChar));

            // Upper indicator
            {
                _upperInteractionIndicatorGameEntity = GameEntityFactory.Create("Climbable_Interaction_Indicator_Upper",
                    sceneObjectGameEntity, worldPositionStays: false);
                _upperInteractionIndicatorGameEntity.Transform.LocalScale = new Vector3(1f, -1f, 1f);
                _upperInteractionIndicatorGameEntity.Transform.Position = upperPosition;
                _upperInteractionIndicatorRenderer = _upperInteractionIndicatorGameEntity.Attach(new CvdModelRenderer());
                _upperInteractionIndicatorRenderer.Init(indicatorCvdFile,
                    textureProvider,
                    tintColor);
                _upperInteractionIndicatorRenderer.LoopAnimation();
            }

            Vector3 lowerPosition = new Vector3(climbablePosition.X, bounds.min.Y + 1f, climbablePosition.Z) +
                                    sceneObjectGameEntity.Transform.Forward * 0.7f;

            // Lower indicator
            {
                _lowerInteractionIndicatorGameEntity = GameEntityFactory.Create("Climbable_Interaction_Indicator_Lower",
                    sceneObjectGameEntity, worldPositionStays: false);
                _lowerInteractionIndicatorGameEntity.Transform.LocalScale = new Vector3(1f, 1f, 1f);
                _lowerInteractionIndicatorGameEntity.Transform.Position = lowerPosition;
                _lowerInteractionIndicatorRenderer = _lowerInteractionIndicatorGameEntity.Attach(new CvdModelRenderer());
                _lowerInteractionIndicatorRenderer.Init(indicatorCvdFile,
                    textureProvider,
                    tintColor);
                _lowerInteractionIndicatorRenderer.LoopAnimation();
            }

            return sceneObjectGameEntity;
        }

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            if (ObjectInfo.ScriptId != ScriptConstants.InvalidScriptId)
            {
                yield return ExecuteScriptAndWaitForFinishIfAnyAsync();
                yield break;
            }

            // We should not execute further if interaction is initially
            // triggered by another object.
            if (ctx.InitObjectId != ObjectInfo.Id)
            {
                yield break;
            }

            var movement = ctx.PlayerActorGameEntity.GetComponent<ActorMovementController>();
            var entity = GetGameEntity();
            var facing = new GameBoxVector3(0, ObjectInfo.GameBoxYRotation, 0).ToEngineQuaternion() * Vector3.UnitZ;
            var route = MechanismRoutes.Climb(ctx.CurrentScene.GetTilemap(), ObjectInfo, entity.Transform.Position,
                facing, movement.GetWorldPosition().Y, movement.GetCurrentLayerIndex());
            yield return _playerGamePlayManager.ClimbAsync(entity, route, false);
        }

        public override void Deactivate()
        {
            if (_upperInteractionIndicatorRenderer != null)
            {
                _upperInteractionIndicatorRenderer.Dispose();
                _upperInteractionIndicatorRenderer.Destroy();
                _upperInteractionIndicatorRenderer = null;
            }

            if (_lowerInteractionIndicatorRenderer != null)
            {
                _lowerInteractionIndicatorRenderer.Dispose();
                _lowerInteractionIndicatorRenderer.Destroy();
                _lowerInteractionIndicatorRenderer = null;
            }

            if (_upperInteractionIndicatorGameEntity != null)
            {
                _upperInteractionIndicatorGameEntity.Destroy();
                _upperInteractionIndicatorGameEntity = null;
            }

            if (_lowerInteractionIndicatorGameEntity != null)
            {
                _lowerInteractionIndicatorGameEntity.Destroy();
                _lowerInteractionIndicatorGameEntity = null;
            }

            base.Deactivate();
        }
    }
}