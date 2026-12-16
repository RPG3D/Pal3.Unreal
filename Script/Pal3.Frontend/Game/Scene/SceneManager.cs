// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Scene
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using Actor.Controllers;
    using Command;
    using Command.Extensions;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Constants;
    using Core.DataReader.Sce;
    using Core.DataReader.Scn;
    using Core.Utilities;
    using Data;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Engine.Extensions;
    using Engine.Logging;
    using GameSystems.Combat.Scene;
    using System.Text.Json;
    using Script;
    using Settings;
    using State;
    using global::Pal3.Presentation;

    // Progress estimates use fixed bands for the major stages, with completed
    // batches advancing the fraction within each band.
    internal readonly record struct SceneLoadStep(string TextKey, string Phase, float Progress);

    public sealed class SceneManager : IDisposable,
        ICommandExecutor<SceneLoadCommand>,
        ICommandExecutor<SceneObjectDoNotLoadFromSaveStateCommand>,
        ICommandExecutor<ResetGameStateCommand>
    {
        private readonly GameResourceProvider _resourceProvider;
        private readonly Runtime.Pal3StoryController _story;
        // Bound before the first scene loads. Player control itself needs this scene manager.
        internal GamePlay.PlayerGamePlayManager PlayerControl { private get; set; } = null!;
        private readonly GameSettings _gameSettings;
        private readonly GameEntity _cameraEntity;

        private GameEntity _currentSceneRoot;
        private GameEntity _currentCombatSceneRoot;

        private GameScene _currentGameScene;
        private CombatScene _currentCombatScene;

        private readonly HashSet<int> _sceneObjectIdsToNotLoadFromSaveState = new ();
        // Soft game-thread budget during scene transitions. Yield after the current batch completes.
        private const double LoadBudgetMs = 12;
        private SceneLoadJob? _load;

        private sealed record SceneLoadJob(IEnumerator<SceneLoadStep> Batches, Action? OnReady,
            Action<Exception>? OnFailure, Stopwatch Elapsed)
        {
            public int Frames;
            public double SlowestBatchMs;
            public string SlowestPhase = "";
            public Action? ResumeScript;
            public Action<Exception>? FailScript;
        }

        public bool IsLoading => _load != null;
        public string LoadingPhase { get; private set; } = "";
        public string LoadingTextKey { get; private set; } = "";
        public float LoadingProgress { get; private set; }
        public string? LastLoadError { get; private set; }

        public SceneManager(GameResourceProvider resourceProvider,
            Runtime.Pal3StoryController story,
            GameSettings gameSettings,
            GameEntity cameraEntity)
        {
            _resourceProvider = Requires.IsNotNull(resourceProvider, nameof(resourceProvider));
            _story = story;
            _gameSettings = Requires.IsNotNull(gameSettings, nameof(gameSettings));
            _cameraEntity = Requires.IsNotNull(cameraEntity, nameof(cameraEntity));
            ActivePal3.Session.Executors.Register(this);
        }

        public void Dispose()
        {
            CancelLoad();
            DisposeCurrentScene();
            ActivePal3.Session.Executors.UnRegister(this);
        }

        public GameScene GetCurrentScene()
        {
            return _currentGameScene;
        }

        public CombatScene GetCurrentCombatScene()
        {
            return _currentCombatScene;
        }

        public GameEntity GetSceneRootGameEntity()
        {
            if (_currentCombatSceneRoot != null)
            {
                return _currentCombatSceneRoot;
            }
            else if (_currentSceneRoot != null)
            {
                return _currentSceneRoot;
            }

            return null;
        }

        internal void LoadTitleScene(string sceneCityName, string sceneName)
        {
            foreach (var _ in LoadBatches(sceneCityName, sceneName)) { }
        }

        internal void BeginLoadScene(string city, string scene, Action? onReady = null, Action<Exception>? onFailure = null)
        {
            if (IsLoading) throw new InvalidOperationException("A PAL3 scene is already loading.");
            LastLoadError = null;
            LoadingPhase = "正在准备场景";
            LoadingTextKey = "loading.preparing";
            LoadingProgress = 0;
            _load = new SceneLoadJob(LoadBatches(city, scene).GetEnumerator(), onReady, onFailure, Stopwatch.StartNew());
        }

        internal bool TryWaitForLoad(Action onReady, Action<Exception> onFailure)
        {
            if (_load is not { } load) return false;
            load.ResumeScript += onReady;
            load.FailScript += onFailure;
            return true;
        }

        internal void TickLoad()
        {
            if (_load is not { } load) return;
            // Let the loading widget present before the first batch runs.
            if (load.Frames++ == 0) return;
            long frameStart = Stopwatch.GetTimestamp();
            try
            {
                do
                {
                    long batchStart = Stopwatch.GetTimestamp();
                    bool more = load.Batches.MoveNext();
                    double batchMs = Stopwatch.GetElapsedTime(batchStart).TotalMilliseconds;
                    if (batchMs > load.SlowestBatchMs)
                    {
                        load.SlowestBatchMs = batchMs;
                        load.SlowestPhase = more ? load.Batches.Current.Phase : "完成场景";
                    }
                    if (!more)
                    {
                        CancelLoad();
                        load.OnReady?.Invoke();
                        if (_load is { } next)
                        {
                            next.ResumeScript += load.ResumeScript;
                            next.FailScript += load.FailScript;
                        }
                        else
                        {
                            load.ResumeScript?.Invoke();
                        }
                        EngineLogger.Log($"Scene loaded across {load.Frames} frames in {load.Elapsed.ElapsedMilliseconds} ms, slowest batch {load.SlowestBatchMs:F1} ms ({load.SlowestPhase})");
                        return;
                    }
                    LoadingPhase = load.Batches.Current.Phase;
                    LoadingTextKey = load.Batches.Current.TextKey;
                    LoadingProgress = load.Batches.Current.Progress;
                } while (Stopwatch.GetElapsedTime(frameStart).TotalMilliseconds < LoadBudgetMs);
            }
            catch (Exception error)
            {
                if (ReferenceEquals(_load, load)) CancelLoad();
                LastLoadError = error.GetBaseException().Message;
                EngineLogger.LogException(error);
                try
                {
                    load.OnFailure?.Invoke(error);
                }
                finally
                {
                    load.FailScript?.Invoke(error);
                }
            }
        }

        private void CancelLoad()
        {
            var load = _load;
            _load = null;
            LoadingPhase = "";
            LoadingTextKey = "";
            LoadingProgress = 0;
            load?.Batches.Dispose();
        }

        private static readonly JsonSerializerOptions SceneLogOptions = new() { IncludeFields = true };

        private IEnumerable<SceneLoadStep> LoadBatches(string sceneCityName, string sceneName)
        {
            ScnFile scnFile = _resourceProvider.GetGameResourceFile<ScnFile>(
                ActivePal3.Profile.Files.GetScnFileVirtualPath(sceneCityName, sceneName));
            SceFile sceFile = _resourceProvider.GetGameResourceFile<SceFile>(
                ActivePal3.Profile.Files.GetSceneSceFileVirtualPath(sceneCityName));
            yield return new("loading.description", "正在读取场景描述", .04f);

            if (_currentGameScene != null) _story.Execute(new SceneLeavingCurrentSceneNotification());
            try
            {
                if (_currentSceneRoot is { } root)
                {
                    foreach (var _ in root.DestroyDescendantsInBatches())
                    {
                        yield return new("loading.unloading", "正在卸载旧场景", .08f);
                    }
                }
            }
            finally
            {
                DisposeCurrentScene(notifyLeaving: false);
            }
            yield return new("loading.unloading", "正在卸载旧场景", .14f);
            bool committed = false;
            try
            {
                _story.Execute(new ScenePreLoadingNotification(scnFile.SceneInfo));
                EngineLogger.Log($"Loading scene: {JsonSerializer.Serialize(scnFile.SceneInfo, SceneLogOptions)}");

                _currentSceneRoot = GameEntityFactory.Create($"Scene_{sceneCityName}_{sceneName}",
                    null, worldPositionStays: false);
                _currentGameScene = _currentSceneRoot.Attach(new GameScene());
                _currentGameScene.Init(_resourceProvider,
                    _story, PlayerControl,
                    _cameraEntity.Transform, _sceneObjectIdsToNotLoadFromSaveState);
                foreach (var phase in _currentGameScene.LoadBatches(scnFile, _currentSceneRoot))
                {
                    yield return phase;
                }

                _sceneObjectIdsToNotLoadFromSaveState.Clear();
                _story.Scripts.TryAddSceneScript(sceFile, $"_{sceneCityName}_{sceneName}", out var sceneScriptId);
                _story.Execute(new ScenePostLoadingNotification(scnFile.SceneInfo, sceneScriptId));
                committed = true;
            }
            finally
            {
                _sceneObjectIdsToNotLoadFromSaveState.Clear();
                if (!committed) DisposeCurrentScene(notifyLeaving: false);
            }
        }

        public CombatScene LoadCombatScene(string combatSceneName)
        {
            Stopwatch timer = Stopwatch.StartNew();

            HideCurrentScene();

            _currentCombatSceneRoot = GameEntityFactory.Create($"CombatScene_{combatSceneName}",
                null, worldPositionStays: false);

            _currentCombatScene = _currentCombatSceneRoot.Attach(new CombatScene());
            _currentCombatScene.Init(_resourceProvider, _story);
            _currentCombatScene.Load(_currentCombatSceneRoot,
                combatSceneName,
                _gameSettings.IsRealtimeLightingAndShadowsEnabled);

            EngineLogger.Log($"CombatScene loaded in {timer.ElapsedMilliseconds} ms");

            // Also a good time to collect garbage
            System.GC.Collect();

            return _currentCombatScene;
        }

        public void UnloadCombatScene()
        {
            if (_currentCombatScene != null)
            {
                _currentCombatScene.Destroy();
                _currentCombatScene = null;
            }

            if (_currentCombatSceneRoot != null)
            {
                _currentCombatSceneRoot.Destroy();
                _currentCombatSceneRoot = null;
            }

            ShowCurrentScene();
        }

        private void HideCurrentScene()
        {

            foreach (ActorMovementController movementController in
                     _currentSceneRoot.GetComponentsInChildren<ActorMovementController>())
            {
                movementController.PauseMovement();
            }

            // Move the scene root to a lower position just to be safe.
            _currentSceneRoot.Transform.LocalPosition = (-Vector3.UnitY) * 100f;
        }

        private void ShowCurrentScene()
        {
            // Move the scene root back to the original position.
            _currentSceneRoot.Transform.LocalPosition = Vector3.Zero;

            foreach (ActorMovementController movementController in
                     _currentSceneRoot.GetComponentsInChildren<ActorMovementController>())
            {
                movementController.ResumeMovement();
            }

        }

        private void DisposeCurrentScene(bool notifyLeaving = true)
        {
            bool hadScene = _currentSceneRoot != null || _currentCombatSceneRoot != null;

            if (_currentGameScene != null)
            {
                if (notifyLeaving) _story.Execute(new SceneLeavingCurrentSceneNotification());
                _currentGameScene.Destroy();
                _currentGameScene = null;
            }

            if (_currentCombatScene != null)
            {
                _currentCombatScene.Destroy();
                _currentCombatScene = null;
            }

            if (_currentCombatSceneRoot != null)
            {
                _currentCombatSceneRoot.Destroy();
                _currentCombatSceneRoot = null;
            }

            if (_currentSceneRoot != null)
            {
                _currentSceneRoot.Destroy();
                _currentSceneRoot = null;
            }

            _resourceProvider.ClearSceneCaches();
            if (hadScene) Pal3TransientAssets.CollectAfterSceneUnload();
        }

        public void Execute(SceneLoadCommand command) => BeginLoadScene(command.SceneCityName, command.SceneName);

        public void Execute(ResetGameStateCommand command)
        {
            CancelLoad();
            DisposeCurrentScene();
        }

        public void Execute(SceneObjectDoNotLoadFromSaveStateCommand command)
        {
            _sceneObjectIdsToNotLoadFromSaveState.Add(command.ObjectId);
        }
    }
}
