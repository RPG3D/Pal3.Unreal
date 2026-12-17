// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------


namespace Pal3.Game.Scene.SceneObjects
{
    using System.Collections;
    using Engine.Animation;
    using Engine.Coroutine;
    using Pal3.Runtime;
    using Quaternion = global::Pal3.Presentation.Quaternion;
    using System.Collections.Generic;
    using System.Linq;
    using Command;
    using Command.Extensions;
    using Common;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Constants;
    using Core.Contract.Enums;
    using Core.DataReader.Cpk;
    using Core.DataReader.Cvd;
    using Core.DataReader.Scn;
    using Core.Utilities;
    using Data;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Engine.Extensions;
    using Rendering.Renderer;

    using Color = Core.Primitives.Color;

    public sealed class SwitchObject : SceneObject
    {


        private SceneObjectMeshCollider? _meshCollider;

        private const string INTERACTION_INDICATOR_MODEL_FILE_NAME = "g03.cvd";

        private CvdModelRenderer? _interactionIndicatorRenderer;
        private GameEntity? _interactionIndicatorGameEntity;

        public SwitchObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
        {
            if (IsActivated) return GetGameEntity();
            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            if (ObjectInfo.SwitchState == 1 && ModelType == SceneObjectModelType.CvdModel)
            {
                CvdModelRenderer cvdModelRenderer = GetCvdModelRenderer();
                cvdModelRenderer.SetCurrentTime(cvdModelRenderer.GetDefaultAnimationDuration());
            }

            if (Owner.Story.SwitchBlocks(SceneInfo, ObjectInfo))
                _meshCollider = sceneObjectGameEntity.Attach(new SceneObjectMeshCollider());

            if (!ActivePal3.IsPal3A && ObjectInfo.Times > 0 && ObjectInfo.Parameters[1] == 0)
            {
                string interactionIndicatorModelPath = FileConstants.GetGameObjectModelFileVirtualPath(
                    INTERACTION_INDICATOR_MODEL_FILE_NAME);

                Vector3 switchPosition = sceneObjectGameEntity.Transform.Position;
                _interactionIndicatorGameEntity = GameEntityFactory.Create("Switch_Interaction_Indicator",
                    sceneObjectGameEntity, worldPositionStays: false);
                _interactionIndicatorGameEntity.Transform.Position =
                    new Vector3(switchPosition.X, GetRendererBounds().max.Y + 1f, switchPosition.Z);

                CvdFile cvdFile = resourceProvider.GetGameResourceFile<CvdFile>(interactionIndicatorModelPath);
                ITextureResourceProvider textureProvider = resourceProvider.CreateTextureResourceProvider(
                    CoreUtility.GetDirectoryName(interactionIndicatorModelPath, CpkConstants.DirectorySeparatorChar));
                _interactionIndicatorRenderer = _interactionIndicatorGameEntity.Attach(new CvdModelRenderer());
                _interactionIndicatorRenderer.Init(cvdFile,
                    textureProvider,
                    tintColor);
                _interactionIndicatorRenderer.LoopAnimation();
            }

            return sceneObjectGameEntity;
        }

        public override bool IsDirectlyInteractable(float distance) =>
            IsActivated && Owner.Story.CanOperateSwitch(ObjectInfo, distance);

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            var linked = ctx.CurrentScene.GetSceneObject(ObjectInfo.LinkedObjectId);
            bool initiator = ctx.InitObjectId == ObjectInfo.Id;
            if (Owner.Story.BeginSwitch(SceneInfo, ref ObjectInfo, ctx.StartedByPlayer && initiator,
                    linked?.ObjectInfo.Type) is not { } plan) yield break;
            if (plan.Sequence == SwitchSequence.ScriptOnly)
            {
                ExecuteScriptIfAny();
                yield break;
            }

            bool focusSelf = !ActivePal3.IsPal3A && !initiator && !IsFullyVisibleToCamera();
            if (focusSelf)
            {
                yield return MoveCameraToLookAtPointAsync(GetGameEntity().Transform.Position,
                    ctx.PlayerActorGameEntity.Transform);
                CameraFocusOnObject(ObjectInfo.Id);
            }
            FlipAndSaveSwitchState();
            if (ObjectInfo.Times == 0) RemoveIndicator();

            if (plan.Inspect) Owner.Story.BeginInspection(ObjectInfo);
            PlaySfxIfAny();
            if (ModelType == SceneObjectModelType.CvdModel)
            {
                yield return GetCvdModelRenderer().PlayOneTimeAnimationAsync(true, plan.PlaybackSpeed);
                if (plan.ReleaseCollider)
                {
                    _meshCollider?.Destroy();
                    _meshCollider = null;
                }
            }
            else if (plan.RotateHalfTurn)
            {
                var transform = GetGameEntity().Transform;
                yield return transform.RotateAsync(transform.Rotation * Quaternion.Euler(0, 180, 0),
                    3f, AnimationCurveType.Sine);
                SaveCurrentYRotation();
            }
            if (plan.HideEffect) Owner.Story.Execute(new SceneActivateObjectCommand((int)ObjectInfo.EffectModelType, 0));
            if (plan.FocusLink && linked != null)
                yield return MoveCameraToLookAtPointAsync(linked.ObjectInfo.GameBoxPosition.ToEnginePosition(),
                    ctx.PlayerActorGameEntity.Transform);
            if (plan.PlayLinkSound) linked?.PlaySfxIfAny();

            if (plan.Sequence == SwitchSequence.ScriptThenLink)
            {
                ExecuteScriptIfAny();
                if (plan.DelayLink) yield return CoroutineYieldInstruction.WaitForSeconds(1);
            }
            if (plan.Sequence is SwitchSequence.ScriptThenLink or SwitchSequence.LinkThenScript)
                yield return ActivateOrInteractWithObjectIfAnyAsync(ctx, ObjectInfo.LinkedObjectId);
            if (plan.Sequence is SwitchSequence.LinkThenScript or SwitchSequence.WaitForScript)
                yield return ExecuteScriptAndWaitForFinishIfAnyAsync();

            if (plan.RefreshFlowers)
            {
                foreach (var flower in ctx.CurrentScene.GetAllSceneObjects().Values)
                {
                    if (!flower.IsActivated || flower.ObjectInfo.Type != SceneObjectType.DivineTreeFlower) continue;
                    ctx.CurrentScene.DeactivateSceneObject(flower.ObjectInfo.Id);
                    ctx.CurrentScene.ActivateSceneObject(flower.ObjectInfo.Id);
                }
            }
            if (plan.ResetAfterLink) yield return CoroutineYieldInstruction.WaitForSeconds(1);
            if (focusSelf || plan.ResetAfterLink) ResetCamera();
        }

        private void RemoveIndicator()
        {
            _interactionIndicatorRenderer?.Dispose();
            _interactionIndicatorRenderer?.Destroy();
            _interactionIndicatorRenderer = null;
            _interactionIndicatorGameEntity?.Destroy();
            _interactionIndicatorGameEntity = null;
        }

        public override void Deactivate()
        {
            _meshCollider?.Destroy();
            _meshCollider = null;
            RemoveIndicator();
            base.Deactivate();
        }
    }
}
