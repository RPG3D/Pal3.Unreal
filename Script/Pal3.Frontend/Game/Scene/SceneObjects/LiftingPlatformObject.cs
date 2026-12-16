// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Scene.SceneObjects
{
    using System.Collections;
    using Command;
    using Command.Extensions;
    using Common;
    using Core.Command;
    using Core.Contract.Enums;
    using Core.DataReader.Scn;
    using Core.Primitives;
    using Data;
    using Engine.Animation;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Engine.Extensions;
    using State;

    using Bounds = global::Pal3.Presentation.Bounds;
    using Color = Core.Primitives.Color;

    public sealed class LiftingPlatformObject : SceneObject
    {
        private const float LIFTING_ANIMATION_DURATION = 2.5f;

        private StandingPlatformController _platformController;
        private SceneObjectMeshCollider _meshCollider;

        public LiftingPlatformObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
        {
            if (IsActivated) return GetGameEntity();
            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            if (ActivePal3.IsPal3A)
            {
                if (!string.IsNullOrEmpty(ObjectInfo.DependentSceneName))
                {
                    SceneStateManager sceneStateManager = Owner.Story.SceneState;
                    if (sceneStateManager.TryGetSceneObjectStateOverride(
                            SceneInfo.CityName,
                            ObjectInfo.DependentSceneName,
                            ObjectInfo.DependentObjectId,
                            out SceneObjectStateOverride stateOverride))
                    {
                        if (stateOverride.SwitchState == 1)
                        {
                            ObjectInfo.SwitchState = 1;
                        }
                    }
                }
            }

            // Set to final position if the platform is already activated
            if (ObjectInfo.SwitchState == 1)
            {
                Vector3 position = sceneObjectGameEntity.Transform.Position;
                float gameBoxYPosition = ObjectInfo.Parameters[0];
                float finalYPosition = gameBoxYPosition.ToEngineYPosition();
                position.Y = finalYPosition;
                sceneObjectGameEntity.Transform.Position = position;
            }

            Bounds bounds = GetMeshBounds();
            // Some tweaks to the bounds to make sure actor won't stuck
            // near the edge of the platform
            bounds.size += new Vector3(0.6f, 0.2f, 0.6f);

            _platformController = sceneObjectGameEntity.Attach(new StandingPlatformController(Owner.Story.Player));
            _platformController.Init(bounds, ObjectInfo.LayerIndex);

            if (ActivePal3.IsPal3A)
            {
                if (bounds.size.Y > 1f)
                {
                    // Add a mesh collider to block the player from walking into the object
                    _meshCollider = sceneObjectGameEntity.Attach(new SceneObjectMeshCollider());
                    _meshCollider.Init(new Vector3(-0.3f, -0.8f, -0.3f));
                }
            }

            return sceneObjectGameEntity;
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            if (!ActivePal3.IsPal3A)
            {
                // Fix a bug in m22-4 where the script can interact with the platform
                // even though the platform is already activated with correct height.
                // This is to prevent the unwanted interaction triggered by the script
                // since the platform is not interactable in this scene by the player anyway.
                if (SceneInfo.Is("m22", "4"))
                {
                    yield break;
                }
            }

            if (!IsInteractableBasedOnTimesCount()) yield break;

            UETransform liftingMechanismTransform = GetGameEntity().Transform;
            Vector3 position = liftingMechanismTransform.Position;

            yield return MoveCameraToLookAtPointAsync(
                position,
                ctx.PlayerActorGameEntity.Transform);

            CameraFocusOnObject(ObjectInfo.Id);

            float gameBoxYPosition = ObjectInfo.Parameters[0];

            float finalYPosition = (ObjectInfo.SwitchState == 0 ?
                gameBoxYPosition : ObjectInfo.GameBoxPosition.Y).ToEngineYPosition();
            float yOffset = finalYPosition - position.Y;

            FlipAndSaveSwitchState();

            PlaySfxIfAny();

            bool hasObjectOnPlatform = false;
            GameEntity objectOnThePlatform = null;
            Vector3 objectOnThePlatformOriginalPosition = Vector3.Zero;

            // Set Y position of the object on the platform
            if (ObjectInfo.Parameters[2] != 0)
            {
                objectOnThePlatform = ctx.CurrentScene.GetSceneObject(ObjectInfo.Parameters[2]).GetGameEntity();
                if (!objectOnThePlatform.IsNullOrDisposed())
                {
                    hasObjectOnPlatform = true;
                    objectOnThePlatformOriginalPosition = objectOnThePlatform.Transform.Position;
                }
            }

            yield return CoreAnimation.EnumerateValueAsync(0f, yOffset, LIFTING_ANIMATION_DURATION,
                AnimationCurveType.Sine, offset =>
                {
                    liftingMechanismTransform.Position =
                        new Vector3(position.X, position.Y + offset, position.Z);

                    if (hasObjectOnPlatform && objectOnThePlatform != null)
                    {
                        objectOnThePlatform.Transform.Position = new Vector3(
                            objectOnThePlatformOriginalPosition.X,
                            objectOnThePlatformOriginalPosition.Y + offset,
                            objectOnThePlatformOriginalPosition.Z);
                    }
                });

            // Save position of the object on the platform if any
            if (hasObjectOnPlatform)
            {
                GameBoxVector3 objectGameBoxPosition = objectOnThePlatform.Transform.Position.ToGameBoxPosition();
                Owner.Story.Execute(new SceneSaveGlobalObjectPositionCommand(SceneInfo.CityName,
                        SceneInfo.SceneName,
                        ObjectInfo.Parameters[2],
                        objectGameBoxPosition.X,
                        objectGameBoxPosition.Y,
                        objectGameBoxPosition.Z));
            }

            yield return ActivateOrInteractWithObjectIfAnyAsync(ctx, ObjectInfo.LinkedObjectId);

            ResetCamera();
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
