// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Scene.SceneObjects
{
    using System.Collections;
    using Pal3.Runtime;
    using Pal3.Runtime.Navigation;
    using Common;
    using Core.Contract.Enums;
    using Core.DataReader.Scn;
    using Data;
    using Engine.Core.Abstraction;
    using Engine.Extensions;
    using global::Pal3.Presentation;
    using Rendering.Renderer;

    using Color = Core.Primitives.Color;

    public sealed class DoorObject : SceneObject
    {
        private TilemapTriggerController? _triggerController;
        private bool _isInteractionInProgress;

        private SceneObjectMeshCollider? _meshCollider;

        public DoorObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
        {
            if (IsActivated) return GetGameEntity();

            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            if (!ObjectInfo.TileMapTriggerRect.IsEmpty)
            {
                double effectiveTime = SceneTrigger.EnabledAt(ObjectInfo, GameClock.RealSeconds);
                _triggerController = sceneObjectGameEntity.Attach(new TilemapTriggerController());
                _triggerController.Init(ObjectInfo.TileMapTriggerRect, ObjectInfo.LayerIndex, effectiveTime);
                _triggerController.OnPlayerActorEntered += OnPlayerActorEntered;
            }

            var action = Owner.Story.DoorBehavior(ObjectInfo);
            if (action is DoorAction.Unlock or DoorAction.AlreadyOpen)
            {
                if (action == DoorAction.Unlock)
                {
                    _meshCollider = sceneObjectGameEntity.Attach(new SceneObjectMeshCollider());
                }
                else if (ModelType == SceneObjectModelType.CvdModel)
                {
                    var renderer = GetCvdModelRenderer();
                    renderer.SetCurrentTime(renderer.GetDefaultAnimationDuration());
                }
                else if (ModelType == SceneObjectModelType.PolModel)
                {
                    var renderer = GetPolyModelRenderer();
                    renderer.Dispose();
                    renderer.Destroy();
                }
            }

            return sceneObjectGameEntity;
        }

        private void OnPlayerActorEntered(object? sender, (int x, int y) tilePosition)
        {
            if (_isInteractionInProgress || !Owner.Story.TryEnterTrigger(SceneInfo, ref ObjectInfo)) return;
            _isInteractionInProgress = true;
            RequestForInteraction();
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            var action = Owner.Story.DoorBehavior(ObjectInfo);
            try
            {
                if (action == DoorAction.AlreadyOpen) yield break;
                if (action == DoorAction.Unlock)
                {
                    PlaySfxIfAny();
                    if (ModelType == SceneObjectModelType.PolModel)
                    {
                        var renderer = GetPolyModelRenderer();
                        renderer.Dispose();
                        renderer.Destroy();
                    }
                    else if (ModelType == SceneObjectModelType.CvdModel)
                        yield return GetCvdModelRenderer().PlayOneTimeAnimationAsync(true);
                    _meshCollider?.Destroy();
                    _meshCollider = null;
                    FlipAndSaveSwitchState();
                }
                else if (action == DoorAction.AnimateThenScript && ModelType == SceneObjectModelType.CvdModel)
                    yield return GetCvdModelRenderer().PlayAnimationAsync(2f, 1, 0.7f, true);
                yield return ExecuteScriptAndWaitForFinishIfAnyAsync();
            }
            finally { _isInteractionInProgress = false; }
        }

        public override void Deactivate()
        {
            _isInteractionInProgress = false;

            if (_triggerController != null)
            {
                _triggerController.OnPlayerActorEntered -= OnPlayerActorEntered;
                _triggerController.Destroy();
                _triggerController = null;
            }

            _meshCollider?.Destroy();
            _meshCollider = null;
            base.Deactivate();
        }
    }
}
