// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Scene.SceneObjects
{
    using System.Collections;
    using Common;
    using Core.Contract.Enums;
    using Core.DataReader.Cpk;
    using Core.DataReader.Pol;
    using Core.DataReader.Scn;
    using Core.Utilities;
    using Data;
    using Engine.Animation;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Engine.Extensions;
    using Rendering.Renderer;
    using Color = Core.Primitives.Color;
    using Quaternion = global::Pal3.Presentation.Quaternion;
    using System;
    using Bounds = global::Pal3.Presentation.Bounds;

    public sealed class RotatingWallObject : SceneObject
    {
        private SceneObjectMeshCollider _meshCollider;

        private GameEntity _subObjectGameEntity;
        private SceneObjectMeshCollider _subObjectMeshCollider;

        public RotatingWallObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
        {
            if (IsActivated) return GetGameEntity();
            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            // Add mesh collider to block player
            _meshCollider = sceneObjectGameEntity.Attach(new SceneObjectMeshCollider());
            _meshCollider.Init(new Vector3(-1f, 0f, 0f));

            // Add sub-component to the main object.
            if (ModelFileVirtualPath.EndsWith("1.pol"))
            {
                _subObjectGameEntity = GameEntityFactory.Create($"Object_{ObjectInfo.Id}_{ObjectInfo.Type}_SubObject",
                    sceneObjectGameEntity, worldPositionStays: false);

                string subObjectModelPath = ModelFileVirtualPath.Replace("1.pol", "2.pol");
                PolFile polFile = resourceProvider.GetGameResourceFile<PolFile>(subObjectModelPath);
                ITextureResourceProvider textureProvider = resourceProvider.CreateTextureResourceProvider(
                    CoreUtility.GetDirectoryName(subObjectModelPath, CpkConstants.DirectorySeparatorChar));
                PolyModelRenderer subObjectModelRenderer = _subObjectGameEntity.Attach(new PolyModelRenderer());
                subObjectModelRenderer.Render(polFile,
                    textureProvider,
                    isStaticObject: false,
                    tintColor);

                // Sub-object should block player as well, so let's add mesh collider to it
                _subObjectMeshCollider = _subObjectGameEntity.Attach(new SceneObjectMeshCollider());
                _subObjectMeshCollider.Init(new Vector3(0f, 0f, -1f));
            }

            return sceneObjectGameEntity;
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            PlaySfxIfAny();

            UETransform objectTransform = GetGameEntity().Transform;
            Quaternion rotation = objectTransform.Rotation;
            Quaternion targetRotation = rotation * Quaternion.Euler(0, -ObjectInfo.Parameters[1], 0);

            yield return objectTransform.RotateAsync(targetRotation, 2.2f, AnimationCurveType.Sine);

            SaveCurrentYRotation();
        }

        public override void Deactivate()
        {
            if (_meshCollider != null)
            {
                _meshCollider.Destroy();
                _meshCollider = null;
            }

            if (_subObjectMeshCollider != null)
            {
                _subObjectMeshCollider.Destroy();
                _subObjectMeshCollider = null;
            }

            if (_subObjectGameEntity != null)
            {
                _subObjectGameEntity.Destroy();
                _subObjectGameEntity = null;
            }

            base.Deactivate();
        }
    }

    public sealed class RotatingBridgeObject : SceneObject
    {
        private float ROTATION_ANIMATION_DURATION = 3.5f;

        private StandingPlatformController _platformController;

        public RotatingBridgeObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
        {
            if (IsActivated) return GetGameEntity();

            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            Bounds bounds = GetMeshBounds();

            if (SceneInfo.Is("m17", "3") &&
                ObjectInfo.Name.Equals("_d.pol", StringComparison.OrdinalIgnoreCase))
            {
                bounds = new Bounds
                {
                    center = new Vector3(0f, -0.5f, 0f),
                    size = new Vector3(3.5f, 1.2f, 19f),
                };
            }
            else if (SceneInfo.IsCity("m19") &&
                     ObjectInfo.Name.Equals("_a.pol", StringComparison.OrdinalIgnoreCase))
            {
                bounds = new Bounds
                {
                    center = new Vector3(0f, -0.4f, 0f),
                    size = new Vector3(3.5f, 1f, 23f),
                };
            }

            _platformController = sceneObjectGameEntity.Attach(new StandingPlatformController(Owner.Story.Player));
            _platformController.Init(bounds, ObjectInfo.LayerIndex);

            return sceneObjectGameEntity;
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            UETransform bridgeObjectTransform = GetGameEntity().Transform;

            yield return MoveCameraToLookAtPointAsync(
                bridgeObjectTransform.Position,
                ctx.PlayerActorGameEntity.Transform);

            CameraFocusOnObject(ObjectInfo.Id);

            Vector3 eulerAngles = bridgeObjectTransform.EulerAngles;
            float targetYRotation = (eulerAngles.Y  + 90f) % 360f;
            Vector3 targetRotation = new(eulerAngles.X, targetYRotation, eulerAngles.Z);

            PlaySfx("wg004");

            yield return bridgeObjectTransform.RotateAsync(Quaternion.Euler(targetRotation),
                ROTATION_ANIMATION_DURATION, AnimationCurveType.Sine);

            SaveCurrentYRotation();

            ResetCamera();
        }

        public override void Deactivate()
        {
            if (_platformController != null)
            {
                _platformController.Destroy();
                _platformController = null;
            }

            base.Deactivate();
        }
    }
}
