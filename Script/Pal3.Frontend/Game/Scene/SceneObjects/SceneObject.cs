// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Scene.SceneObjects
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.Linq;
    using Camera;
    using Command;
    using Command.Extensions;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Constants;
    using Core.Contract.Enums;
    using Core.DataReader.Cpk;
    using Core.DataReader.Cvd;
    using Core.DataReader.Pol;
    using Core.DataReader.Scn;
    using Core.Primitives;
    using Core.Utilities;
    using Data;
    using Effect;
    using Engine.Animation;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Engine.Coroutine;
    using Engine.Extensions;
    using Engine.Logging;
    using Engine.Renderer;
    using Rendering.Material;
    using Rendering.Renderer;
    using Script;
    using Script.Waiter;

    using Bounds = global::Pal3.Presentation.Bounds;
    using Color = Core.Primitives.Color;
    using Quaternion = global::Pal3.Presentation.Quaternion;

    public struct InteractionContext
    {
        public Guid CorrelationId;
        public int InitObjectId;
        public GameScene CurrentScene;
        public GameEntity PlayerActorGameEntity;
        public bool StartedByPlayer;
    }

    public abstract class SceneObject
    {
        internal const ushort INVALID_SCENE_OBJECT_ID = 0xFFFF;
        internal const byte INFINITE_TIMES_COUNT = 0xFF;

        public ScnObjectInfo ObjectInfo;
        public ScnSceneInfo SceneInfo;
        public GraphicsEffectType GraphicsEffectType { get; }
        public SceneObjectModelType ModelType { get; }

        internal bool IsActivated;
        internal string ModelFileVirtualPath;

        private IEffect _effectComponent;
        private GameEntity _sceneObjectGameEntity;

        private PolyModelRenderer _polyModelRenderer;
        private CvdModelRenderer _cvdModelRenderer;

        protected GameScene Owner { get; }
        private UETransform CameraTransform => Owner.CameraTransform;

        protected SceneObject(ScnObjectInfo objectInfo, GameScene owner, bool hasModel = true)
        {
            ObjectInfo = objectInfo;
            Owner = owner;
            SceneInfo = owner.GetSceneInfo();

            ModelFileVirtualPath = hasModel && !string.IsNullOrEmpty(objectInfo.Name) ?
                GetModelFilePath(objectInfo, SceneInfo) : string.Empty;

            ModelType = SceneObjectModelTypeResolver.GetType(
                CoreUtility.GetFileName(ModelFileVirtualPath, CpkConstants.DirectorySeparatorChar));

            GraphicsEffectType = GetEffectType(objectInfo);
        }

        private GraphicsEffectType GetEffectType(ScnObjectInfo objectInfo)
        {
            if (!objectInfo.Name.StartsWith('+')) return GraphicsEffectType.None;

            if (objectInfo.Parameters[1] == 1 && ModelType == SceneObjectModelType.CvdModel)
            {
                // Dead object
                return GraphicsEffectType.None;
            }

            return EffectTypeResolver.GetEffectByNameAndType(objectInfo.Name, objectInfo.EffectModelType);
        }

        private string GetModelFilePath(ScnObjectInfo objectInfo, ScnSceneInfo sceneInfo)
        {
            string modelFilePath = string.Empty;

            if (objectInfo.Name.StartsWith('_')) // is object model in current scene folder
            {
                modelFilePath = FileConstants.GetGameObjectModelFileVirtualPath(sceneInfo, objectInfo.Name);
            }
            else if (objectInfo.Name.StartsWith('+'))
            {
                // Special vfx effect.
            }
            else if (!objectInfo.Name.Contains('.')) // is item name
            {
                modelFilePath = FileConstants.GetGameItemModelFileVirtualPath(objectInfo.Name);
            }
            else // is object model in game object folder
            {
                modelFilePath = FileConstants.GetGameObjectModelFileVirtualPath(objectInfo.Name);
            }

            return modelFilePath;
        }

        public virtual GameEntity Activate(GameResourceProvider resourceProvider,
            Color tintColor)
        {
            if (IsActivated) return _sceneObjectGameEntity;

            _sceneObjectGameEntity = GameEntityFactory.Create($"Object_{ObjectInfo.Id}_{ObjectInfo.Type}");

            // Attach SceneObjectInfo to the GameEntity for better debuggability

            if (ModelType == SceneObjectModelType.PolModel)
            {
                PolFile polFile = resourceProvider.GetGameResourceFile<PolFile>(ModelFileVirtualPath);
                ITextureResourceProvider textureProvider = resourceProvider.CreateTextureResourceProvider(
                    CoreUtility.GetDirectoryName(ModelFileVirtualPath, CpkConstants.DirectorySeparatorChar));
                _polyModelRenderer = _sceneObjectGameEntity.Attach(new PolyModelRenderer());
                _polyModelRenderer.Render(polFile,
                    textureProvider,
                    isStaticObject: false,
                    tintColor);
            }
            else if (ModelType == SceneObjectModelType.CvdModel)
            {
                CvdFile cvdFile = resourceProvider.GetGameResourceFile<CvdFile>(ModelFileVirtualPath);
                ITextureResourceProvider textureProvider = resourceProvider.CreateTextureResourceProvider(
                    CoreUtility.GetDirectoryName(ModelFileVirtualPath, CpkConstants.DirectorySeparatorChar));
                _cvdModelRenderer = _sceneObjectGameEntity.Attach(new CvdModelRenderer());
                _cvdModelRenderer.Init(cvdFile,
                    textureProvider,
                    tintColor);

                if (ObjectInfo.Type == SceneObjectType.General)
                {
                    _cvdModelRenderer.LoopAnimation();
                }
            }

            Vector3 newPosition = ObjectInfo.GameBoxPosition.ToEnginePosition();
            Quaternion newRotation = new GameBoxVector3(
                    ObjectInfo.GameBoxXRotation,
                    ObjectInfo.GameBoxYRotation,
                    ObjectInfo.GameBoxZRotation).ToEngineQuaternion();

            _sceneObjectGameEntity.Transform.SetPositionAndRotation(newPosition, newRotation);

            _effectComponent = GraphicsEffectType switch
            {
                GraphicsEffectType.Fire => _sceneObjectGameEntity.Attach(new FireEffect()),
                GraphicsEffectType.Portal => _sceneObjectGameEntity.Attach(new PortalEffect()),
                GraphicsEffectType.Combat => _sceneObjectGameEntity.Attach(new CombatEffect()),
                _ => null
            };
            if (_effectComponent != null)
            {
                uint effectParameter = ActivePal3.IsPal3A ? (uint)ObjectInfo.Parameters[5] : ObjectInfo.EffectModelType;
                EngineLogger.Log($"Adding {GraphicsEffectType} [{effectParameter}] effect for scene object {ObjectInfo.Id}");
                _effectComponent.Init(resourceProvider, effectParameter);
            }

            IsActivated = true;
            return _sceneObjectGameEntity;
        }

        protected Bounds GetMeshBounds()
        {
            if (_polyModelRenderer != null)
            {
                return _polyModelRenderer.GetMeshBounds();
            }

            if (_cvdModelRenderer != null)
            {
                return _cvdModelRenderer.GetMeshBounds();
            }

            return new Bounds
            {
                center = Vector3.Zero,
                size = Vector3.One
            };
        }

        public Bounds GetRendererBounds()
        {
            if (_polyModelRenderer != null)
            {
                return _polyModelRenderer.GetRendererBounds();
            }

            if (_cvdModelRenderer != null)
            {
                return _cvdModelRenderer.GetRendererBounds();
            }

            return new Bounds(GetGameEntity()?.Transform.Position ?? ObjectInfo.GameBoxPosition.ToEnginePosition(),
                Vector3.One);
        }

        public CvdModelRenderer GetCvdModelRenderer()
        {
            return _cvdModelRenderer;
        }

        public PolyModelRenderer GetPolyModelRenderer()
        {
            return _polyModelRenderer;
        }

        public GameEntity GetGameEntity()
        {
            return _sceneObjectGameEntity;
        }

        public abstract bool IsDirectlyInteractable(float distance);

        public abstract bool ShouldGoToCutsceneWhenInteractionStarted();

        public abstract IEnumerator InteractAsync(InteractionContext ctx);

        /// <summary>
        /// Should be called after the child class has finished its own deactivation.
        /// </summary>
        public virtual void Deactivate()
        {
            if (!IsActivated) return;

            IsActivated = false;

            if (_effectComponent != null)
            {
                _effectComponent.Dispose();
                _effectComponent = null;
            }

            if (_polyModelRenderer != null)
            {
                _polyModelRenderer.Dispose();
                _polyModelRenderer.Destroy();
                _polyModelRenderer = null;
            }

            if (_cvdModelRenderer != null)
            {
                _cvdModelRenderer.Dispose();
                _cvdModelRenderer.Destroy();
                _cvdModelRenderer = null;
            }

            if (_sceneObjectGameEntity != null)
            {
                _sceneObjectGameEntity.Destroy();
                _sceneObjectGameEntity = null;
            }
        }

        #region Internal helpper methods

        internal void RequestForInteraction()
        {
            Owner.Story.Execute(new PlayerInteractWithObjectCommand(ObjectInfo.Id));
        }

        internal bool IsInteractableBasedOnTimesCount() =>
            Owner.Story.TryConsumeUse(SceneInfo, ref ObjectInfo);

        internal void ExecuteScriptIfAny()
        {
            if (ObjectInfo.ScriptId == ScriptConstants.InvalidScriptId) return;
            Owner.Story.Execute(new ScriptExecuteCommand((int)ObjectInfo.ScriptId));
        }

        internal IEnumerator ExecuteScriptAndWaitForFinishIfAnyAsync()
        {
            if (ObjectInfo.ScriptId == ScriptConstants.InvalidScriptId) yield break;
            var waiter = new WaitUntilScriptFinished(ScriptManager.GetScriptType(ObjectInfo.ScriptId), ObjectInfo.ScriptId);
            Owner.Story.Execute(new ScriptExecuteCommand((int)ObjectInfo.ScriptId));
            yield return waiter;
        }

        internal void PlaySfxIfAny()
        {
            if (!string.IsNullOrEmpty(ObjectInfo.SfxName))
            {
                Owner.Story.Execute(new PlaySfxCommand(ObjectInfo.SfxName, 1));
            }
        }

        internal void PlaySfx(string sfxName, int loopCount = 1)
        {
            Owner.Story.Execute(new PlaySfxCommand(sfxName, loopCount));
        }

        internal void ChangeAndSaveActivationState(bool isActivated)
        {
            Owner.Story.Execute(new SceneActivateObjectCommand(ObjectInfo.Id, isActivated ? 1 : 0));
            // Scene will receive this command and save its global activation state
            // so no need to dispatch a SceneSaveGlobalObjectActivationStateCommand here
        }

        internal void FlipAndSaveSwitchState()
        {
            ObjectInfo.SwitchState = ObjectInfo.SwitchState == 0 ? (byte) 1 : (byte) 0;
            Owner.Story.Execute(new SceneSaveGlobalObjectSwitchStateCommand(SceneInfo.CityName,
                    SceneInfo.SceneName,
                    ObjectInfo.Id,
                    ObjectInfo.SwitchState));
        }

        internal IEnumerator ActivateOrInteractWithObjectIfAnyAsync(InteractionContext ctx, ushort objectId)
        {
            if (objectId == INVALID_SCENE_OBJECT_ID) yield break;

            HashSet<int> allActivatedSceneObjects = ctx.CurrentScene.GetAllActivatedSceneObjects();

            if (!allActivatedSceneObjects.Contains(objectId))
            {
                Owner.Story.Execute(new SceneActivateObjectCommand(objectId, 1));
            }
            else
            {
                yield return ctx.CurrentScene.GetSceneObject(objectId).InteractAsync(ctx);
            }

            if (!ActivePal3.IsPal3A)
            {
                SceneObject linkedObject = ctx.CurrentScene.GetSceneObject(objectId);
                ushort nextLinkedObjectId = linkedObject.ObjectInfo.LinkedObjectId;
                if (nextLinkedObjectId != INVALID_SCENE_OBJECT_ID)
                {
                    yield return CoroutineYieldInstruction.WaitForSeconds(0.5f);
                    yield return ActivateOrInteractWithObjectIfAnyAsync(ctx, nextLinkedObjectId);
                }
            }
            else
            {
                // PAL3A has additional activation logic for chained objects
                // When all objects linked to a child object are activated, the child object will be activated
                SceneObject linkedObject = ctx.CurrentScene.GetSceneObject(objectId);
                ushort nextLinkedObjectId = linkedObject.ObjectInfo.LinkedObjectId;
                if (nextLinkedObjectId != INVALID_SCENE_OBJECT_ID)
                {
                    HashSet<int> activatedObjects = ctx.CurrentScene.GetAllActivatedSceneObjects();
                    if (ctx.CurrentScene.GetAllSceneObjects()
                        .Where(_ => _.Value.ObjectInfo.LinkedObjectId == nextLinkedObjectId)
                        .All(_ => activatedObjects.Contains(_.Key)))
                    {
                        SceneObject nextLinkedObject = ctx.CurrentScene.GetSceneObject(nextLinkedObjectId);

                        if (linkedObject.ObjectInfo.Type != nextLinkedObject.ObjectInfo.Type)
                        {
                            yield return CoroutineYieldInstruction.WaitForSeconds(1);
                            ResetCamera(); // Make sure camera is looking at the player before moving
                            yield return null; // Wait for one frame to make sure camera is reset

                            yield return MoveCameraToLookAtPointAsync(
                                nextLinkedObject.ObjectInfo.GameBoxPosition.ToEnginePosition(),
                                ctx.PlayerActorGameEntity.Transform);

                            yield return ActivateOrInteractWithObjectIfAnyAsync(ctx, nextLinkedObjectId);
                            yield return CoroutineYieldInstruction.WaitForSeconds(1);

                            ResetCamera(); // Reset again
                            yield return null; // Wait for one frame to make sure camera is reset
                        }
                        else
                        {
                            yield return ActivateOrInteractWithObjectIfAnyAsync(ctx, nextLinkedObjectId);
                        }
                    }
                }
            }
        }

        internal void ChangeAndSaveNavLayerIndex(byte layerIndex)
        {
            ObjectInfo.LayerIndex = layerIndex;
            Owner.Story.Execute(new SceneSaveGlobalObjectLayerIndexCommand(SceneInfo.CityName,
                    SceneInfo.SceneName,
                    ObjectInfo.Id,
                    layerIndex));
        }

        internal void SaveCurrentPosition()
        {
            GameBoxVector3 gameBoxPosition = _sceneObjectGameEntity.Transform.Position.ToGameBoxPosition();
            Owner.Story.Execute(new SceneSaveGlobalObjectPositionCommand(SceneInfo.CityName,
                    SceneInfo.SceneName,
                    ObjectInfo.Id,
                    gameBoxPosition.X,
                    gameBoxPosition.Y,
                    gameBoxPosition.Z));
        }

        internal void SaveCurrentYRotation()
        {
            Owner.Story.Execute(new SceneSaveGlobalObjectYRotationCommand(SceneInfo.CityName,
                    SceneInfo.SceneName,
                    ObjectInfo.Id,
                    _sceneObjectGameEntity.Transform.EulerAngles.Y.ToGameBoxYEulerAngle()));
        }

        internal IEnumerator MoveCameraToLookAtPointAsync(
            Vector3 position,
            UETransform playerActorTransform)
        {
            Owner.Story.Execute(new CameraFollowPlayerCommand(0));
            Vector3 offset = position - playerActorTransform.Position;
            Vector3 cameraCurrentPosition = CameraTransform.Position;
            Vector3 targetPosition = cameraCurrentPosition + offset;
            yield return CameraTransform.MoveAsync(targetPosition, 2f, AnimationCurveType.Sine);
        }

        internal void CameraFocusOnObject(int objectId)
        {
            Owner.Story.Execute(new CameraFollowPlayerCommand(1));
            Owner.Story.Execute(new CameraFocusOnSceneObjectCommand(objectId));
        }

        internal void ResetCamera()
        {
            Owner.Story.Execute(new CameraFollowPlayerCommand(1));
        }

        internal bool IsFullyVisibleToCamera()
        {
            if (!_sceneObjectGameEntity.IsNullOrDisposed())
            {
                foreach (StaticMeshRenderer renderer in
                         _sceneObjectGameEntity.GetComponentsInChildren<StaticMeshRenderer>())
                {
                    if (!renderer.IsVisible) return false;
                }

                return true;
            }

            return false;
        }

        #endregion
    }
}
