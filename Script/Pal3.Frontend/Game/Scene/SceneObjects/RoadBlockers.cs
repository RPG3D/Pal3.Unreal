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
            if (ObjectInfo.Parameters[4] == 1 &&
                ObjectInfo.Parameters[5] == 1)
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
            if (ObjectInfo.Parameters[4] == 1 &&
                ObjectInfo.Parameters[5] == 1)
            {
                FlipAndSaveSwitchState();

                yield return GetCvdModelRenderer().PlayOneTimeAnimationAsync(true);

                if (ObjectInfo.Parameters[2] != 0)
                {
                    UETransform transform = floorEntity.Transform;
                    float yOffset = ((float)ObjectInfo.Parameters[2]).ToEngineDistance();
                    Vector3 finalPosition = transform.Position + new Vector3(0f, -yOffset, 0f);
                    yield return transform.MoveAsync(finalPosition, 0.5f);
                    SaveCurrentPosition();
                }

                if (_meshCollider == null)
                {
                    _meshCollider = floorEntity.Attach(new SceneObjectMeshCollider());
                }
            }
            else // This is an elevator floor object
            {
                Vector3 currentPosition = floorEntity.Transform.Position;

                float lowerYPosition =
                    ((float)ObjectInfo.Parameters[0] * ObjectInfo.Parameters[4]).ToEngineYPosition();
                float upperYPosition =
                    ((float)ObjectInfo.Parameters[2] * ObjectInfo.Parameters[5]).ToEngineYPosition();

                if (SceneInfo.Is("m05", "3"))
                {
                    lowerYPosition = 0f;
                }

                float finalYPosition = lowerYPosition;

                if (MathF.Abs(currentPosition.Y - lowerYPosition) < MathF.Abs(currentPosition.Y - upperYPosition))
                {
                    finalYPosition = upperYPosition;
                }

                Vector3 toPosition = new Vector3(currentPosition.X, finalYPosition, currentPosition.Z);

                float duration = 2f;

                if (SceneInfo.Is("m06", "2"))
                {
                    duration = 0.3f;
                }

                yield return floorEntity.Transform.MoveAsync(toPosition, duration);

                SaveCurrentPosition();
            }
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
