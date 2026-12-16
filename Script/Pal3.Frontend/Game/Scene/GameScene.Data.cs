// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Scene
{
    using System;
    using System.Collections.Generic;
    using Actor;
    using Core.Contract.Constants;
    using Core.DataReader.Cpk;
    using Core.DataReader.Cvd;
    using Core.DataReader.Lgt;
    using Core.DataReader.Nav;
    using Core.DataReader.Pol;
    using Core.DataReader.Scn;
    using Core.Utilities;
    using Data;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Engine.Logging;
    using SceneObjects;
    using State;

    public sealed partial class GameScene
    {
        private const float ACTOR_MOVEMENT_MAX_Y_DIFFERENTIAL_DEFAULT = 2.2f;
        private const float ACTOR_MOVEMENT_MAX_Y_DIFFERENTIAL_CROSS_LAYER_DEFAULT = 2f;
        private const float ACTOR_MOVEMENT_MAX_Y_DIFFERENTIAL_CROSS_PLATFORM_DEFAULT = 2f;

        private float ActorMovementMaxYDifferential;
        private float ActorMovementMaxYDifferentialCrossLayer;
        private float ActorMovementMaxYDifferentialCrossPlatform;

        private Tilemap Tilemap;
        private ScnFile ScnFile;
        private LightNode[] SceneLights = Array.Empty<LightNode>();

        private (PolFile PolFile, ITextureResourceProvider TextureProvider) ScenePolyMesh;
        private (CvdFile CvdFile, ITextureResourceProvider TextureProvider)? SceneCvdMesh;

        private readonly Dictionary<int, SceneObject> SceneObjects = new ();
        private readonly Dictionary<int, GameActor> Actors = new ();

        private IEnumerable<SceneLoadStep> LoadDataBatches(ScnFile scnFile)
        {
            ScnFile = scnFile;

            InitActorMovementMaxYDifferentialValues();
            InitMeshData();
            yield return new("loading.model", "正在读取场景模型", .20f);
            InitNavData();
            yield return new("loading.navigation", "正在读取导航数据", .24f);
            InitSceneObjectData();
            InitActorData();
            yield return new("loading.actor_data", "正在读取角色与物件数据", .28f);
        }

        private void InitActorMovementMaxYDifferentialValues()
        {
            ActorMovementMaxYDifferential = ACTOR_MOVEMENT_MAX_Y_DIFFERENTIAL_DEFAULT;
            ActorMovementMaxYDifferentialCrossLayer = ACTOR_MOVEMENT_MAX_Y_DIFFERENTIAL_CROSS_LAYER_DEFAULT;
            ActorMovementMaxYDifferentialCrossPlatform = ACTOR_MOVEMENT_MAX_Y_DIFFERENTIAL_CROSS_PLATFORM_DEFAULT;

            if (!ActivePal3.IsPal3A)
            {
                if (ScnFile.SceneInfo.Is("m10", "2"))
                {
                    ActorMovementMaxYDifferentialCrossLayer = 0.2f;
                }
            }
        }

        private void InitMeshData()
        {
            char separator = CpkConstants.DirectorySeparatorChar;
            string sceneMetadataFilePrefix = _resourceProvider.GetSceneModelPrefix(ScnFile.SceneInfo, out bool usesDayFallback);
            if (usesDayFallback)
                EngineLogger.LogWarning($"Missing night mesh for {ScnFile.SceneInfo.CityName}/{ScnFile.SceneInfo.SceneName}, using {sceneMetadataFilePrefix}.pol");

            ITextureResourceProvider sceneTextureProvider = _resourceProvider.CreateTextureResourceProvider(
                CoreUtility.GetDirectoryName(sceneMetadataFilePrefix, separator));

            PolFile polFile = _resourceProvider.GetGameResourceFile<PolFile>(sceneMetadataFilePrefix + ".pol");
            ScenePolyMesh = (polFile, sceneTextureProvider);

            // Only few of the scenes use CVD models, so we need to check first
            if (_resourceProvider.FileExists(sceneMetadataFilePrefix + ".cvd"))
            {
                CvdFile cvdFile = _resourceProvider.GetGameResourceFile<CvdFile>(sceneMetadataFilePrefix + ".cvd");
                SceneCvdMesh = (cvdFile, sceneTextureProvider);
            }

            // Some night meshes reuse the daytime light table, and vice versa.
            string path = _resourceProvider.GetSceneFilePrefix(ScnFile.SceneInfo, ".lgt", out _) + ".lgt";
            SceneLights = Array.Empty<LightNode>();
            if (_resourceProvider.FileExists(path))
            {
                try
                {
                    SceneLights = _resourceProvider.GetGameResourceFile<LgtFile>(path).LightNodes;
                }
                catch (System.IO.InvalidDataException ex)
                {
                    EngineLogger.LogWarning($"Ignoring malformed scene lights {path}: {ex.Message}");
                }
            }
            EngineLogger.Log($"[Lighting] {path} lights={SceneLights.Length}");
        }

        private void InitNavData()
        {
            var nav = _resourceProvider.GetGameResourceFile<NavFile>(
                ActivePal3.Profile.Files.GetNavFileVirtualPath(ScnFile.SceneInfo.CityName, ScnFile.SceneInfo.Model));
            Tilemap = new Tilemap(nav);
        }

        private void InitSceneObjectData()
        {
            foreach (ScnObjectInfo originalObjectInfo in ScnFile.ObjectInfos)
            {
                ScnObjectInfo objectInfo = originalObjectInfo;

                // Load scene object state from state manager if it exists
                if (!_sceneObjectIdsToNotLoadFromSaveState.Contains(objectInfo.Id) &&
                    _sceneStateManager.TryGetSceneObjectStateOverride(ScnFile.SceneInfo.CityName,
                        ScnFile.SceneInfo.SceneName, objectInfo.Id, out SceneObjectStateOverride state))
                {
                    objectInfo = state.ApplyOverrides(objectInfo);
                }

                if (SceneObjectFactory.Create(objectInfo, this, ActivePal3.IsPal3A) is { } sceneObject)
                {
                    SceneObjects[objectInfo.Id] = sceneObject;
                }
                else
                {
                    EngineLogger.LogError($"Scene object type: {objectInfo.Type} is not " +
                                          $"supported or implemented.");
                }
            }
        }

        private void InitActorData()
        {
            foreach (ScnNpcInfo npcInfo in ScnFile.NpcInfos)
            {
                Actors[npcInfo.Id] = new GameActor(_resourceProvider, Story, npcInfo);
            }

            foreach (ScnNpcInfo playerInfo in NpcInfoFactory.CreateAllPlayerActorNpcInfos())
            {
                if (!Actors.ContainsKey(playerInfo.Id))
                {
                    Actors[playerInfo.Id] = new GameActor(_resourceProvider, Story, playerInfo);
                }
            }

            if (ActivePal3.IsPal3A)
            {
                foreach (ScnNpcInfo fengYaSongInfo in NpcInfoFactory.CreateAllFengYaSongNpcInfos())
                {
                    if (!Actors.ContainsKey(fengYaSongInfo.Id))
                    {
                        Actors[fengYaSongInfo.Id] = new GameActor(_resourceProvider, Story, fengYaSongInfo);
                    }
                }
            }
        }
    }
}
