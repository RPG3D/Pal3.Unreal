// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Scene.SceneObjects
{
    using System.Collections;
    using Common;
    using Core.Contract.Enums;
    using Core.DataReader.Scn;
    using Data;
    using Engine.Core.Abstraction;
    using Engine.Extensions;
    using Rendering.Renderer;
    using Color = Core.Primitives.Color;
    using System;
    using Bounds = global::Pal3.Presentation.Bounds;

    public sealed class SectorBridgeObject : SceneObject
    {
        private StandingPlatformController _standingPlatformController;

        public SectorBridgeObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
        {
            if (IsActivated) return GetGameEntity();
            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            if (ObjectInfo.SwitchState == 1)
            {
                if (ModelType == SceneObjectModelType.CvdModel)
                {
                    CvdModelRenderer cvdModelRenderer = GetCvdModelRenderer();
                    cvdModelRenderer.SetCurrentTime(cvdModelRenderer.GetDefaultAnimationDuration());
                }

                _standingPlatformController = sceneObjectGameEntity.Attach(new StandingPlatformController(Owner.Story.Player));
                _standingPlatformController.Init(GetMeshBounds(), ObjectInfo.LayerIndex);
            }

            return sceneObjectGameEntity;
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            if (ObjectInfo.SwitchState == 1) yield break;

            FlipAndSaveSwitchState();

            PlaySfxIfAny();

            if (ModelType == SceneObjectModelType.CvdModel)
            {
                yield return GetCvdModelRenderer().PlayOneTimeAnimationAsync(true);
            }

            _standingPlatformController = GetGameEntity().Attach(new StandingPlatformController(Owner.Story.Player));
            _standingPlatformController.Init(GetMeshBounds(), ObjectInfo.LayerIndex);
        }

        public override void Deactivate()
        {
            if (_standingPlatformController != null)
            {
                _standingPlatformController.Destroy();
                _standingPlatformController = null;
            }

            base.Deactivate();
        }
    }

    public sealed class SwordBridgeObject : SceneObject
    {
        private const float EXTEND_LENGTH = 6f;

        private StandingPlatformController _platformController;

        public SwordBridgeObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
        {
            if (IsActivated) return GetGameEntity();

            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            Bounds bounds = GetMeshBounds();
            bounds.size += new Vector3(0.1f, 0.1f, 0.1f);
            float heightOffset = 0f;

            if (SceneInfo.IsCity("m11") &&
                ObjectInfo.Name.Equals("_t.pol", StringComparison.OrdinalIgnoreCase))
            {
                bounds = new Bounds
                {
                    center = new Vector3(0f, -0.4f, -7.5f),
                    size = new Vector3(6f, 1f, 14.5f),
                };
            }
            else if (SceneInfo.IsCity("m15") &&
                     ObjectInfo.Name.Equals("_g.pol", StringComparison.OrdinalIgnoreCase))
            {
                bounds = new Bounds
                {
                    center = new Vector3(0f, 0.5f, -0f),
                    size = new Vector3(4.5f, 2.8f, 19f),
                };
                heightOffset = -1.7f;
            }

            _platformController = sceneObjectGameEntity.Attach(new StandingPlatformController(Owner.Story.Player));
            _platformController.Init(bounds, ObjectInfo.LayerIndex, heightOffset);

            return sceneObjectGameEntity;
        }

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            PlaySfx("wg005");

            GameEntity bridgeEntity = GetGameEntity();
            bridgeEntity.Transform.Translate(new Vector3(0f, 0f, EXTEND_LENGTH));

            SaveCurrentPosition();

            yield return ActivateOrInteractWithObjectIfAnyAsync(ctx, ObjectInfo.LinkedObjectId);
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted()
        {
            return false; // Bridge can extend itself in gameplay mode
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

    public sealed class SuspensionBridgeObject : SceneObject
    {
        private StandingPlatformController _platformController;

        public SuspensionBridgeObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
        {
            if (IsActivated) return GetGameEntity();
            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            // Set to final position if the bridge is already activated
            if (ObjectInfo.Times == 0)
            {
                CvdModelRenderer cvdModelRenderer = GetCvdModelRenderer();
                cvdModelRenderer.SetCurrentTime(cvdModelRenderer.GetDefaultAnimationDuration());
                EnableStandingPlatform();
            }

            return sceneObjectGameEntity;
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            if (!IsInteractableBasedOnTimesCount()) yield break;

            bool shouldResetCamera = false;
            if (!IsFullyVisibleToCamera())
            {
                shouldResetCamera = true;
                yield return MoveCameraToLookAtPointAsync(
                    GetGameEntity().Transform.Position,
                    ctx.PlayerActorGameEntity.Transform);
                CameraFocusOnObject(ObjectInfo.Id);
            }

            PlaySfxIfAny();

            if (ModelType == SceneObjectModelType.CvdModel)
            {
                yield return GetCvdModelRenderer().PlayOneTimeAnimationAsync(true);
            }

            EnableStandingPlatform();

            if (shouldResetCamera)
            {
                ResetCamera();
            }
        }

        private void EnableStandingPlatform()
        {
            // _e.cvd
            Bounds bounds = new()
            {
                center = new Vector3(0f, -0.2f, 1.4f),
                size = new Vector3(4.5f, 0.7f, 6f),
            };

            _platformController = GetGameEntity().GetComponent<StandingPlatformController>() ?? GetGameEntity().Attach(new StandingPlatformController(Owner.Story.Player));
            _platformController.Init(bounds, ObjectInfo.LayerIndex);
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
