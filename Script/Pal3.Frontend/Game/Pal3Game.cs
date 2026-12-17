// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game
{
    using System;
    using Audio;
    using Camera;
    using Core.Command;
    using Core.DataReader.Sce;
    using Data;
    using Dev;
    using Effect;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Engine.Logging;
    using GamePlay;
    using GameSystems.Caption;
    using GameSystems.Combat;
    using GameSystems.Minimap;
    using GameSystems.Rest;
    using GameSystems.Team;
    using GameSystems.WorldMap;
    using Runtime;
    using Scene;
    using Script;
    using Settings;
    using State;
    using UI;
    using global::Pal3.Presentation;
    using Video;
    using PostProcessManager = Effect.PostProcessing.PostProcessManager;

    // One UE play session. The runtime owns story state, this host owns presentation and input.
    internal sealed class Pal3Game : IPal3ScriptHost, IDisposable
    {
        internal Pal3StoryController Story { get; private set; } = null!;
        internal GameSettings Settings { get; private set; } = null!;
        internal GameResourceProvider Resources { get; private set; } = null!;
        internal SceneManager Scenes { get; private set; } = null!;
        internal CameraManager Camera { get; private set; } = null!;
        internal PlayerGamePlayManager PlayerControl { get; private set; } = null!;
        internal SaveManager Saves { get; private set; } = null!;
        internal InformationManager Information { get; private set; } = null!;
        internal CaptionRenderer Caption { get; private set; } = null!;
        internal VideoManager Video { get; private set; } = null!;
        internal WorldMapManager Map { get; private set; } = null!;
        internal TitleScene Title { get; private set; } = null!;

        // Record ownership immediately so a failed boot can unwind in reverse construction order.
        private readonly Stack<IDisposable> _owned = new();
        private T Own<T>(T item) where T : IDisposable
        {
            _owned.Push(item);
            return item;
        }

        internal void Initialize(GameEntity cameraEntity, Core.FileSystem.ICpkFileSystem files, GameSettings settings)
        {
            Settings = settings;
            var session = ActivePal3.Session;
            var input = session.Input;
            var textures = new UeTextureFactory();
            Resources = Own(new GameResourceProvider(session, files, textures, settings));

            var tasks = ActivePal3.IsPal3A
                ? Resources.GetGameResourceFile<Core.DataReader.Txt.TaskDefinitionFile>(
                    Core.Contract.Constants.FileConstants.DataScriptFolderVirtualPath + "task.txt")
                : null;
            // Preserve the existing story shortcuts until all shops and item sources are playable.
            Story = Own(session.StartStory(this,
                Resources.GetGameResourceFile<SceFile>(Core.Contract.Constants.FileConstants.SystemSceFileVirtualPath),
                Resources.GetGameResourceFile<SceFile>(Core.Contract.Constants.FileConstants.WorldMapSceFileVirtualPath),
                Resources.GetGameItemInfos(), tasks, allowMissingPlotItems: true, scriptMoneyOverride: 777777));

            Scenes = Own(new SceneManager(Resources, Story, settings, cameraEntity));
            Own(new ScriptFallbacks(Story, Scenes));
            Own(new TeamPresentation(Story, Scenes));
            Video = Own(new VideoManager(Resources, Story, input));
            var audio = Own(new AudioManager(cameraEntity, Resources, Scenes, Own(new AudioSource()), settings));
            Caption = Own(new CaptionRenderer(Resources, Story, input));
            Own(new HotelManager(Story, Scenes));
            Map = Own(new WorldMapManager(Story, Scenes, input));
            var postProcess = Own(new PostProcessManager());
            Own(new EffectManager(Resources, Story, Scenes));
            Camera = Own(new CameraManager(input, Scenes, Story,
                new global::Pal3.Presentation.Camera(), cameraEntity.Transform));
            PlayerControl = Own(new PlayerGamePlayManager(Resources, Story, input, Scenes, Camera));
            Scenes.PlayerControl = PlayerControl;
            Own(new MinimapManager(cameraEntity.Transform, Scenes, new MinimapTextureCreator(textures,
                UITheme.MinimapObstacleColor, UITheme.MinimapWallColor, UITheme.MinimapFloorColor)));
            Information = Own(new InformationManager());

            var combat = new CombatManager(Resources, Story, Camera, Scenes);
            Own(new CombatCoordinator(Resources, settings, combat, Story, audio, Scenes));
            Saves = Own(new SaveManager(Scenes, Story, Camera, audio, postProcess, Information));
            Title = Own(new TitleScene(session, Scenes, Story.State, Story.Scripts, Saves, Story.Execute));
            Title.Show();
        }

        internal void Tick(float deltaTime)
        {
            if (Scenes.IsLoading)
            {
                Scenes.TickLoad();
                return;
            }
            GameClock.Tick(deltaTime);
            Camera.AdvanceAnimations(deltaTime);

            Story.Update(deltaTime);
            if (Scenes.IsLoading) return;

            Title.Update(deltaTime);
            PlayerControl.Update(deltaTime);
        }

        /// <summary>
        /// Main game late update loop.
        /// </summary>
        internal void LateTick(float deltaTime)
        {
            if (Scenes.IsLoading) return;

            GameState currentState = Story.State.GetCurrentState();
            if (currentState != GameState.VideoPlaying &&
                currentState != GameState.Combat)
            {
                Camera.LateUpdate(deltaTime);
            }
        }

        void IPal3ScriptHost.OnUnhandledCommand(ICommand command)
        {
            if (Attribute.IsDefined(command.GetType(), typeof(SceCommandAttribute)))
                EngineLogger.LogWarning($"No command executor found for sce command: {command.GetType().Name}");
        }

        bool IPal3ScriptHost.IsSceneLoading => Scenes.IsLoading;
        bool IPal3ScriptHost.TryWaitForSceneLoad(Action ready, Action<Exception> failed) =>
            Scenes.TryWaitForLoad(ready, failed);
        void IPal3ScriptHost.ReportScriptError(string message) => EngineLogger.LogError(message);

        public void Dispose()
        {
            CoroutineScheduler.StopAll(owner: null);
            while (_owned.TryPop(out var service))
            {
                try { service.Dispose(); }
                catch (Exception error) { EngineLogger.LogError($"Disposing {service.GetType().Name}: {error}"); }
            }
        }
    }
}
