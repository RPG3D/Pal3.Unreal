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
    using Engine.Animation;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Engine.Extensions;
    using Color = Core.Primitives.Color;
    using System;
    using Rendering.Renderer;
    using Bounds = global::Pal3.Presentation.Bounds;

    public sealed class RetractableBlockerObject : SceneObject
    {
        private SceneObjectMeshCollider _meshCollider;

        public RetractableBlockerObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
        {
            if (IsActivated) return GetGameEntity();

            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            // Add mesh collider to block player
            _meshCollider = sceneObjectGameEntity.Attach(new SceneObjectMeshCollider());

            return sceneObjectGameEntity;
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            PlaySfxIfAny();

            GameEntity blockerEntity = GetGameEntity();
            Vector3 currentPosition = blockerEntity.Transform.Position;
            float zOffset = ((float)ObjectInfo.Parameters[2]).ToEngineDistance();
            Vector3 toPosition = currentPosition + blockerEntity.Transform.Forward * -zOffset;

            yield return blockerEntity.Transform.MoveAsync(toPosition, 1.5f);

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

    public sealed class RoadElevatorOrBlockerObject : SceneObject
    {
        private StandingPlatformController _platformController;
        private SceneObjectMeshCollider _meshCollider;

        public RoadElevatorOrBlockerObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
        {
            if (IsActivated) return GetGameEntity();
            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            Bounds bounds = GetMeshBounds();
            bounds.size += new Vector3(0.6f, 0.2f, 0.6f); // Extend the bounds a little bit

            // This is a blocker object
            if (MechanismRoutes.IsBlocker(ObjectInfo))
            {
                if (ObjectInfo.SwitchState == 1 && ModelType == SceneObjectModelType.CvdModel)
                {
                    CvdModelRenderer cvdModelRenderer = GetCvdModelRenderer();
                    cvdModelRenderer.SetCurrentTime(cvdModelRenderer.GetDefaultAnimationDuration());
                    _meshCollider = sceneObjectGameEntity.Attach(new SceneObjectMeshCollider());
                }
            }
            else // This is a road elevator object
            {
                // Add a standing platform controller so that the player can stand on the floor
                _platformController = sceneObjectGameEntity.Attach(new StandingPlatformController(Owner.Story.Player));
                _platformController.Init(bounds, ObjectInfo.LayerIndex);

                // Add a mesh collider to block the player from walking into the object
                _meshCollider = sceneObjectGameEntity.Attach(new SceneObjectMeshCollider());
                _meshCollider.Init(new Vector3(-0.3f, -0.8f, -0.3f));
            }

            return sceneObjectGameEntity;
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            PlaySfxIfAny();

            GameEntity floorEntity = GetGameEntity();

            // This is a blocker object
            bool blocker = MechanismRoutes.IsBlocker(ObjectInfo);
            if (blocker)
            {
                FlipAndSaveSwitchState();
                yield return GetCvdModelRenderer().PlayOneTimeAnimationAsync(true);
            }
            var start = floorEntity.Transform.Position;
            var motion = MechanismRoutes.RoadLift(SceneInfo, ObjectInfo, start.Y);
            if (!blocker || motion.Height != start.Y)
            {
                yield return floorEntity.Transform.MoveAsync(start with { Y = motion.Height }, motion.Seconds);
                SaveCurrentPosition();
            }
            if (blocker) _meshCollider ??= floorEntity.Attach(new SceneObjectMeshCollider());
        }

        public override void Deactivate()
        {
            if (_platformController != null)
            {
                _platformController.Destroy();
                _platformController = null;
            }

            if (_meshCollider != null)
            {
                _meshCollider.Destroy();
                _meshCollider = null;
            }

            base.Deactivate();
        }
    }
}
