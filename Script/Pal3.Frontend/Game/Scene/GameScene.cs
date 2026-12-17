// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Scene
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Actor;
    using Actor.Controllers;
    using Command;
    using Command.Extensions;
    using Constants;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Constants;
    using Core.Contract.Enums;
    using Core.DataReader.Scn;
    using Core.Primitives;
    using Data;
    using Effect;
    using Engine.Animation;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Engine.Extensions;
    using Engine.Logging;
    using Engine.Renderer;
    using Engine.Utilities;
    using Rendering.Material;
    using Rendering.Renderer;
    using SceneObjects;
    using Script;
    using State;
    using global::Pal3.Presentation;
    using Color = Core.Primitives.Color;

    public sealed partial class GameScene : GameEntityScript,
        ICommandExecutor<SceneActivateObjectCommand>,
        ICommandExecutor<SceneMoveObjectCommand>,
        ICommandExecutor<SceneOpenDoorCommand>,
        ICommandExecutor<FengYaSongCommand>,
        ICommandExecutor<SceneCloseDoorCommand>,
        ICommandExecutor<SceneEnableFogCommand>,
        ICommandExecutor<ActorActivateCommand>,
        ICommandExecutor<ActorLookAtActorCommand>
    {
        private const float SCENE_CVD_ANIMATION_DEFAULT_TIMESCALE = .2f;

        private GameEntity _parent;
        private GameEntity _mesh;


        private readonly HashSet<int> _activatedSceneObjects = new ();
        private readonly Dictionary<int, ActorController> _controllers = new ();

        private HashSet<int> _sceneObjectIdsToNotLoadFromSaveState;

        private GameResourceProvider _resourceProvider;
        internal Runtime.Pal3StoryController Story { get; private set; } = null!;
        internal GamePlay.PlayerGamePlayManager PlayerControl { get; private set; } = null!;
        internal UETransform CameraTransform { get; private set; } = null!;
        private SceneStateManager _sceneStateManager => Story.SceneState;

        protected override void OnEnableGameEntity()
        {
            ActivePal3.Session.Executors.Register(this);
        }

        protected override void OnDisableGameEntity()
        {
            // Remove fog when scene is disabled
            if (RenderSettings.fog) RenderSettings.fog = false;

            ActivePal3.Session.Executors.UnRegister(this);

            _mesh?.Destroy();

            foreach (int sceneObjectId in _activatedSceneObjects)
            {
                SceneObjects[sceneObjectId].Deactivate();
            }

            foreach (var actor in _controllers.Values)
            {
                actor.Destroy();
            }

        }

        public void Init(GameResourceProvider resourceProvider,
            Runtime.Pal3StoryController story,
            GamePlay.PlayerGamePlayManager playerControl,
            UETransform cameraTransform,
            HashSet<int> sceneObjectIdsToNotLoadFromSaveState)
        {
            _resourceProvider = resourceProvider;
            Story = story;
            PlayerControl = playerControl;
            CameraTransform = cameraTransform;
            _sceneObjectIdsToNotLoadFromSaveState = sceneObjectIdsToNotLoadFromSaveState;
        }

        internal IEnumerable<SceneLoadStep> LoadBatches(ScnFile scnFile, GameEntity parent)
        {
            _parent = parent;

            foreach (var phase in LoadDataBatches(scnFile))
            {
                yield return phase;
            }

            Pal3SceneLighting.Upload(SceneLights, scnFile.SceneInfo);

            foreach (var phase in RenderMesh())
            {
                yield return phase;
            }

            yield return new("loading.arranging", "正在布置场景", .80f);

            int loadedActors = 0;
            foreach (GameActor actor in Actors.Values)
            {
                CreateActorObject(actor, Color.White, Tilemap);
                yield return new("loading.actors", "正在加载角色", .80f + .12f * ++loadedActors / Actors.Count);
            }
            foreach (var phase in InitSceneObjects())
            {
                yield return phase;
            }

            if (!ActivePal3.IsPal3A)
            {
                // Restored scene state can leave the teapot inactive while the story
                // still requires it. At this story point it must be investigable.
                if (scnFile.SceneInfo.Is("q01", "yn09") &&
                    GetSceneObject(6)?.ObjectInfo.ScriptId == 1901 &&
                    Story.Variables.Get(ScriptConstants.MainStoryVariableId) == 10201)
                {
                    ActivateSceneObject(6);
                }
            }
        }

        public ScnSceneInfo GetSceneInfo()
        {
            return ScnFile.SceneInfo;
        }

        public Tilemap GetTilemap()
        {
            return Tilemap;
        }

        public SceneObject GetSceneObject(int id)
        {
            return SceneObjects.GetValueOrDefault(id);
        }

        public HashSet<int> GetAllActivatedSceneObjects()
        {
            return _activatedSceneObjects;
        }

        public Dictionary<int, SceneObject> GetAllSceneObjects()
        {
            return SceneObjects;
        }

        public GameActor GetActor(int id)
        {
            return Actors.GetValueOrDefault(id);
        }

        internal IReadOnlyDictionary<int, ActorController> Controllers => _controllers;
        public GameEntity GetActorGameEntity(int id) => _controllers.GetValueOrDefault(id)?.GameEntity;

        internal IEnumerable<ScnObjectInfo> ActiveJumpAreas()
        {
            foreach (int id in _activatedSceneObjects)
                if (SceneObjects[id].ObjectInfo.Type == SceneObjectType.JumpableArea)
                    yield return SceneObjects[id].ObjectInfo;
        }

        public bool IsPositionInsideJumpableArea(int layerIndex, TileCoord tilePosition)
        {
            foreach (int objectId in _activatedSceneObjects)
            {
                SceneObject sceneObject = SceneObjects[objectId];
                if (sceneObject.ObjectInfo.Type == SceneObjectType.JumpableArea &&
                    layerIndex == sceneObject.ObjectInfo.LayerIndex &&
                    sceneObject.ObjectInfo.TileMapTriggerRect.IsPointInsideRect(tilePosition.X, tilePosition.Y))
                {
                    return true;
                }
            }

            return false;
        }

        private IEnumerable<SceneLoadStep> RenderMesh()
        {
            // Render mesh
            _mesh = GameEntityFactory.Create($"Mesh_{ScnFile.SceneInfo.CityName}_{ScnFile.SceneInfo.SceneName}",
                _parent, worldPositionStays: false);
            _mesh.IsStatic = true; // Scene mesh is static

            PolyModelRenderer polyMeshRenderer = _mesh.Attach(new PolyModelRenderer());
            foreach (var batch in polyMeshRenderer.RenderBatches(ScenePolyMesh.PolFile,
                ScenePolyMesh.TextureProvider,
                isStaticObject: true, // Scene mesh is static
                Color.White,
                IsWaterSurfaceOpaque()))
            {
                yield return batch.IsTexture
                    ? new("loading.textures", "正在加载场景纹理", .28f + .22f * batch.Fraction)
                    : new("loading.mesh", "正在构建场景网格", .50f + .26f * batch.Fraction);
            }

            if (SceneCvdMesh != null)
            {
                CvdModelRenderer cvdMeshRenderer = _mesh.Attach(new CvdModelRenderer());
                cvdMeshRenderer.Init(SceneCvdMesh.Value.CvdFile,
                    SceneCvdMesh.Value.TextureProvider);
                cvdMeshRenderer.LoopAnimation(SCENE_CVD_ANIMATION_DEFAULT_TIMESCALE);
                yield return new("loading.animation", "正在构建场景动画", .78f);
            }
        }

        public int SceneLightCount => SceneLights.Length;
        public int ShaderLightCount => Math.Min(SceneLightCount, LightingConstants.VertexLightCapacity);

        private IEnumerable<SceneLoadStep> InitSceneObjects()
        {
            int loadedObjects = 0;
            foreach (SceneObject sceneObject in SceneObjects.Values)
            {
                if (ShouldActivateInitially(sceneObject))
                {
                    ActivateSceneObject(sceneObject.ObjectInfo.Id);
                }
                yield return new("loading.objects", "正在加载场景物件", .92f + .07f * ++loadedObjects / SceneObjects.Count);
            }
        }

        private bool ShouldActivateInitially(SceneObject sceneObject)
        {
            int id = sceneObject.ObjectInfo.Id;
            if (!_sceneObjectIdsToNotLoadFromSaveState.Contains(id) &&
                _sceneStateManager.TryGetSceneObjectStateOverride(ScnFile.SceneInfo.CityName,
                    ScnFile.SceneInfo.SceneName, id, out SceneObjectStateOverride state) && state.IsActivated.HasValue)
                return state.IsActivated.Value;

            return sceneObject.ObjectInfo.InitActive == 1;
        }

        public void ActivateSceneObject(int id)
        {
            if (_activatedSceneObjects.Contains(id)) return;
            SceneObject sceneObject = SceneObjects[id];

            GameEntity sceneObjectGameEntity = sceneObject.Activate(_resourceProvider, Color.White);
            sceneObjectGameEntity.SetParent(_parent, worldPositionStays: false);
            _activatedSceneObjects.Add(sceneObject.ObjectInfo.Id);
        }

        public void DeactivateSceneObject(int id)
        {
            if (!_activatedSceneObjects.Contains(id)) return;
            _activatedSceneObjects.Remove(id);

            SceneObjects[id].Deactivate();
        }

        private void CreateActorObject(GameActor actor, Color tintColor, Tilemap tileMap)
        {
            if (_controllers.ContainsKey(actor.Id)) return;

            var controller = ActorFactory.CreateActor(_resourceProvider, this,
                actor,
                tileMap,
                isDropShadowEnabled: true,
                tintColor,
                ActorMovementMaxYDifferential,
                ActorMovementMaxYDifferentialCrossLayer,
                ActorMovementMaxYDifferentialCrossPlatform,
                GetAllActiveActorBlockingTilePositions);

            controller.GameEntity.SetParent(_parent, worldPositionStays: false);
            _controllers[actor.Id] = controller;
        }

        /// <summary>
        /// Get all tile positions blocked by the active actors in current scene.
        /// </summary>
        private HashSet<TileCoord> GetAllActiveActorBlockingTilePositions(int layerIndex, int[] excludeActorIds)
        {
            HashSet<TileCoord> actorTiles = [];
            foreach (var (id, actor) in _controllers)
            {
                if (excludeActorIds.Contains(id) || !actor.IsActive || actor.Movement.GetCurrentLayerIndex() != layerIndex)
                    continue;
                actorTiles.Add(actor.Movement.GetTilePosition());
            }

            HashSet<TileCoord> obstacles = new();
            foreach (TileCoord actorTile in actorTiles)
            {
                if (!Tilemap.IsTilePositionInsideTileMap(actorTile, layerIndex)) continue;

                obstacles.Add(actorTile);

                // Mark 8 tiles right next to the actor tile as obstacles
                foreach (Direction direction in DirectionUtils.AllDirections)
                {
                    TileCoord neighbourTile = actorTile + DirectionUtils.ToTileCoord(direction);
                    if (Tilemap.IsTilePositionInsideTileMap(neighbourTile, layerIndex))
                    {
                        obstacles.Add(neighbourTile);
                    }
                }
            }

            return obstacles;
        }

        private bool IsWaterSurfaceOpaque() => ActivePal3.IsPal3A
            ? ScnFile.SceneInfo.IsCity("m07") || ScnFile.SceneInfo.IsCity("m12")
            : ScnFile.SceneInfo.Is("q17", "q17");

        public void Execute(SceneActivateObjectCommand command)
        {
            if (!SceneObjects.ContainsKey(command.ObjectId)) return;

            if (command.IsActive == 1)
            {
                ActivateSceneObject(command.ObjectId);
            }
            else
            {
                DeactivateSceneObject(command.ObjectId);
            }

            // Save the activation state since it is activated/de-activated by the script
            _sceneStateManager.Execute(new SceneSaveGlobalObjectActivationStateCommand(
                ScnFile.SceneInfo.CityName,
                ScnFile.SceneInfo.SceneName,
                command.ObjectId,
                command.IsActive == 1));
        }

        public void Execute(ActorActivateCommand command)
        {
            if (!_controllers.TryGetValue(command.ActorId, out var actor)) return;
            actor.IsActive = command.IsActive == 1;
        }

        public void Execute(ActorLookAtActorCommand command)
        {
            if (!_controllers.ContainsKey(command.ActorId) ||
                !_controllers.ContainsKey(command.LookAtActorId)) return;

            if (command.ActorId == command.LookAtActorId)
            {
                EngineLogger.LogWarning($"Actor {command.ActorId} cannot look at itself");
                return;
            }

            UETransform actorTransform = _controllers[command.ActorId].Transform;
            UETransform lookAtActorTransform = _controllers[command.LookAtActorId].Transform;
            Vector3 lookAtActorPosition = lookAtActorTransform.Position;

            actorTransform.LookAt(new Vector3(
                lookAtActorPosition.X,
                actorTransform.Position.Y,
                lookAtActorPosition.Z));
        }

        public void Execute(SceneOpenDoorCommand command)
        {
            if (_activatedSceneObjects.Contains(command.ObjectId))
            {
                GameEntity sceneObjectEntity = SceneObjects[command.ObjectId].GetGameEntity();
                if (sceneObjectEntity.GetComponent<CvdModelRenderer>() is { } cvdMeshRenderer)
                {
                    cvdMeshRenderer.StartOneTimeAnimation(true);
                }
            }
            else
            {
                EngineLogger.LogError($"Scene object not found or not activated yet: {command.ObjectId}");
            }
        }

        public void Execute(SceneMoveObjectCommand command)
        {
            if (_activatedSceneObjects.Contains(command.ObjectId))
            {
                SceneObject sceneObject = SceneObjects[command.ObjectId];

                GameBoxVector3 gameBoxPositionOffset = new(
                    command.GameBoxXOffset,
                    command.GameBoxYOffset,
                    command.GameBoxZOffset);

                GameBoxVector3 originalPosition = ScnFile.ObjectInfos.First(_ => _.Id == command.ObjectId).GameBoxPosition;

                // There are some objects that moved by scene scripts right after scene load which are persisted by
                // SceneStateManager. Next time when the scene is loaded, SceneStateManager will set these objects to
                // their final position. Thus we need to ignore these particular SceneMoveObject command issued by
                // scene script. We are doing this by checking if the object current position is the same as the
                // original position + SceneMoveObjectCommand offset.
                // Example: The climbable object in PAL3 scene m08 3.
                if (sceneObject.ObjectInfo.GameBoxPosition != originalPosition &&
                    GameBoxVector3.Distance(originalPosition + gameBoxPositionOffset, sceneObject.ObjectInfo.GameBoxPosition) < 0.01f)
                {
                    // Don't do anything since this object has already been moved by the SceneStateManager
                    EngineLogger.LogWarning($"Won't move object {command.ObjectId} since it has already been " +
                                   "moved by the SceneStateManager on scene load");
                    return;
                }

                GameEntity sceneObjectEntity = sceneObject.GetGameEntity();
                Vector3 offset = gameBoxPositionOffset.ToEnginePosition();
                Vector3 toPosition = sceneObjectEntity.Transform.Position + offset;
                StartCoroutine(sceneObjectEntity.Transform.MoveAsync(toPosition, command.Duration));

                // Save the new position since it is moved by the script
                GameBoxVector3 toGameBoxPosition = toPosition.ToGameBoxPosition();
                Story.Execute(
                    new SceneSaveGlobalObjectPositionCommand(ScnFile.SceneInfo.CityName,
                        ScnFile.SceneInfo.SceneName,
                        command.ObjectId,
                        toGameBoxPosition.X,
                        toGameBoxPosition.Y,
                        toGameBoxPosition.Z));
            }
            else
            {
                EngineLogger.LogError($"Scene object not found or not activated yet: {command.ObjectId}");
            }
        }

        public void Execute(SceneCloseDoorCommand command)
        {
            if (_activatedSceneObjects.Contains(command.ObjectId))
            {
                GameEntity sceneObjectEntity = SceneObjects[command.ObjectId].GetGameEntity();
                if (sceneObjectEntity.GetComponent<CvdModelRenderer>() is { } cvdMeshRenderer)
                {
                    cvdMeshRenderer.SetCurrentTime(cvdMeshRenderer.GetDefaultAnimationDuration());
                    cvdMeshRenderer.StartOneTimeAnimation(true, timeScale: -1f);
                }
            }
            else
            {
                EngineLogger.LogError($"Scene object not found or not activated yet: {command.ObjectId}");
            }
        }

        public void Execute(SceneEnableFogCommand command)
        {
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogColor = new Color(
                command.Red / 255f,
                command.Green / 255f,
                command.Blue / 255f,
                command.Alpha).ToEngineColor();
            RenderSettings.fogStartDistance = command.StartDistance.ToEngineDistance();
            RenderSettings.fogEndDistance = command.EndDistance.ToEngineDistance();
            RenderSettings.fog = true;
        }

        public void Execute(FengYaSongCommand command)
        {
            switch (command.ModelType)
            {
                case 3:
                {
                    // Hide all existing birds
                    foreach (FengYaSongActorId actorId in Enum.GetValues(typeof(FengYaSongActorId)))
                    {
                        Story.Execute(new ActorActivateCommand((int)actorId, 0));
                    }
                    break;
                }
                case >= 0 and <= 2:
                {
                    FengYaSongActorId activeBirdActorId = command.ModelType switch
                    {
                        0 => FengYaSongActorId.Feng,
                        1 => FengYaSongActorId.Ya,
                        2 => FengYaSongActorId.Song,
                        _ => throw new ArgumentOutOfRangeException()
                    };

                    // Hide all other birds
                    foreach (FengYaSongActorId actorId in Enum.GetValues(typeof(FengYaSongActorId)))
                    {
                        if (actorId != activeBirdActorId)
                        {
                            Story.Execute(new ActorActivateCommand((int)actorId, 0));
                        }
                    }

                    var leiYuanGe = _controllers[(int)PlayerActorId.LeiYuanGe];
                    Vector3 leiYuanGePosition = leiYuanGe.Transform.Position;
                    float leiYuanGeHeight = leiYuanGe.Action
                        .GetActorHeight();

                    // Height adjustment based on bird action type
                    float yOffset = command.ActionType == 0 ? -0.23f : 0.23f;

                    var bird = _controllers[(int)activeBirdActorId];
                    bird.Transform.Position = new Vector3(leiYuanGePosition.X,
                        leiYuanGePosition.Y + leiYuanGeHeight + yOffset,
                        leiYuanGePosition.Z);
                    bird.Transform.Forward = leiYuanGe.Transform.Forward;
                    bird.IsActive = true;
                    bird.Action
                        .PerformAction(command.ActionType == 0 ? ActorActionType.Stand : ActorActionType.Walk);
                    break;
                }
            }
        }
    }
}
