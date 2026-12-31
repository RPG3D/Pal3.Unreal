// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Scene.SceneObjects
{
    using System;
    using System.Collections;
    using Common;
    using Core.Contract.Enums;
    using Core.DataReader.Scn;
    using Data;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Engine.Extensions;
    using global::Pal3.Presentation;
    using Bounds = global::Pal3.Presentation.Bounds;
    using Color = Core.Primitives.Color;
    using Command;
    using Command.Extensions;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Constants;
    using Core.Primitives;
    using Rendering.Renderer;

    public sealed class MushroomBridgeObject : SceneObject
    {
        private const float ROTATION_DEGREES_PER_SECOND = 45f;

        private StandingPlatformController _platformController;
        private readonly Tilemap _tilemap;

        public MushroomBridgeObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
            _tilemap = Owner.GetTilemap();
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
        {
            if (IsActivated) return GetGameEntity();
            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            Bounds bounds = new()
            {
                center = new Vector3(0f, -0.5f, 0f),
                size = new Vector3(9f, 1f, 4f),
            };

            // Add a standing platform controller to make sure the player can walk on the bridge
            _platformController = sceneObjectGameEntity.Attach(new StandingPlatformController(Owner.Story.Player));
            _platformController.Init(bounds, ObjectInfo.LayerIndex);

            if (ObjectInfo.SwitchState == 1)
            {
                var turn = MechanismRoutes.Mushroom(_tilemap, ObjectInfo);
                sceneObjectGameEntity.Transform.RotateAround(turn.Center, Vector3.UnitY, turn.Degrees);
            }

            return sceneObjectGameEntity;
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            FlipAndSaveSwitchState();

            PlaySfxIfAny();

            var (centerPoint, degrees) = MechanismRoutes.Mushroom(_tilemap, ObjectInfo);
            float direction = MathF.Sign(degrees);
            float toDegrees = MathF.Abs(degrees);
            float currentDegrees = 0;

            UETransform entityTransform = GetGameEntity().Transform;

            while (currentDegrees < toDegrees)
            {
                float deltaDegrees = ROTATION_DEGREES_PER_SECOND * GameClock.DeltaTime;

                if (deltaDegrees + currentDegrees > toDegrees)
                {
                    deltaDegrees = toDegrees - currentDegrees;
                }

                entityTransform.RotateAround(centerPoint, Vector3.UnitY, deltaDegrees * direction);

                currentDegrees += deltaDegrees;
                yield return null;
            }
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

    public sealed class PiranhaFlowerObject : SceneObject
    {
        private TilemapTriggerController _triggerController;

        public PiranhaFlowerObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
        {
            if (IsActivated) return GetGameEntity();
            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            _triggerController = sceneObjectGameEntity.Attach(new TilemapTriggerController());
            _triggerController.Init(ObjectInfo.TileMapTriggerRect, ObjectInfo.LayerIndex);
            _triggerController.OnPlayerActorEntered += OnPlayerActorEntered;

            return sceneObjectGameEntity;
        }

        private void OnPlayerActorEntered(object sender, (int x, int y) tilePosition)
        {
            RequestForInteraction();
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            if (Owner.Story.BeginFlowerTransfer(ObjectInfo) is int target)
            {
                yield return GetCvdModelRenderer().PlayAnimationAsync(2f, 1, 0.5f, true);
                Owner.Story.Execute(new CameraFocusOnSceneObjectCommand(target));
                var renderer = ctx.CurrentScene.GetSceneObject(target)?.GetCvdModelRenderer();
                if (renderer != null)
                {
                    renderer.SetCurrentTime(renderer.GetDefaultAnimationDuration() * 0.80f);
                    yield return renderer.PlayAnimationAsync(-2f, 1, 1f, false);
                }
            }
            else yield return GetCvdModelRenderer().PlayAnimationAsync(1.9f, 1, 1f, true);
            Owner.Story.EndFlowerTransfer(ObjectInfo);
        }

        public override void Deactivate()
        {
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
