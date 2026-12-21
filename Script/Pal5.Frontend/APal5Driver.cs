using System.Text.Json.Nodes;
using GameHost.Contracts;
using Pal4.Core.Formats;
using Pal5.Core.Formats;
using Pal5.Core.Game;
using Pal5.Runtime;
using System.Numerics;
using UnrealSharp;
using UnrealSharp.Attributes;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.InputCore;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.SharpDemo;
using UnrealSharp.UMG;

namespace ManagedSharpDemo;

/// <summary>PAL5 story driver: owns the Lua director, scene view and characters.</summary>
[UClass]
public partial class APal5Driver : AActor
{
    private const string LayoutFolder = "Script/Pal5.Frontend/Layouts/";

    private Pal5GameData? _data;
    private Pal5StoryController? _story;
    private Pal5ScriptContext? _context => _story?.Context;
    private Pal5LuaDirector? _director => _story?.Director;
    private Pal5TextureCache? _textures;
    private Pal5AudioPlayback? _audio;
    private Pal5MoviePlayback? _movies;
    private Pal5SceneView? _sceneView;
    private Pal5EffectView? _effects;
    private readonly Dictionary<int, ActorEntry> _npcViews = new();
    private readonly Dictionary<int, ActorEntry> _playerViews = new();
    private readonly Dictionary<(uint ModelId, int AnimationId), Pal4Animation?> _clips = new();
    private readonly Dictionary<uint, Pal5ActorMesh> _actorMeshes = new();
    private Pal5ActorStats _actorStats;
    private readonly Pal5SkinCache _skins = new();
    private Func<uint, int, int, Pal4Animation?>? _loadClip;
    private readonly HashSet<uint> _failedModels = new();
    private readonly Dictionary<string, UTexture2D> _portraits = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _portraitOrder = new();
    private AActor? _camera;
    private UCameraComponent? _cameraLens;
    private DialogView? _dialogWidget;
    private int _shownDialogRevision = -1;
    private int _dialogRefreshes, _fadeWrites;
    private float _blackOpacity, _whiteOpacity;
    private URuntimeJsonWidget? _fadeWidget;
    private URuntimeJsonWidget? _filterWidget;
    private Pal5TitleMenu? _titleMenu;
    private Pal5LuaDirector? _titleDirector;
    private Pal5ScreenEffect? _mapNameEffect;
    private Pal5ScreenEffect? _cameraSeEffect;
    private int _shownNameRevision;
    private int _shownCameraSeRevision;
    private Vector3 _titleCenter;
    private bool _titleOrbit;
    private readonly PalTouchStick _stick = new();
    private Vector2 _remoteMove;
    private float _remoteSeconds;
    private bool _manualRoad;
    // PAL5 interaction is click/tap on an NPC (or F / the HUD 交互 button when
    // one is in range). Track raw touch taps like PalTouchStick tracks drags.
    private readonly bool[] _touchWasDown = new bool[10];
    private readonly float[] _touchStartX = new float[10];
    private readonly float[] _touchStartY = new float[10];
    private readonly float[] _touchStartTime = new float[10];
    private int _nearInteractHandle = -1;
    private bool _avoidObstacles = true;
    private IEnumerator<(float Progress, string Detail)>? _titleBuild;
    private string? _titleIndexStats;
    private Vector3 _titleEye;
    private Vector3 _titleForward = -Vector3.UnitZ;
    private float _titleFov;
    private double _titleRoll;
    private FPostProcessSettings? _beforeTitle;
    private bool _titleCameraData;
    private string? _titleCameraFixed;
    private Pal5Hud? _hud;
    private readonly HudTips _tips = new();
    private Pal5ChoiceMenu? _choiceMenu;
    private Pal5PauseMenu? _pauseMenu;
    private string _hudMapName = string.Empty;
    private float _hudMapTimer;
    private Pal5LoadingScreen? _loading;
    private Pal5WeatherView? _weather;
    private bool _sceneLoading;
    private bool _storyLoadingPrepared;
    private float _loadingSceneBase;
    private float _loadingSceneScale = 0.9f;
    private const int ActorBatchSize = 8;
    private bool _actorLoading;
    private bool _dismissSceneCover;
    private float _mapSetupWait;
    private int _loadingSceneVersion;
    private UTexture2D? _filterTexture;
    private int _shownFilterId = -1;
    private AExponentialHeightFog? _fog;
    private ADirectionalLight? _sun;
    private enum ExposureMode { Retail, Adaptive, Legacy }
    private ExposureMode _exposureMode;
    private float? _exposureOverride;
    private UMaterialInstanceDynamic? _scatter;
    private bool _scatterEnabled = true;
    private bool _flareEnabled = true;
    private bool _flareAvailable;
    // PAL5 reuses the host PAL3 level, which ships its own sun/skylight/fog.
    // Those are suppressed for the session and restored to engine defaults
    // on dispose (the bindings expose only SetIntensity, no getter).
    private readonly List<ADirectionalLight> _levelSuns = new();
    private readonly List<ASkyLight> _levelSkies = new();
    private readonly List<AExponentialHeightFog> _levelFogs = new();
    private readonly List<AActor> _levelAtmospheres = new();
    private readonly List<AStaticMeshActor> _levelMeshes = new();
    private bool _levelLightingSuppressed;

    private int _shownSceneVersion = -1;
    /// <summary>Automation: advance dialogues immediately (pause menu does not use this).</summary>
    private bool _autoDialog;
    private bool _started;
    private bool _returnToLauncher;
    private bool _capturePaused;
    private float _elapsed;
    private bool _diag;
    private float _diagSeconds;

    public bool ReturnToLauncherRequested => _returnToLauncher;

    public override void BeginPlay()
    {
        base.BeginPlay();
        // Keep the capture hotkey available when the world clock is stopped.
        TickableWhenPaused = true;
    }

    public override void Tick(float deltaTime)
    {
        base.Tick(deltaTime);
        if (!_started || _director == null || _context == null) return;
        bool sampleStory = Pal.UI.PerformanceProfileHost.Details;
        long storyStart = sampleStory ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        double storyDirector = 0, storyActors = 0, storyCamera = 0, storyWorld = 0;
        try
        {
            if (_capturePaused && !UGameplayStatics.IsGamePaused()) _capturePaused = false;
            if (UGameplayStatics.GetPlayerController(0)?.WasInputKeyJustPressed(Keys.P) == true &&
                (_capturePaused || CanFreeze()))
            {
                SetCapturePause(!_capturePaused);
                return;
            }
            if (_capturePaused || UGameplayStatics.IsGamePaused()) return;
            float dt = Math.Min(deltaTime, 0.1f);
            _elapsed += dt;
            _tips.Tick(dt, _story?.Battle != null || _titleBuild != null || _titleMenu != null || _pauseMenu != null ||
                _sceneLoading || _actorLoading || _loading != null || _context.MoviePlaying ||
                _context.IsChoiceOpen || _context.FadeAlpha >= 1f);
            if (_diag)
            {
                _diagSeconds += deltaTime;
                if (deltaTime > 0.5f || _diagSeconds >= 1f)
                {
                    _diagSeconds = 0f;
                    var player = _context.Players.TryGetValue(_context.MainPlayerId, out var leader)
                        ? leader.Position : Vector3.Zero;
                    Console.WriteLine(
                        $"[PAL5DIAG] t={_elapsed:F2} rawDt={deltaTime:F3} map={_context.Scene?.MapId} " +
                        $"sceneVer={_context.SceneVersion}/{_shownSceneVersion} loading={_sceneLoading} " +
                        $"cover={_dismissSceneCover} actorLoad={_actorLoading} canExplore={_context.CanExplore} " +
                        $"control={_context.PlayerControlled} finished={_context.Finished} controlInput={_context.CanExplore} " +
                        $"eye={_context.CameraEye.X:0},{_context.CameraEye.Y:0},{_context.CameraEye.Z:0} " +
                        $"look={_context.CameraLook.X:0},{_context.CameraLook.Y:0},{_context.CameraLook.Z:0} " +
                        $"player={player.X:0},{player.Y:0},{player.Z:0} stats=[{_actorStats}]");
                }
            }
            if (_warmingScene)
            {
                if (!WaitForFirstView())
                {
                    _warmingScene = false;
                    RevealScene();
                }
                return;
            }
            if (_titleBuild != null)
            {
                if (_warmStart == 0) UpdateTitleCamera(dt);
                UpdateCamera(dt);
                SyncOverlays(dt);
                StepTitleLoading();
                _audio?.Tick(dt);
                return;
            }

            if (_pauseMenu != null)
            {
                TickPauseMenu();
                _audio?.Tick(dt);
                return;
            }

            if (_titleMenu != null)
            {
                TickTitleActors(dt);
                _audio?.Tick(dt);
                UpdateTitleCamera(dt);
                UpdateCamera(dt);
                // Keep the fade/letterbox layers in sync on the title path;
                // otherwise their authored opaque defaults stay on screen.
                SyncOverlays(dt);
                TickTitleMenu();
                return;
            }

            if (CanOpenMenu && PauseRequested())
            {
                OpenPause();
                return;
            }

            if (_sceneLoading)
            {
                StepSceneLoading(dt);
                _audio?.Tick(dt);
                return;
            }

            // Resume map setup once. The resulting NPC list must stay
            // stable while meshes are built behind the loading screen.
            // The last resume clears MapScriptRunning before returning. A cutscene
            // may already have revealed the map with only its temporary cast.
            bool resumingMap = _director.MapScriptRunning;
            long directorStart = sampleStory ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            if (!_actorLoading && _story?.Battle == null) _director.Update(dt);
            storyDirector = StoryElapsedMs(directorStart);
            if (TickBattle(dt)) return;
            SyncChoiceMenu();
            if (resumingMap && !_dismissSceneCover && _context.SceneVersion == _shownSceneVersion &&
                _context.Scene is { } currentScene && NeedsActorBatch())
            {
                // Keep the existing scene and reuse the staged DDS/skin path.
                // Otherwise every pending GPU job also builds a CPU mesh this frame.
                _dismissSceneCover = true;
                _mapSetupWait = 0;
                _loadingSceneScale = 0;
                _loading ??= Pal5LoadingScreen.Create(_data!, currentScene);
                if (_diag)
                    Console.WriteLine($"[PAL5DIAG] staged map actors map={currentScene.MapId} npcs={_context.Npcs.Count}");
            }
            // RC fast-forward can finish a script before its new scene is
            // built. Never enqueue a follow-up during that handoff.
            if (!_dismissSceneCover && _context.SceneVersion == _shownSceneVersion && !_actorLoading)
            {
                AutoSave();
                if (!TickPlayerControl(dt) && _story!.AdvanceStory(dt) is uint script)
                    UnrealSharp.Log.UnrealLogger.Log("Pal5", $"[pal5] auto script {script} started");
            }
            _audio?.Tick(dt);
            if (_context.MoviePlaying && _movies != null && !_movies.Tick()) _context.EndMovie();
            // NewGame can wait on a fade/movie before selecting its first
            // map. The old title view is not a completed gameplay scene.
            if (_context.Scene == null)
            {
                SyncOverlays(dt);
                return;
            }
            if (_context.SceneVersion != _shownSceneVersion)
            {
                BeginSceneLoad();
                StepSceneLoading(dt);
                return;
            }

            // A map.Change defers the new map's initialization script until
            // the story script returns. Keep the loading cover up for that
            // resume so the first revealed frame already has the map's NPCs,
            // events and camera instead of flashing the previous map's view.
            if (_dismissSceneCover && !_actorLoading && _director.MapScriptRunning)
            {
                _mapSetupWait += deltaTime;
                if (_mapSetupWait < 2f)
                {
                    _loading?.SetProgress(_loadingSceneScale, "正在初始化场景");
                    return;
                }
                if (_diag)
                    Console.WriteLine($"[PAL5DIAG] map script wait timeout map={_context.Scene?.MapId}");
            }
            else if (!_director.MapScriptRunning) _mapSetupWait = 0f;

            long actorStart = sampleStory ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            bool actorsReady = SyncActors();
            storyActors = StoryElapsedMs(actorStart);
            if (!actorsReady)
            {
                _actorLoading = true;
                int total = _context.Npcs.Count + _context.Players.Count;
                int built = _npcViews.Count + _playerViews.Count;
                float progress = _loadingSceneScale + (0.99f - _loadingSceneScale) * built / Math.Max(1, total);
                _loading?.SetProgress(progress, $"场景角色 {built}/{total}");
                return;
            }
            _actorLoading = false;
            if (_dismissSceneCover) _context.SnapFollowCamera();
            long worldStart = sampleStory ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            _effects?.Tick(_context, dt);
            storyWorld = StoryElapsedMs(worldStart);
            long cameraStart = sampleStory ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            UpdateCamera(dt);
            storyCamera = StoryElapsedMs(cameraStart);
            SyncOverlays(dt);
            if (_dismissSceneCover)
            {
                if (_diag)
                {
                    var leader = _context.Players.TryGetValue(_context.MainPlayerId, out var current)
                        ? current.Position : Vector3.Zero;
                    Console.WriteLine(
                        $"[PAL5DIAG] reveal map={_context.Scene?.MapId} eye={_context.CameraEye.X:0},{_context.CameraEye.Y:0},{_context.CameraEye.Z:0} " +
                        $"look={_context.CameraLook.X:0},{_context.CameraLook.Y:0},{_context.CameraLook.Z:0} " +
                        $"player={leader.X:0},{leader.Y:0},{leader.Z:0} npcs={_context.Npcs.Count} stats=[{_actorStats}]");
                }
                _warmingScene = WaitForFirstView();
                if (!_warmingScene) RevealScene();
            }
            if (!sampleStory) return;
            double totalMs = StoryElapsedMs(storyStart);
            double storyHud = Math.Max(0, totalMs - storyDirector - storyActors - storyCamera - storyWorld);
            Pal.UI.PerformanceProfileHost.RecordStory(storyDirector, storyActors, storyCamera, storyWorld, storyHud);
        }
        catch (Exception error)
        {
            UnrealSharp.Log.UnrealLogger.LogError("Pal5", $"[pal5] tick failed: {error}");
        }
    }

    private static double StoryElapsedMs(long start) => start == 0 ? 0 :
        (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    public override void EndPlay(EEndPlayReason endPlayReason)
    {
        DisposeSession();
        base.EndPlay(endPlayReason);
    }

    internal void StartStory(Pal5GameData data, bool forceTitle = false)
    {
        DisposeSession();
        _data = data;
        _audio = new Pal5AudioPlayback(_data);
        _movies = new Pal5MoviePlayback(_data);
        _saves = new Pal5SaveStore(data);
        _story = new Pal5StoryController(data, _saves) { InteractiveBattles = true };
        _volumes = _saves.ReadAudio();
        ApplyVolumes(false);
        BindStoryEvents();
        float.TryParse(Environment.GetEnvironmentVariable("PAL5_AUTO_DIALOG_SECONDS"),
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture,
            out float seconds);
        _story.DialogSeconds = seconds;
        _autoDialog = Environment.GetEnvironmentVariable("PAL5_AUTO_DIALOG") == "1";
        if (Environment.GetEnvironmentVariable("PAL5_AUTO_DIALOGUE") is { Length: > 0 } autoDialogue)
            _story.AutoDialogue = autoDialogue == "1" || string.Equals(autoDialogue, "true", StringComparison.OrdinalIgnoreCase);
        string? storyMode = Environment.GetEnvironmentVariable("PAL5_AUTO_STORY");
        _story.SetAutoStory(storyMode == "1");
        ResetExposure();
        SpawnCamera();
        CreateOverlays();
        _hud = Pal5Hud.Create(data);
        _weather = new Pal5WeatherView(this);
        _started = true;
        // Automation (PAL5_AUTO_STORY=0) drives scripts directly and must not
        // block on the interactive title menu.
        if (forceTitle || storyMode != "0")
        {
            StartTitleScene();
        }
        UnrealSharp.Log.UnrealLogger.Log("Pal5", $"[pal5] story started from {_data.Vfs.Root}");
    }

    private void BindStoryEvents()
    {
        _context!.MessageRequested += runs =>
        {
            if (_director!.FastForward) return;
            var markup = new System.Text.StringBuilder();
            foreach (var run in runs) Pal.UI.RichTextMarkup.Append(markup, run.Text, run.Rgb);
            _tips.Enqueue(markup.ToString());
        };
        _context.MovieRequested += id =>
        {
            // The opening CG is 136 MiB of Bink 1; conversion is opt-in until
            // the cached MP4 path has been validated on a clean machine.
            if (Environment.GetEnvironmentVariable("PAL5_PLAY_CG") == "1") _movies!.Play(id);
            else _context.EndMovie();
        };
        _context.MusicRequested += (id, volume) => _audio!.PlayMusic(id, volume);
        _context.MusicFadeInRequested += milliseconds => _audio!.FadeIn(milliseconds);
        _context.MusicFadeOutRequested += milliseconds => _audio!.FadeOut(milliseconds);
        _context.SoundRequested += (id, volume) => _audio!.PlaySound(id, volume);
        _context.SoundLoopRequested += (id, volume) => _audio!.PlaySoundLoop(id, volume);
        _context.SceneChanged += _audio!.StopLoop;
        _context.VoiceRequested += stringId =>
        {
            if (!_director!.FastForward) _audio!.PlayVoice(stringId);
        };
        _context.VoiceStopRequested += _audio!.StopVoice;
    }

    private void SpawnCamera()
    {
        _camera = UObject.SpawnActor(
            actorType: new TSubclassOf<AActor>(typeof(AActor)),
            spawnTransform: default,
            spawnMethod: ESpawnActorCollisionHandlingMethod.AlwaysSpawn)
            ?? throw new InvalidOperationException("Cannot spawn PAL5 camera actor.");
        _cameraLens = _camera.AddComponentByClass<UCameraComponent>(false, new FTransform());
        _cameraLens.OverrideAspectRatioAxisConstraint = true;
        _cameraLens.AspectRatioAxisConstraint = EAspectRatioAxisConstraint.AspectRatio_MaintainYFOV;
        _cameraLens.FieldOfView = _context!.CameraFieldOfView;
        FPostProcessSettings display = _cameraLens.PostProcessSettings;
        // Map lighting configures metering after the camera has spawned.
        bool hdr = Environment.GetEnvironmentVariable("PAL5_HDR") != "0";
        display.Override_ToneCurveAmount = true;
        display.ToneCurveAmount = hdr ? 1 : 0;
        display.Override_ExpandGamut = true;
        display.ExpandGamut = 0;
        display.Override_BlueCorrection = true;
        display.BlueCorrection = 0.6f;
        // Match the softer dark end of the retail HDR curve. Leave the
        // highlights and per-map exposure independent of this correction.
        if (hdr)
        {
            display.Override_ColorGamma = true;
            display.ColorGamma = new FVector4(1, 1, 1, 1.06f);
            display.Override_ColorContrast = true;
            display.ColorContrast = new FVector4(1, 1, 1, 0.92f);
            display.Override_ColorSaturation = true;
            display.ColorSaturation = new FVector4(1, 1, 1, 0.90f);
        }
        display.Override_AutoExposureMethod = true;
        display.MeteringMode = EAutoExposureMethod.AEM_Manual;
        display.Override_AutoExposureApplyPhysicalCameraExposure = true;
        display.ApplyPhysicalCameraExposure = false;
        display.Override_AutoExposureBias = true;
        display.ExposureCompensation = 0.35f;
        display.Override_BloomIntensity = true;
        display.BloomIntensity = hdr ? 0.6f : 0f;
        display.Override_BloomThreshold = true;
        display.BloomThreshold = 0.35f;
        display.Override_LocalExposureHighlightContrastScale = true;
        display.HighlightContrast = 1;
        display.Override_LocalExposureShadowContrastScale = true;
        display.ShadowContrast = 1;
        display.Override_VignetteIntensity = true;
        display.VignetteIntensity = 0;
        _cameraLens.PostProcessSettings = display;
        _cameraLens.PostProcessBlendWeight = 1;
        UGameplayStatics.GetPlayerController(0)?.SetViewTargetWithBlend(_camera, 0f);
    }

    private void CreateOverlays()
    {
        _shownDialogRevision = -1;
        _dialogRefreshes = _fadeWrites = 0;
        _blackOpacity = _whiteOpacity = 0f;
        try
        {
            // Above the HUD (101): the dialog root's transparent click area
            // receives direct clicks/taps to advance without a separate button.
            _dialogWidget = DialogView.Create(110);
        }
        catch (Exception error)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] dialog layout missing: {error.Message}");
        }

        try
        {
            _filterWidget = URuntimeJsonWidgetLibrary.CreateJsonWidgetFromFile(
                LayoutFolder + "Pal5Filter.json", 90, false);
            _filterWidget?.SetElementVisible("filter", false);
            UnrealSharp.Log.UnrealLogger.Log("Pal5", $"[pal5] filter widget={_filterWidget != null}");
        }
        catch (Exception error)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] filter layout missing: {error.Message}");
        }

        if (Environment.GetEnvironmentVariable("PAL5_DISABLE_FADE") != "1")
        {
            try
            {
                // m001_4 starts with voices over black. Fade the world and HUD
                // (up to 105), keeping dialogue (110) and CG (125) visible.
                _fadeWidget = URuntimeJsonWidgetLibrary.CreateJsonWidgetFromFile(
                    LayoutFolder + "Pal5Fade.json", 108, false);
                // Both borders are opaque until the first overlay sync.
                _fadeWidget?.SetElementRenderOpacity("fade", 0f);
                _fadeWidget?.SetElementRenderOpacity("fade_white", 0f);
            }
            catch (Exception error)
            {
                UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] fade layout missing: {error.Message}");
            }
        }
    }

    private void BeginSceneLoad()
    {
        if (_data == null || _context?.Scene is not { } scene) return;
        ReleaseBattleView();
        _mapNameEffect?.Dispose();
        _mapNameEffect = null;
        _cameraSeEffect?.Dispose();
        _cameraSeEffect = null;
        _shownCameraSeRevision = _context.CameraSeRevision;
        _loadingSceneVersion = _context.SceneVersion;
        _actorLoading = false;
        foreach (ActorEntry entry in _npcViews.Values) entry.Dispose();
        foreach (ActorEntry entry in _playerViews.Values) entry.Dispose();
        _npcViews.Clear();
        _playerViews.Clear();
        _failedModels.Clear();
        _effects?.Dispose();
        _effects = null;
        _textures?.Dispose();
        _sceneView ??= new Pal5SceneView(this);
        _textures = _sceneView.CreateActorCache(scene);
        _effects = new Pal5EffectView(this, _textures, _data);

        // .env Ambient is authored as an RGB ambience; MapInfo Ambient/PreLit
        // are per-map scalars. The original terrain shader adds MapInfo
        // Ambient to the sun term and multiplies by the baked vertex color.
        float ambientScale = ConfigureSurfaceAmbient(scene);

        // A direct story point already created a loading screen for this map;
        // keep it alive across the phase switch instead of flashing a new 0% UI.
        bool reuseStoryLoading = _storyLoadingPrepared && _loading != null && _loading.MapId == scene.MapId;
        if (!reuseStoryLoading)
        {
            _loading?.Dispose();
            _loading = Pal5LoadingScreen.Create(_data, scene);
            _loadingSceneBase = 0f;
            _loadingSceneScale = 0.9f;
        }
        _storyLoadingPrepared = false;
        _titleIndexStats = null;
        _sceneView.BeginBuild(_data, scene, ambientScale);
        _hudMapName = _data.Config.MapName(scene.MapId) ?? scene.Info?.DisplayName ?? scene.Name;
        _hudMapTimer = 6f;
        SuppressLevelLighting();
        ApplyFog(scene);
        ApplyLighting(scene);
        ConfigureExposure(scene.Info);
        ConfigureScatter(scene);
        _clips.Clear();
        _skins.Clear();
        _sceneView.Skins = _skins;
        _actorMeshes.Clear();
        _actorStats = default;
        _sceneLoading = true;
    }

    private static float ConfigureSurfaceAmbient(Pal5Scene scene)
    {
        float envAmbient = scene.Env is { } env
            ? (env.Ambient.X + env.Ambient.Y + env.Ambient.Z) / 3f
            : 0.6f;
        float amb = scene.Info?.Ambient ?? envAmbient;
        float ambientScale = float.TryParse(
            Environment.GetEnvironmentVariable("PAL5_AMBIENT_SCALE"),
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out float ambientOverride)
            ? ambientOverride
            : 1f;
        Pal5SurfaceMaterial.Ambient = Math.Clamp(
            (0.18f + 0.42f * amb) * ambientScale, 0.05f, 0.8f);
        return ambientScale;
    }

    /// <summary>
    /// The host PAL3 level carries a directional sun, skylight, height fog and
    /// a sky atmosphere. PAL5 supplies its own sun/fog/skybox, so leaving the
    /// host actors enabled double-lights the map (and washes it out); park
    /// them for the session and restore the originals in <see cref="DisposeSession"/>.
    /// </summary>
    private void SuppressLevelLighting()
    {
        if (_levelLightingSuppressed) return;
        _levelLightingSuppressed = true;
        try
        {
            UGameplayStatics.GetAllActorsOfClass<ADirectionalLight>(out IList<ADirectionalLight> suns);
            foreach (ADirectionalLight light in suns)
            {
                if (light == _sun || light.LightComponent == null) continue;
                _levelSuns.Add(light);
                light.LightComponent.Intensity = 0f;
            }

            UGameplayStatics.GetAllActorsOfClass<ASkyLight>(out IList<ASkyLight> skies);
            foreach (ASkyLight sky in skies)
            {
                if (sky.LightComponent == null) continue;
                _levelSkies.Add(sky);
                sky.LightComponent.Intensity = 0f;
            }

            UGameplayStatics.GetAllActorsOfClass<AExponentialHeightFog>(out IList<AExponentialHeightFog> fogs);
            foreach (AExponentialHeightFog fog in fogs)
            {
                if (fog == _fog || fog.Component == null) continue;
                _levelFogs.Add(fog);
                fog.Component.FogDensity = 0f;
            }

            // Temporary diagnostic switch: hiding the host meshes/atmosphere
            // was only needed while chasing the white title backdrop. Keep the
            // retail scene untouched by default (kuangfengzhai effects rely on
            // the previous behaviour: shadows off, actors still visible).
            bool hideHost = Environment.GetEnvironmentVariable("PAL5_HIDE_HOST_MESHES") == "1";
            UGameplayStatics.GetAllActorsOfClass<ASkyAtmosphere>(out IList<ASkyAtmosphere> atmospheres);
            foreach (ASkyAtmosphere atmosphere in atmospheres)
            {
                _levelAtmospheres.Add(atmosphere);
                if (hideHost) atmosphere.SkyAtmosphereComponent.SetVisibility(false);
            }

            // The host PAL3 level still owns static meshes (floor/sky planes)
            // that keep casting shadows over the PAL5 terrain even after the
            // host sun is off. They produced the 2-3 m shadow blocks.
            UGameplayStatics.GetAllActorsOfClass<AStaticMeshActor>(out IList<AStaticMeshActor> meshes);
            foreach (AStaticMeshActor mesh in meshes)
            {
                if (mesh.StaticMeshComponent == null) continue;
                _levelMeshes.Add(mesh);
                mesh.StaticMeshComponent.CastShadow = false;
                if (hideHost) mesh.StaticMeshComponent.SetVisibility(false);
            }

            UnrealSharp.Log.UnrealLogger.Log("Pal5",
                $"[pal5] host lighting suppressed: suns={_levelSuns.Count} skylights={_levelSkies.Count} " +
                $"fogs={_levelFogs.Count} atmospheres={_levelAtmospheres.Count} meshes={_levelMeshes.Count}");
        }
        catch (Exception error)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5",
                $"[pal5] cannot suppress host lighting: {error.Message}");
        }
    }

    private void StepSceneLoading(float deltaTime)
    {
        if (_sceneView == null)
        {
            _sceneLoading = false;
            return;
        }

        bool done = _sceneView.StepBuild();
        _loading?.SetProgress(_loadingSceneBase + _sceneView.BuildProgress * _loadingSceneScale,
            done ? "正在准备角色" : _sceneView.BuildDetail);
        if (!done) return;

        Pal5Scene? scene = _context?.Scene;
        _shownSceneVersion = _loadingSceneVersion;
        _sceneLoading = false;
        _dismissSceneCover = true;
        // Keep the cover until Lua has positioned the new camera and actors.
        if (scene != null)
        {
            UnrealSharp.Log.UnrealLogger.Log("Pal5",
                $"[pal5] map {scene.MapId} '{scene.Name}' shown: {scene.PatchCount} patches, {scene.Nod.Nodes.Count} nodes");
        }
    }

    private bool NeedsActorBatch()
    {
        int missing = 0;
        foreach (var (key, npc) in _context!.Npcs)
        {
            if (!npc.Visible || npc.Appear == 2 || _failedModels.Contains((uint)npc.ModelId)) continue;
            if (_npcViews.TryGetValue(key, out var entry) && entry.View.ModelId == npc.ModelId) continue;
            if (++missing > ActorBatchSize) return true;
        }
        return false;
    }

    private bool SyncActors()
    {
        if (_data == null || _context == null) return true;
        _actorStats = default;
        return SyncViews(_context.Npcs, _npcViews, _dismissSceneCover) &&
               SyncViews(_context.Players, _playerViews, _dismissSceneCover);
    }

    private bool SyncViews<T>(IReadOnlyDictionary<int, T> actors, Dictionary<int, ActorEntry> views, bool staged = false)
        where T : Pal5ActorState
    {
        using var active = staged && _sceneView != null ? _sceneView.Profile.Activate() : default;
        using var measure = Pal5LoadProfile.Measure("Pal5.Load.Actors");
        // Limit both new textures and mesh creation. Many NPCs share a
        // model; a texture budget alone would still spawn a crowd in one tick.
        long start = staged ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        int textureLimit = staged ? _textures!.Count + Pal5SceneView.UploadBudget : int.MaxValue;
        int remaining = staged ? ActorBatchSize : int.MaxValue;
        foreach (var (key, entry) in views)
        {
            // Scripts can destroy and recreate one handle between render ticks.
            if (actors.TryGetValue(key, out var actor) && actor.ModelId == entry.View.ModelId) continue;
            entry.Dispose();
            views.Remove(key);
        }
        foreach (var (key, actor) in actors)
        {
            views.TryGetValue(key, out var entry);
            if (!actor.Visible || actor is Pal5NpcState { Appear: 2 })
            {
                entry?.View.SetVisible(false);
                continue;
            }

            if (staged && entry?.View.Ready == true) continue;
            if (staged && remaining < ActorBatchSize && Pal5SceneView.BudgetSpent(start)) return false;
            if (entry == null)
            {
                if (_failedModels.Contains((uint)actor.ModelId)) continue;
                if (remaining-- <= 0 || _textures!.Count >= textureLimit) return false;
                entry = CreateActorEntry(actor);
                if (entry == null) continue;
                views.Add(key, entry);
            }
            if (!entry.View.Ready)
            {
                try
                {
                    if (!entry.View.BuildSections(textureLimit)) return false;
                }
                catch (Exception error)
                {
                    views.Remove(key);
                    entry.Dispose();
                    _failedModels.Add((uint)actor.ModelId);
                    UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] model {actor.ModelId} upload failed: {error.Message}");
                    continue;
                }
            }
            entry.View.Update(actor, _loadClip ??= LoadClip, ref _actorStats);
        }
        return true;
    }

    private ActorEntry? CreateActorEntry(Pal5ActorState state)
    {
        uint modelId = (uint)state.ModelId;
        if (_failedModels.Contains(modelId)) return null;
        AActor? actor = null;
        try
        {
            actor = UObject.SpawnActor(
                actorType: new TSubclassOf<AActor>(typeof(AActor)),
                spawnTransform: default,
                spawnMethod: ESpawnActorCollisionHandlingMethod.AlwaysSpawn)
                ?? throw new InvalidOperationException("Cannot spawn PAL5 actor.");
            if (!_actorMeshes.TryGetValue(modelId, out var mesh))
            {
                // Multiple instances can already be playing different clips
                // (e.g. both sailing boats). Snapshot ids before starting work.
                var context = _titleDirector?.Context ?? _context!;
                var actions = context.Npcs.Values.Cast<Pal5ActorState>().Concat(context.Players.Values)
                    .Where(other => other.ModelId == state.ModelId && other.Visible)
                    .Select(other => other.Animation).Prepend(state.Animation)
                    .Concat([state.IdleAnimation, 200, 201, 202]);
                // The first visible instance owns the mesh for the whole map,
                // even when a different actor with this model starts the fight.
                bool party = context.Players.Values.Any(p => p.ModelId == state.ModelId);
                if (_story?.Battle != null || party ||
                    context.Npcs.Values.Any(n => n.ModelId == state.ModelId && n.Roamer != null))
                {
                    var skill = _data!.Profile == Pal5Profile.Original && modelId == _data.Config.PartyModel(2)
                        ? BattleSkill.SpiritSpin : BattleSkill.Whirlwind;
                    actions = actions.Concat(BattleFighter.ResolveClips(_data.RoleIndex, state.ModelId, skill));
                }
                // Keep additional scripted actions for the party.
                if (party)
                    actions = actions.Concat([1, 2, 3, 5, 6, 10, 11, 13, 14, 15, 25, 28, 101, 105, 106, 115]);
                mesh = new Pal5ActorMesh(_data!, modelId, actions.Where(id => id >= 0).Distinct().ToArray(), _skins);
                _actorMeshes.Add(modelId, mesh);
            }
            var view = new Pal5ActorView(actor, mesh, _textures!, _data!, _skins);
            return new ActorEntry(actor, view);
        }
        catch (Exception error)
        {
            if (actor != null && actor.IsValid()) actor.DestroyActor();
            _failedModels.Add(modelId);
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5",
                $"[pal5] cannot create model {modelId}: {error.Message}");
            return null;
        }
    }

    private Pal4Animation? LoadClip(uint modelId, int animationId, int boneCount)
    {
        if (_clips.TryGetValue((modelId, animationId), out Pal4Animation? cached)) return cached;
        Pal4Animation? clip = null;
        byte[]? bytes = _data!.LoadAnimation(modelId, animationId, out _);
        if (bytes != null)
        {
            try
            {
                clip = Pal4Animation.Read(bytes);
                if (clip.Tracks.Count != boneCount) clip = null;
            }
            catch (InvalidDataException)
            {
                clip = null;
            }
        }

        _clips[(modelId, animationId)] = clip;
        return clip;
    }

    private void UpdateCamera(float deltaTime)
    {
        if (_context == null || _camera == null) return;
        Vector3 eye = _context.CameraEye;
        Vector3 look = _context.CameraLook;
        if (_story?.Battle is { } battle)
        {
            (eye, look) = BattleCamera(battle, deltaTime);
        }
        else if (_avoidObstacles && !_titleOrbit && _sceneView != null && _context.Scene is { } scene &&
            _context.FollowAnchor is Vector3 follow)
        {
            // Some prompts use a visible stand-in at the trigger center and
            // leave the gameplay camera active until the choice is resolved.
            if (_context.IsChoiceOpen && _context.Players.TryGetValue(_context.MainPlayerId, out var player) && !player.Visible)
            {
                foreach (var npc in _context.Npcs.Values)
                {
                    if (!npc.Visible || npc.ModelId != player.ModelId ||
                        Vector3.DistanceSquared(follow, npc.Position) > 100 * 100) continue;
                    eye += npc.Position - follow;
                    look += npc.Position - follow;
                    follow = npc.Position;
                    break;
                }
            }
            _sceneView.ResolveCamera(follow, scene, deltaTime, ref eye, ref look);
        }
        else _sceneView?.ResetCameraArm();
        if (_story?.Battle == null && _context.ShakeSeconds > 0f)
        {
            float t = _elapsed * 31f;
            float amount = _context.ShakeStrength;
            eye += new Vector3(MathF.Sin(t) * amount, MathF.Cos(t * 1.7f) * amount, MathF.Sin(t * 0.6f) * amount);
        }

        FVector ueEye = Pal5SceneView.Pal5ToUnreal(eye.X, eye.Y, eye.Z);
        FVector ueLook = Pal5SceneView.Pal5ToUnreal(look.X, look.Y, look.Z);
        _camera.SetActorLocation(ueEye);
        var rotation = new FRotator(ueLook - ueEye);
        if (_titleOrbit && string.IsNullOrWhiteSpace(_titleCameraFixed)) rotation.Roll = _titleRoll;
        _camera.SetActorRotation(rotation);
        if (_cameraLens != null)
        {
            float fov = _context.CameraFieldOfView;
            if (_story?.Battle != null)
            {
                var viewport = UWidgetLayoutLibrary.ViewportSize;
                float aspect = (float)(viewport.X / Math.Max(1, viewport.Y));
                fov = Math.Clamp(2 * MathF.Atan(.44f * aspect) * 180 / MathF.PI, 72, 98);
            }
            if (_titleOrbit && _titleCameraData && _titleFov > 10f) fov = _titleFov;
            if (_titleOrbit && float.TryParse(Environment.GetEnvironmentVariable("PAL5_TITLE_FOV"),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out float titleFov) && titleFov > 10f)
                fov = titleFov;
            _cameraLens.FieldOfView = fov;
        }
        _sceneView?.UpdateSky(eye);
        _sceneView?.UpdateSceneMotion(_elapsed);
        _weather?.Tick(_elapsed, _context, eye, look);
    }

    /// <summary>
    /// PAL5 uses Model/load with map 29 lighting. The prequel runs its own
    /// ordinary map and script, while the story director remains suspended.
    /// </summary>
    private void StartTitleScene()
    {
        if (_data == null) return;
        try
        {
            _beforeTitle = _cameraLens?.PostProcessSettings;
            _sceneView ??= new Pal5SceneView(this);
            _sceneView.Skins = _skins;
            if (_data.Profile.ScriptedTitle)
            {
                _titleDirector = Pal5LuaDirector.CreateTitle(_data);
                _titleDirector.Context.SoundRequested += _audio!.PlayTitleSound;
            }
            Pal5Scene scene = _titleDirector?.Context.Scene ?? Pal5Scene.Load(_data, _data.Profile.TitleMap);
            if (_titleDirector != null) _textures = _sceneView.CreateActorCache(scene);
            SuppressLevelLighting();
            // The host PAL3 level's floor/sky planes show through the lighter
            // title composition (story maps cover them). Park them until the
            // player actually enters the story. The HUD belongs to gameplay.
            SetHostMeshVisibility(false);
            _hud?.SetVisible(false);
            ApplyFog(scene);
            ApplyLighting(scene);
            LoadTitleCameraData();
            // The retail title is brighter and hazier than the story maps;
            // PAL5_TITLE_EXPOSURE tunes it without touching gameplay.
            bool overrideExposure = float.TryParse(Environment.GetEnvironmentVariable("PAL5_TITLE_EXPOSURE"),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out float titleExposure);
            if (_titleDirector == null)
            {
                SetExposureCompensation(titleExposure);
                ApplyTitlePostProcess();
            }
            else
            {
                ConfigureExposure(scene.Info);
                if (_cameraLens != null)
                {
                    // Keep the dusk sky and pier readable under the title lights.
                    // StartFromTitle restores the gameplay settings.
                    var display = _cameraLens.PostProcessSettings;
                    display.Override_ColorSaturation = true;
                    display.ColorSaturation = new FVector4(1, 1, 1, 0.82);
                    _cameraLens.PostProcessSettings = display;
                }
                if (overrideExposure) SetExposureCompensation(titleExposure);
            }

            int? titleMusic = _data.TitleMusicId;
            if (titleMusic is int musicId) _context?.PlayMusic(musicId, 90);

            _loading?.Dispose();
            _loading = Pal5LoadingScreen.Create(_data, scene);
            _titleIndexStats = null;
            _titleBuild = BuildTitleMap(_data, scene, _sceneView);
            ConfigureScatter(scene);

            Vector3 sum = Vector3.Zero;
            int count = 0;
            foreach (Pal5Node node in scene.Nod.Nodes)
            {
                sum += node.Position;
                count++;
            }

            _titleCenter = count > 0 ? sum / count : new Vector3(3000f, 3300f, 1500f);
            _titleOrbit = true;
            _titleCameraFixed = Environment.GetEnvironmentVariable("PAL5_TITLE_CAMERA");
            UnrealSharp.Log.UnrealLogger.Log("Pal5",
                $"[pal5] title scene {scene.Name}: {scene.Nod.Nodes.Count} nodes " +
                $"skybox={scene.Env?.SkyboxAssetId} center={_titleCenter.X:0},{_titleCenter.Y:0},{_titleCenter.Z:0} " +
                $"music={titleMusic}");
        }
        catch (Exception error)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] title scene failed: {error.Message}");
            ReleaseTitleActors();
            _titleBuild?.Dispose();
            _titleBuild = null;
            _loading?.Dispose();
            _loading = null;
            _titleMenu = Pal5TitleMenu.Create(_data, _hud?.Logo);
        }
    }

    private IEnumerator<(float, string)> BuildTitleMap(Pal5GameData data, Pal5Scene scene, Pal5SceneView view)
    {
        // Only managed file names are read on this worker. No UE references
        // or scene callbacks survive cancellation of this iterator.
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        var index = Task.Run(data.PrepareTextureIndex);
        while (!index.IsCompleted) yield return (0f, "正在准备场景");
        int count = index.GetAwaiter().GetResult();
        double ms = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        _titleIndexStats = $"Pal5.Load.TextureIndex files={count} elapsedMs={ms:F1}";
        UnrealSharp.Log.UnrealLogger.Log("Pal5", $"[pal5] {_titleIndexStats}");

        if (_titleDirector == null)
        {
            using var steps = view.BuildTitle(data, scene);
            while (steps.MoveNext()) yield return steps.Current;
            yield break;
        }
        view.BeginBuild(data, scene, ConfigureSurfaceAmbient(scene));
        while (!view.StepBuild()) yield return (view.BuildProgress * 0.9f, view.BuildDetail);
        if (_titleDirector == null) yield break;
        _titleDirector.Update(0);
        while (!SyncViews(_titleDirector.Context.Npcs, _npcViews, staged: true))
            yield return (0.95f, "正在准备标题角色");
    }

    private void TickTitleActors(float dt)
    {
        if (_titleDirector == null) return;
        _titleDirector.Update(dt);
        if (_titleDirector.Error != null)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] title script failed: {_titleDirector.Error}");
            ReleaseTitleActors();
            return;
        }
        _actorStats = default;
        SyncViews(_titleDirector.Context.Npcs, _npcViews);
    }

    private void ReleaseTitleActors()
    {
        if (_titleDirector == null) return;
        _titleDirector.Context.StopLastSound();
        _titleDirector.Dispose();
        _titleDirector = null;
        foreach (var entry in _npcViews.Values) entry.Dispose();
        _npcViews.Clear();
        _textures?.Dispose();
        _textures = null;
        _clips.Clear();
        _skins.Clear();
        _actorMeshes.Clear();
        _actorStats = default;
        _failedModels.Clear();
    }

    private void SetExposureCompensation(float compensation)
    {
        if (_cameraLens == null) return;
        FPostProcessSettings display = _cameraLens.PostProcessSettings;
        display.Override_AutoExposureBias = true;
        display.ExposureCompensation = compensation;
        _cameraLens.PostProcessSettings = display;
    }

    /// <summary>
    /// Title-only colour knobs. The retail title keeps a saturated blue sky
    /// and hard silhouette contrast; expose the few parameters that matter so
    /// they can be calibrated against retail_frame_1920.png without a rebuild.
    /// </summary>
    private void ApplyTitlePostProcess()
    {
        if (_cameraLens == null) return;
        FPostProcessSettings display = _cameraLens.PostProcessSettings;
        // Calibrated against retail_frame_1920.png: keep more blue/contrast
        // than the story preset (which is tuned for Kuangfengzhai).
        float saturation = 1.35f;
        float contrast = 1.05f;
        float blue = 0.05f;
        float bloom = 0.10f;
        if (float.TryParse(Environment.GetEnvironmentVariable("PAL5_TITLE_SATURATION"),
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out float saturationOverride))
            saturation = saturationOverride;
        if (float.TryParse(Environment.GetEnvironmentVariable("PAL5_TITLE_CONTRAST"),
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out float contrastOverride))
            contrast = contrastOverride;
        if (float.TryParse(Environment.GetEnvironmentVariable("PAL5_TITLE_BLUE"),
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out float blueOverride))
            blue = blueOverride;
        if (float.TryParse(Environment.GetEnvironmentVariable("PAL5_TITLE_BLOOM"),
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out float bloomOverride))
            bloom = bloomOverride;

        display.Override_ColorSaturation = true;
        display.ColorSaturation = new FVector4(1f, 1f, 1f, saturation);
        display.Override_ColorContrast = true;
        display.ColorContrast = new FVector4(1f, 1f, 1f, contrast);
        display.Override_BlueCorrection = true;
        display.BlueCorrection = blue;
        display.Override_BloomIntensity = true;
        display.BloomIntensity = bloom;
        _cameraLens.PostProcessSettings = display;
    }

    private void SetHostMeshVisibility(bool visible)
    {
        foreach (AStaticMeshActor mesh in _levelMeshes)
        {
            if (mesh.StaticMeshComponent != null) mesh.StaticMeshComponent.SetVisibility(visible);
        }

        foreach (ASkyAtmosphere atmosphere in _levelAtmospheres)
        {
            if (atmosphere.SkyAtmosphereComponent != null) atmosphere.SkyAtmosphereComponent.SetVisibility(visible);
        }
    }

    private bool _warmingScene;
    private long _warmStart;
    private int _warmFrames, _quietFrames, _lastLevels, _cycle;

    // Keep the existing cover up while UE processes the target view. Do not
    // advance the director or force residency while the streamer is catching up.
    private bool WaitForFirstView()
    {
        int count = UnrealSharp.RuntimeAssets.URuntimeTextureLibrary.GetRuntimeMipActivity(out int pending, out int levels);
        if (_warmStart == 0)
        {
            if (count == 0 || _loading == null) return false;
            _warmStart = System.Diagnostics.Stopwatch.GetTimestamp();
            _warmFrames = _quietFrames = _lastLevels = 0;
            _cycle = 2 + Math.Clamp(SystemLibrary.GetConsoleVariableIntValue("r.Streaming.FramesForFullUpdate"), 1, 60);
            _loading.SetProgress(.99f, "正在准备首屏纹理");
        }
        ++_warmFrames;
        _quietFrames = pending == 0 && levels == _lastLevels ? _quietFrames + 1 : 0;
        _lastLevels = levels;
        double ms = System.Diagnostics.Stopwatch.GetElapsedTime(_warmStart).TotalMilliseconds;
        if (count > 0 && (_warmFrames <= 3 * _cycle || _quietFrames < _cycle) && ms < 1000) return true;
        _warmStart = 0;
        UnrealSharp.Log.UnrealLogger.Log("Pal5", $"[pal5] first view {ms:F0}ms textures={count} pending={pending}");
        return false;
    }

    private void RevealScene()
    {
        _loading?.Dispose();
        _loading = null;
        _sceneView?.Profile.Log(_sceneView.SceneName);
        _dismissSceneCover = false;
    }

    private void StepTitleLoading()
    {
        if (_titleBuild == null || _data == null) return;
        try
        {
            if (_warmStart == 0 && _titleBuild.MoveNext())
            {
                var (progress, detail) = _titleBuild.Current;
                _loading?.SetProgress(progress, detail);
                return;
            }
        }
        catch (Exception error)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] title backdrop failed: {error}");
        }
        if (WaitForFirstView()) return;
        _titleBuild.Dispose();
        _titleBuild = null;
        _loading?.Dispose();
        _loading = null;
        _sceneView?.Profile.Log(_sceneView.SceneName);
        _titleMenu = Pal5TitleMenu.Create(_data, _hud?.Logo);
        UnrealSharp.Log.UnrealLogger.Log("Pal5", "[pal5] title scene ready");
    }

    private void LoadTitleCameraData()
    {
        if (_titleCameraData) return;
        try
        {
            var assembly = typeof(APal5Driver).Assembly;
            string file = _data!.Profile.GameId + "TitleCamera.json";
            string? resource = assembly.GetManifestResourceNames().FirstOrDefault(
                name => name.EndsWith(file, StringComparison.OrdinalIgnoreCase));
            if (resource == null)
            {
                UnrealSharp.Log.UnrealLogger.LogWarning("Pal5",
                    "[pal5] title camera data missing; keeping default camera");
                return;
            }

            using Stream? stream = assembly.GetManifestResourceStream(resource);
            if (stream == null) return;
            using var reader = new StreamReader(stream);
            JsonNode? root = JsonNode.Parse(reader.ReadToEnd());
            if (root is not JsonObject obj ||
                obj["eye"] is not JsonArray eyeArray || eyeArray.Count < 3 ||
                obj["forward"] is not JsonArray forwardArray || forwardArray.Count < 3)
            {
                UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", "[pal5] title camera data invalid");
                return;
            }

            _titleEye = new Vector3(
                (float)eyeArray[0]!.GetValue<double>(),
                (float)eyeArray[1]!.GetValue<double>(),
                (float)eyeArray[2]!.GetValue<double>());
            _titleForward = Vector3.Normalize(new Vector3(
                (float)forwardArray[0]!.GetValue<double>(),
                (float)forwardArray[1]!.GetValue<double>(),
                (float)forwardArray[2]!.GetValue<double>()));
            // The vertical component of the retail right axis survives the
            // PAL5 -> UE basis conversion as -sin(roll) * cos(pitch).
            if (obj["right"] is JsonArray right && right.Count == 3)
            {
                double cosPitch = Math.Sqrt(1 - _titleForward.Y * _titleForward.Y);
                if (cosPitch > 0.001)
                    _titleRoll = Math.Asin(Math.Clamp(-right[1]!.GetValue<double>() / cosPitch, -1, 1)) * 180 / Math.PI;
            }
            if (obj["fovX"] is JsonValue fovValue &&
                fovValue.TryGetValue(out double fov) && fov > 10.0 && fov < 170.0)
                _titleFov = (float)fov;
            _titleCameraData = true;
            UnrealSharp.Log.UnrealLogger.Log("Pal5",
                $"[pal5] title camera data: eye={_titleEye.X:0.###},{_titleEye.Y:0.###},{_titleEye.Z:0.###} " +
                $"forward={_titleForward.X:0.####},{_titleForward.Y:0.####},{_titleForward.Z:0.####} fov={_titleFov:0.##}");
        }
        catch (Exception error)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] title camera data failed: {error.Message}");
        }
    }

    private void UpdateTitleCamera(float deltaTime)
    {
        if (!_titleOrbit || _context == null) return;
        if (!string.IsNullOrWhiteSpace(_titleCameraFixed))
        {
            string[] parts = _titleCameraFixed.Split(',');
            if (parts.Length == 6 &&
                float.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float ex) &&
                float.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float ey) &&
                float.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float ez) &&
                float.TryParse(parts[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float lx) &&
                float.TryParse(parts[4], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float ly) &&
                float.TryParse(parts[5], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float lz))
            {
                _context.CameraChangeStatic(ex, ey, ez, lx, ly, lz);
                return;
            }
        }

        // Each title has its own embedded camera calibration.
        // PAL5_TITLE_CAMERA overrides the pose in PAL5 map coordinates.
        Vector3 eye = _titleEye;
        Vector3 look = _titleEye + _titleForward * 1000f;
        _context.CameraChangeStatic(eye.X, eye.Y, eye.Z, look.X, look.Y, look.Z);
    }

    private void SyncOverlays(float deltaTime)
    {
        if (_context == null) return;
        var dialog = _story!.GetDialogInfo();
        if (_dialogWidget != null && dialog.Revision != _shownDialogRevision)
        {
            if (dialog.Text == null) _dialogWidget.Clear();
            else _dialogWidget.Show(dialog.Text, ResolvePortrait(dialog), dialog.Speaker);
            _shownDialogRevision = dialog.Revision;
            _dialogRefreshes++;
        }

        if (_cameraSeEffect != null && _context.CameraSeId == 0)
        {
            _cameraSeEffect.Dispose();
            _cameraSeEffect = null;
        }
        if (_data != null && _context.CameraSeRevision != _shownCameraSeRevision && !_sceneLoading)
        {
            _shownCameraSeRevision = _context.CameraSeRevision;
            _cameraSeEffect?.Dispose();
            _cameraSeEffect = _context.CameraSeId > 0
                ? Pal5ScreenEffect.CreateCameraEffect(_data, _context.CameraSeId) : null;
        }
        if (_mapNameEffect?.ShouldDismiss() == true)
        {
            _mapNameEffect.Dispose();
            _mapNameEffect = null;
        }
        if (_data != null && _context.NameSeRevision != _shownNameRevision && !_sceneLoading)
        {
            _shownNameRevision = _context.NameSeRevision;
            _mapNameEffect?.Dispose();
            _mapNameEffect = _context.NameSeId > 0 ? Pal5ScreenEffect.CreateMapName(_data, _context.NameSeId) : null;
            if (_mapNameEffect != null) _hudMapTimer = 0;
        }
        _hudMapTimer = MathF.Max(0f, _hudMapTimer - deltaTime);
        _hud?.ShowMap(_hudMapName, MathF.Min(1f, _hudMapTimer));
        var hud = _story.GetHudInfo();
        _hud?.ShowQuest(_tips.Visible ? null : hud.QuestHint);
        _nearInteractHandle = _pauseMenu == null ? hud.InteractHandle : -1;
        _hud?.ShowInteract(_nearInteractHandle >= 0, deltaTime);
        SyncFilter();
        UpdateFade("fade", _context.FadeWhite ? 0f : _context.FadeAlpha, ref _blackOpacity);
        UpdateFade("fade_white", _context.FadeWhite ? _context.FadeAlpha : 0f, ref _whiteOpacity);

        // Input and voice timing must continue even when nothing was repainted.
        bool advance = DialogInput.Consume(_dialogWidget, dialog.Text != null, _context.MoviePlaying);
        if (_context.MoviePlaying && advance)
        {
            _movies?.Skip();
            _context.EndMovie();
        }

        bool voicePlaying = _story!.WantsVoiceState && _audio?.HoldForVoice(deltaTime) == true;
        _story.UpdateDialogue(deltaTime, advance || _autoDialog, voicePlaying);
    }

    private void UpdateFade(string id, float opacity, ref float shown)
    {
        if (_fadeWidget == null || shown == opacity) return;
        _fadeWidget.SetElementRenderOpacity(id, opacity);
        shown = opacity;
        _fadeWrites++;
    }

    private void SyncFilter()
    {
        if (_context == null) return;
        int id = _context.FilterTextureId;
        if (id != _shownFilterId && id > 0)
            UnrealSharp.Log.UnrealLogger.Log("Pal5", $"[pal5] filter request id={id} widget={_filterWidget != null}");
        if (id == _shownFilterId) return;
        ReleaseFilterTexture();
        _shownFilterId = id;
        if (id <= 0 || _data == null || _filterWidget == null)
        {
            _filterWidget?.SetElementVisible("filter", false);
            return;
        }

        _filterTexture = Pal5NativeTexture.Load(_data, _data.OverlayPath(id), out var image,
            new() { BlackMask = true });
        if (_filterTexture == null)
        {
            _filterWidget.SetElementVisible("filter", false);
            return;
        }

        _filterWidget.SetElementImage("filter", _filterTexture, 0f, 0f, 1f, 1f);
        _filterWidget.SetElementVisible("filter", true);
        UnrealSharp.Log.UnrealLogger.Log("Pal5", $"[pal5] filter {id} {image.Width}x{image.Height}");
    }

    private DialogPortrait? ResolvePortrait(Pal5DialogInfo dialog)
    {
        if (dialog.PortraitRegion is { } region)
            return TryLoadPortrait(region.Atlas, out var atlas)
                ? new DialogPortrait(atlas!, dialog.Right, region.U0, region.V0, region.U1, region.V1)
                : null;
        if (dialog.PortraitSheet is not { } sheet || !TryLoadPortrait(sheet, out var texture)) return null;
        float u = (dialog.PortraitIndex % 5) / 5f, v = (dialog.PortraitIndex / 5) / 4f;
        return new DialogPortrait(texture!, dialog.Right, u, v, u + 0.2f, v + 0.25f);
    }

    private bool TryLoadPortrait(string sheet, out UTexture2D? texture)
    {
        if (_portraits.TryGetValue(sheet, out texture)) return texture != null;
        bool prequel = _data?.Profile == Pal5Profile.Prequel;
        texture = _data == null ? null : Pal5NativeTexture.Load(_data, _data.UiImagePath(sheet), out _,
            new() { AllowCompressed = prequel });
        if (texture == null) return false;
        if (prequel)
        {
            // The prequel has 26 sheets of 2048² pixels. Bound the cache even on devices
            // where each BC3 sheet expands to 16 MiB of RGBA.
            if (_portraitOrder.Count >= 4 && _portraits.Remove(_portraitOrder.Dequeue(), out var old))
                UPal3AssetHelper.ReleaseTransientAsset(old);
            _portraitOrder.Enqueue(sheet);
        }
        _portraits[sheet] = texture;
        return true;
    }

    private void ConfigureScatter(Pal5Scene scene)
    {
        if (_cameraLens == null) return;
        if (_scatter != null) _cameraLens.RemoveBlendable(_scatter);
        _scatter = null;
        _flareAvailable = false;
        if (scene.Env is not { } env) return;
        bool sky = env.SkyboxAssetId != null && Environment.GetEnvironmentVariable("PAL5_DISABLE_SKY") != "1";
        Pal5Glow? glow = Environment.GetEnvironmentVariable("PAL5_DISABLE_GLOW") == "1" ? null : env.Glow;
        // 25745221 has exposure 0.03 even though the opening map omits
        // scatterExp. An explicit zero in MapInfo still disables the pass.
        float exposure = scene.Info?.ScatterExposure ?? 0.03f;
        // Only the daylight dome 2003 is confirmed to draw this sun. Other
        // skies may have a moon or no disc at all. Flare and scatter are independent.
        bool daylight = sky && env.SkyboxAssetId == 2003;
        if (glow == null && (!sky || (exposure <= 0f && !daylight))) return;
        var parent = UObject.StaticLoadObject<UMaterialInterface>(
            "/Game/PAL5/Materials/M_Pal5Scatter.M_Pal5Scatter");
        if (parent == null) return;
        _scatter = MaterialLibrary.CreateDynamicMaterialInstance(parent);
        if (_scatter == null) return;
        if (glow is { } g)
        {
            // One filtered kernel approximates the retail pairs of blur passes.
            float radius = MathF.Sqrt(g.Iterations) / g.Resolution;
            _scatter.SetVectorParameterValue(new UnrealSharp.Core.FName("GlowGain"),
                new FLinearColor(g.Gain.X, g.Gain.Y, g.Gain.Z, radius));
            _scatter.SetVectorParameterValue(new UnrealSharp.Core.FName("GlowThreshold"),
                new FLinearColor(g.Threshold.X, g.Threshold.Y, g.Threshold.Z, 0f));
        }
        Vector3 sun = sky ? -env.SunRay : Vector3.Zero;
        _scatter.SetVectorParameterValue(new UnrealSharp.Core.FName("SunDirection"),
            new FLinearColor(sun.Z, -sun.X, sun.Y, 1));
        UpdateScatterExposure(exposure);
        _flareAvailable = daylight && _data != null && _sceneView?.BindSunTextures(_data, _scatter) == true;
        UpdateFlare();
        _scatter.SetScalarParameterValue(new UnrealSharp.Core.FName("SkyDistance"),
            scene.VisibilityDistance);
        _cameraLens.AddOrUpdateBlendable(_scatter, 1f);
    }

    private void UpdateFlare() =>
        _scatter?.SetScalarParameterValue(new UnrealSharp.Core.FName("FlareStrength"),
            _flareAvailable && _flareEnabled ? 1f : 0f);

    private void UpdateScatterExposure(float exposure)
    {
        // A paused camera keeps its cached blendable list. Update the bound
        // MID directly so A/B captures can use the same frozen wind phase.
        _scatter?.SetScalarParameterValue(new UnrealSharp.Core.FName("ScatterExposure"),
            _scatterEnabled ? exposure : 0f);
    }

    private void ApplyLighting(Pal5Scene scene)
    {
        if (scene.Env == null) return;
        if (_sun == null)
        {
            _sun = UObject.SpawnActor(
                actorType: new TSubclassOf<ADirectionalLight>(typeof(ADirectionalLight)),
                spawnTransform: default,
                spawnMethod: ESpawnActorCollisionHandlingMethod.AlwaysSpawn);
            // Retail PAL5 renders tree/grass shadows with its own shadow pass.
            // UE mobile CSM only accepts a Movable directional light, and the
            // ADirectionalLight class default (Stationary) also cannot be
            // retuned per map without a mobility warning.
            if (_sun?.LightComponent != null)
            {
                _sun.LightComponent.Mobility = EComponentMobility.Movable;
            }
        }

        if (_sun == null) return;
        Vector3 direction = scene.Env.ShadowRay;
        FVector sunForward = Pal5SceneView.Pal5ToUnreal(direction.X, direction.Y, direction.Z);
        _sun.SetActorRotation(new FRotator(sunForward));
        Pal5MapInfo? info = scene.Info;
        float dLit = info?.DLit ?? 0.6f;
        // The original terra.vsh computes light = Ambient + DLit*lit(N·L)
        // and multiplies it by the baked terrain/vertex color. A UE
        // directional light of intensity π*DLit yields the same 0.6*N·L
        // diffuse term (the BRDF divides by π), so stop double-lighting the
        // map with the old 3+4*DLit value.
        float sunScale = EnvFloat("PAL5_SUN_SCALE", 1f);
        _sun.LightComponent.Intensity = MathF.PI * Math.Clamp(dLit, 0f, 2f) * sunScale;
        if (_sun.LightComponent is UDirectionalLightComponent directional)
        {
            // Keep the near cascade dense enough for the holes in the leaf atlas.
            directional.SourceAngle = 0.5357f;
            directional.DynamicShadowDistanceMovableLight = 2200f;
            directional.NumDynamicShadowCascades = 3;
            directional.DistributionExponent = 2f;
            UPal3AssetHelper.ConfigureVolumetricLight(_sun, 3f);
        }

        _sun.LightComponent.SetLightColor(new FLinearColor(scene.Env.SunColor.X, scene.Env.SunColor.Y,
            scene.Env.SunColor.Z, 1f));
    }

    private void ResetExposure()
    {
        _exposureMode = Environment.GetEnvironmentVariable("PAL5_EXPOSURE_MODE")?.ToLowerInvariant() switch
        {
            "adaptive" => ExposureMode.Adaptive,
            "legacy" => ExposureMode.Legacy,
            _ => ExposureMode.Retail
        };
        float ev = EnvFloat("PAL5_EXPOSURE_EV", float.NaN);
        _exposureOverride = float.IsFinite(ev) ? ev : null;
    }

    private void ConfigureExposure(Pal5MapInfo? info)
    {
        if (_cameraLens == null || Environment.GetEnvironmentVariable("PAL5_HDR") == "0") return;

        // Retail draw 28549760 binds finalPass.psh. Its original_scene term
        // bypasses fExposure. HDRExp scales the bloom term only. Normalize UE
        // bloom against the captured 0.08 / 0.30 reference. With the ENV
        // glow pass present, gameplay no longer needs a global exposure lift.
        bool retail = _exposureMode == ExposureMode.Retail && _titleDirector == null;
        float baseEv = retail ? 0f : 0.2f;
        const float referenceExposure = 0.08f;
        float hdrExp = info?.HDRExp is float exp && float.IsFinite(exp) ? Math.Max(exp, 0f) : referenceExposure;
        float threshold = info?.HDRBright is float bright && float.IsFinite(bright) ? Math.Max(bright, 0f) : 0.30f;
        bool legacy = _exposureMode == ExposureMode.Legacy;
        bool adaptive = _exposureMode == ExposureMode.Adaptive && !_exposureOverride.HasValue;
        FPostProcessSettings display = _cameraLens.PostProcessSettings;
        // D3D9 preserves the dark end of the scene in the final pass. Soften
        // UE's film response there without raising map exposure or highlights.
        display.Override_FilmToe = retail;
        display.Toe = 0.43f;
        display.Override_ColorSaturation = !retail;
        display.Override_BloomIntensity = true;
        display.BloomIntensity = legacy ? 0.6f : 0.6f * hdrExp / referenceExposure;
        display.Override_BloomThreshold = true;
        display.BloomThreshold = legacy ? 0.35f : 0.35f * threshold / 0.30f;
        display.Override_AutoExposureMethod = true;
        display.MeteringMode = adaptive ? EAutoExposureMethod.AEM_Basic : EAutoExposureMethod.AEM_Manual;
        display.Override_AutoExposureBias = true;
        display.Override_AutoExposureApplyPhysicalCameraExposure = true;
        display.ApplyPhysicalCameraExposure = false;
        display.Override_AutoExposureMinBrightness = adaptive;
        display.Override_AutoExposureMaxBrightness = adaptive;
        display.Override_AutoExposureSpeedUp = adaptive;
        display.Override_AutoExposureSpeedDown = adaptive;
        if (adaptive)
        {
            // Alternative lumAdapt.psh: 1 - exp2(-0.874390364 * dt).
            // UE Basic smooths log luminance. Keep the EV100 span within the
            // default exponential region and bound adaptation on fade/cuts.
            // Metering centre calibrated against the retail outdoor shots.
            // Limit the correction to +0.85 / -0.65 stops around baseEv.
            const float referenceEv100 = -2.15f;
            display.MinBrightness = referenceEv100 - 0.85f;
            display.MaxBrightness = referenceEv100 + 0.65f;
            display.SpeedUp = display.SpeedDown = 0.874390364f;
            display.ExposureCompensation = baseEv + referenceEv100;
        }
        else
        {
            display.ExposureCompensation = _exposureOverride ?? (legacy
                ? baseEv + MathF.Log2(MathF.Max(hdrExp, 0.005f) / referenceExposure) : baseEv);
        }
        _cameraLens.PostProcessSettings = display;
        UnrealSharp.Log.UnrealLogger.Log("Pal5",
            $"[pal5] exposure mode={_exposureMode} metering={display.MeteringMode} hdrExp={hdrExp:0.000} " +
            $"ev={display.ExposureCompensation:0.00} bloom={display.BloomIntensity:0.000}");
    }

    private string ChangeExposure(string argument)
    {
        if (_titleOrbit || _context?.Scene == null || _cameraLens == null) return "exposure requires a gameplay scene";
        if (Environment.GetEnvironmentVariable("PAL5_HDR") == "0") return "PAL5_HDR disabled";
        switch (argument.Trim().ToLowerInvariant())
        {
            case "reset": ResetExposure(); break;
            case "retail": _exposureMode = ExposureMode.Retail; _exposureOverride = null; break;
            case "adaptive": _exposureMode = ExposureMode.Adaptive; _exposureOverride = null; break;
            case "legacy": _exposureMode = ExposureMode.Legacy; _exposureOverride = null; break;
            default:
                if (!float.TryParse(argument, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float ev) || !float.IsFinite(ev))
                    return "usage: exposure retail|adaptive|legacy|reset|<ev>";
                _exposureOverride = ev;
                break;
        }
        ConfigureExposure(_context.Scene.Info);
        return $"exposure ev={_cameraLens.PostProcessSettings.ExposureCompensation:0.00} mode={_exposureMode}";
    }

    private static float EnvFloat(string name, float fallback)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        return float.TryParse(value, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out float parsed)
            ? parsed
            : fallback;
    }

    private bool CanFreeze() => _started && !_returnToLauncher && !_sceneLoading &&
        _context is { Scene: not null, MoviePlaying: false } && _context.SceneVersion == _shownSceneVersion &&
        _titleMenu == null && _pauseMenu == null && _loading == null;

    // Menu pause only suspends the director. RenderDoc needs the same world
    // time on subsequent draws, including Time-driven material offsets.
    private string SetCapturePause(bool freeze)
    {
        bool paused = UGameplayStatics.IsGamePaused();
        if (!paused) _capturePaused = false;
        if (freeze != _capturePaused)
        {
            if (freeze && (paused || !CanFreeze())) return "error: capture requires an active scene";
            if (!UGameplayStatics.SetGamePaused(freeze)) return "error: world rejected pause change";
            _capturePaused = freeze;
        }
        return CaptureStatus();
    }

    private string CaptureStatus() =>
        FormattableString.Invariant($"freeze={(_capturePaused ? 1 : 0)} time={UGameplayStatics.TimeSeconds:F6}");

    private bool PauseRequested()
    {
        if (_context == null || _context.MoviePlaying || _context.Dialog != null ||
            _context.Choice != null) return false;
        APlayerController? controller = UGameplayStatics.GetPlayerController(0);
        bool escape = controller != null && controller.WasInputKeyJustPressed(Keys.Escape);
        return escape || (_hud?.ConsumeMenuClick() ?? false);
    }

    private void SyncChoiceMenu()
    {
        // A choice callback can open the next prompt in the same Lua resume.
        var choice = _context?.Choice;
        if (!ReferenceEquals(_choiceMenu?.Choice, choice))
        {
            _choiceMenu?.Dispose();
            _choiceMenu = choice == null ? null : Pal5ChoiceMenu.Create(choice);
        }
        if (_context != null && _choiceMenu != null && _choiceMenu.ConsumeClicked(out int index))
            _context.ResolveChoice(index);
    }

    private void StartFromTitle()
    {
        ReleaseTitleActors();
        _titleOrbit = false;
        if (_cameraLens != null && _beforeTitle is { } previous) _cameraLens.PostProcessSettings = previous;
        _beforeTitle = null;
        SetHostMeshVisibility(true);
        _hud?.SetVisible(true);
        _titleMenu?.Dispose();
        _titleMenu = null;
    }

    private void TickTitleMenu(string? requested = null)
    {
        Pal5TitleMenu? menu = _titleMenu;
        if (menu == null) return;
        APlayerController? controller = UGameplayStatics.GetPlayerController(0);
        bool enter = controller != null &&
                     (controller.WasInputKeyJustPressed(Keys.Enter) ||
                      controller.WasInputKeyJustPressed(Keys.SpaceBar));
        bool escape = controller != null && controller.WasInputKeyJustPressed(Keys.Escape);
        if (menu.TickIntro(enter || escape || requested != null)) return;
        if (requested != null) HandleTitleAction(requested);
        else if (menu.ConsumeClicked(out string action)) HandleTitleAction(action);
        else if (enter) HandleTitleAction(Pal5TitleMenu.NewGame);
        else if (escape) HandleTitleAction(Pal5TitleMenu.Quit);
    }

    private bool TickPlayerControl(float dt)
    {
        var pc = UGameplayStatics.GetPlayerController(0);
        bool enabled = _story?.CanControl == true;
        bool freeCamera = enabled && _context!.Trail == null;
        var stick = pc == null || (!enabled && !_manualRoad) ? default : _stick.Tick(pc, enabled, freeCamera);
        _manualRoad = enabled;
        if (!enabled)
        {
            _remoteSeconds = 0;
            return false;
        }
        if (pc?.WasInputKeyJustPressed(Keys.T) == true && _story!.Practice()) return true;

        if (pc != null && TickInteractionInput(pc))
            return true;

        Vector2 axis = stick.Movement;
        if (pc != null)
        {
            if (freeCamera)
            {
                float keyboard = (pc.IsInputKeyDown(Keys.E) ? 1 : 0) - (pc.IsInputKeyDown(Keys.Q) ? 1 : 0);
                float turn = keyboard * 120 + (MathF.Abs(stick.CameraX) < 0.2f ? 0 : stick.CameraX * 200);
                if (turn != 0) _context!.TurnCamera(turn * (MathF.PI / 180) * dt);
            }
            axis.X += (pc.IsInputKeyDown(Keys.D) ? 1 : 0) - (pc.IsInputKeyDown(Keys.A) ? 1 : 0);
            axis.Y += (pc.IsInputKeyDown(Keys.W) ? 1 : 0) - (pc.IsInputKeyDown(Keys.S) ? 1 : 0);
        }
        if (_remoteSeconds > 0)
        {
            axis = _remoteMove;
            dt = Math.Min(dt, _remoteSeconds);
            _remoteSeconds -= dt;
        }
        if (_story!.Move(axis, dt, _avoidObstacles ? _sceneView?.FollowCamera : null) is uint script)
        {
            _remoteSeconds = 0;
            _manualRoad = false;
            if (pc != null) _stick.Tick(pc, false, false);
            UnrealSharp.Log.UnrealLogger.Log("Pal5", $"[pal5] player entered story trigger {script}");
        }
        return true;
    }

    private bool TryInteractNearest()
    {
        int handle = _story?.NearestInteractable() ?? -1;
        return handle >= 0 && TryInteractNpc(handle);
    }

    private bool TryInteractNpc(int handle)
    {
        if (_story?.Interact(handle) is not uint script) return false;
        _remoteSeconds = 0;
        _manualRoad = false;
        _audio?.StopLoop();
        UnrealSharp.Log.UnrealLogger.Log("Pal5", $"[pal5] interact npc handle={handle} script={script}");
        return true;
    }

    // Mouse and touch positions are viewport pixels, before UMG DPI scaling.
    private static Vector2? ProjectNpc(APlayerController pc, Vector3 p) =>
        pc.ConvertWorldLocationToScreenLocation(Pal5SceneView.Pal5ToUnreal(p.X, p.Y, p.Z),
            out FVector2D screen, false) ? new Vector2((float)screen.X, (float)screen.Y) : null;

    private bool TryInteractScreen(APlayerController pc, float x, float y)
    {
        int handle = _story?.PickNpc(new Vector2(x, y), (float)UWidgetLayoutLibrary.ViewportSize.Y,
            p => ProjectNpc(pc, p)) ?? -1;
        return handle >= 0 && TryInteractNpc(handle);
    }

    private bool TickInteractionInput(APlayerController pc)
    {
        bool interacted = false;
        if (pc.WasInputKeyJustPressed(Keys.F) || (_hud?.ConsumeInteractClick() ?? false))
            interacted |= TryInteractNearest();
        if (pc.WasInputKeyJustPressed(Keys.LeftMouseButton) &&
            pc.GetMousePosition(out float mx, out float my))
            interacted |= TryInteractScreen(pc, mx, my);

        float now = _elapsed;
        for (int finger = (int)ETouchIndex.Touch1; finger <= (int)ETouchIndex.Touch10; finger++)
        {
            int slot = Math.Clamp(finger, 0, _touchWasDown.Length - 1);
            pc.GetInputTouchState((ETouchIndex)finger, out float tx, out float ty, out bool down);
            if (down)
            {
                if (_touchWasDown[slot]) continue;
                _touchWasDown[slot] = true;
                _touchStartX[slot] = tx;
                _touchStartY[slot] = ty;
                _touchStartTime[slot] = now;
            }
            else if (_touchWasDown[slot])
            {
                _touchWasDown[slot] = false;
                float dx = tx - _touchStartX[slot];
                float dy = ty - _touchStartY[slot];
                if (dx * dx + dy * dy <= 28f * 28f && now - _touchStartTime[slot] <= 0.7f)
                    interacted |= TryInteractScreen(pc, _touchStartX[slot], _touchStartY[slot]);
            }
        }

        if (interacted)
        {
            _remoteSeconds = 0;
            _manualRoad = false;
            _stick.Tick(pc, false, false);
        }
        return interacted;
    }

    private string InteractInfo()
    {
        if (_context == null) return "not started";
        APlayerController? pc = UGameplayStatics.GetPlayerController(0);
        float threshold = Pal5StoryController.PickRadius((float)UWidgetLayoutLibrary.ViewportSize.Y);
        var lines = new List<string>
        {
            $"viewport={UWidgetLayoutLibrary.ViewportSize.X:0}x{UWidgetLayoutLibrary.ViewportSize.Y:0} scale={UWidgetLayoutLibrary.ViewportScale:0.00} threshold={threshold:0} near={_nearInteractHandle}",
        };
        foreach (Pal5NpcState npc in _context.Npcs.Values)
        {
            if (!_story!.CanInteract(npc)) continue;
            string screen = pc != null && ProjectNpc(pc, Pal5StoryController.PickPoint(npc)) is { } pos
                ? $"screen={pos.X:0},{pos.Y:0}" : "screen=-";
            lines.Add($"npc {npc.Handle} config={npc.NpcId} script={_data!.Config.NpcScript(npc.NpcId)} " +
                      $"pos={npc.Position.X:0},{npc.Position.Z:0} {screen}");
        }
        return string.Join("\n", lines);
    }

    private string MoveInput(string argument)
    {
        if ((!_manualRoad && _story?.Battle == null) || _pauseMenu != null || _capturePaused) return "player control unavailable";
        var parts = argument.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
        Span<float> values = stackalloc float[3];
        if (parts.Length != 3) return "usage: move right forward seconds";
        for (int i = 0; i < 3; i++)
            if (!float.TryParse(parts[i], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out values[i]) || !float.IsFinite(values[i]))
                return "bad move input";
        _remoteMove = Vector2.Clamp(new Vector2(values[0], values[1]), -Vector2.One, Vector2.One);
        _remoteSeconds = Math.Clamp(values[2], 0, 30);
        return "ok";
    }

    private void ApplyFog(Pal5Scene scene)
    {
        // UseFog=0 maps apply distance fog in the materials. Clear any
        // volume left by the preceding map, including on missing ENV data.
        if (scene.Info?.UseFog == 0 || scene.Env is not { } env || scene.FogRange is not { } range ||
            Environment.GetEnvironmentVariable("PAL5_DISABLE_FOG") == "1")
        {
            if (_fog?.Component != null) _fog.Component.FogDensity = 0f;
            return;
        }

        if (_fog == null)
        {
            _fog = UObject.SpawnActor(
                actorType: new TSubclassOf<AExponentialHeightFog>(typeof(AExponentialHeightFog)),
                spawnTransform: default,
                spawnMethod: ESpawnActorCollisionHandlingMethod.AlwaysSpawn);
        }

        if (_fog?.Component is not { } component) return;
        (float start, float end) = range;

        component.FogHeightFalloff = 0f;
        component.StartDistance = start;
        component.FogDensity = 1.2f / (end - start);
        if (Environment.GetEnvironmentVariable("PAL5_VOLUMETRIC_FOG") != "0")
        {
            // PAL5 has LightScatter=1 (radial light-shaft shader); UE's
            // volumetric fog + directional scattering is the engine-native
            // equivalent and gives crepuscular rays through the canopy.
            UPal3AssetHelper.ConfigureVolumetricFog(_fog, true, 9000f, 1.5f, 0.55f,
                1f, 0.96f, 0.88f);
        }
        component.FogInscatteringColor = new FLinearColor(
            MathF.Pow(env.FogColor.X, 2.2f), MathF.Pow(env.FogColor.Y, 2.2f),
            MathF.Pow(env.FogColor.Z, 2.2f), 1f);
    }

    private string SetDiag(bool on)
    {
        _diag = on;
        _diagSeconds = 0f;
        return $"diag={(on ? "on" : "off")}";
    }

    public string ExecutePal5Command(string command, string argument)
    {
        try
        {
            if (command == "combat") return BattleCommand(argument);
            if (_story?.Battle != null && command is "step" or "skip" or "story" or "scene" or "warp"
                or "advance" or "interact" or "game-menu" or "pause" or "camera" or "flag" or "auto-story")
                return "battle active";
            if (_capturePaused && command is "advance" or "skip" or "step" or "pause" or "scene" or "story"
                or "camera" or "warp" or "choice-pick" or "choice-demo" or "weather" or "filter" or "flag")
                return "error: resume with freeze 0 before changing simulation";
            switch (command)
            {
                case "freeze":
                    return argument switch
                    {
                        "1" or "on" => SetCapturePause(true),
                        "0" or "off" => SetCapturePause(false),
                        "" or "status" => CaptureStatus(),
                        _ => "usage: freeze [1|0|status]",
                    };
                case "camera-avoid":
                    if (argument is "on" or "off") _avoidObstacles = argument == "on";
                    return $"enabled={_avoidObstacles} arm={_sceneView?.CameraArm:0.000} clear={_sceneView?.ClearArm:0.000}";
                case "anim-log":
                    if (argument is "on" or "off" or "1" or "0")
                        Pal5ActorView.LogAnimations = argument is "on" or "1";
                    return $"anim-log={(Pal5ActorView.LogAnimations ? "on" : "off")}";
                case "diag":
                    return argument switch
                    {
                        "1" or "on" => SetDiag(true),
                        "0" or "off" => SetDiag(false),
                        _ => $"diag={(_diag ? "on" : "off")}",
                    };
                case "skinning":
                {
                    string requested = argument.Trim().ToLowerInvariant();
                    if (requested is not ("gpu" or "cpu" or "stats" or ""))
                        return "usage: skinning gpu|cpu|stats";
                    bool changed = false;
                    if (requested is "gpu" or "cpu")
                    {
                        bool enable = requested == "gpu";
                        changed = _skins.Enabled != enable;
                        _skins.Enabled = enable;
                    }
                    // Models built in CPU mode never create a SkinJob. Switching
                    // back to GPU therefore needs a fresh map/actor build.
                    if (changed && _skins.Enabled && _context?.Scene != null &&
                        _titleMenu == null && _titleBuild == null &&
                        !_sceneLoading && !_dismissSceneCover && !_actorLoading)
                    {
                        BeginSceneLoad();
                        return $"mode=gpu reloading={_context.Scene.MapId}";
                    }
                    if (changed && _skins.Enabled && (_titleMenu != null || _titleBuild != null))
                        return "mode=gpu (title actors keep previous mode until next map)";
                    return $"mode={(_skins.Enabled ? "gpu" : "cpu")} models={_actorMeshes.Count} " +
                           $"skinMiB={_skins.Bytes / 1048576d:F1} {_actorStats}";
                }
                case "voice-stats":
                    return _audio?.VoiceStats ?? "no audio";
                case "actorstats":
                    return $"mode={(_skins.Enabled ? "gpu" : "cpu")} models={_actorMeshes.Count} " +
                           $"skinMiB={_skins.Bytes / 1048576d:F1} {_actorStats}";
                case "loadstats":
                    return _sceneView?.LoadStats ?? "no scene";
                case "load-profile":
                    if (_sceneView == null) return "no scene";
                    if (argument is "on" or "off") _sceneView.Profile.TraceEnabled = argument == "on";
                    return $"trace={_sceneView.Profile.TraceEnabled}\n" +
                           (_titleIndexStats == null ? "" : _titleIndexStats + "\n") +
                           string.Join("\n", _sceneView.Profile.Describe());
                case "meshcheck":
                    return _sceneView?.CheckStaticMeshes() ?? "no scene";
                case "butterflies":
                    return _sceneView?.ButterflyStats ?? "no scene";
                case "ctr-probe":
                    var probeScene = (_titleDirector?.Context ?? _context)?.Scene;
                    return probeScene == null || _sceneView == null || _sceneView.BuildInProgress
                        ? "scene not ready" : _sceneView.ProbeCollision(probeScene, argument);
                case "memory":
                    return $"map={(_titleDirector?.Context ?? _context)?.Scene?.MapId} " +
                           $"phase={_sceneView?.BuildDetail} surface={_sceneView?.SurfaceTextureCount} " +
                           $"normal={_sceneView?.NormalTextureCount} weightsReused={_sceneView?.WeightsReused} managedMiB={GC.GetTotalMemory(false) / 1048576} " +
                           $"actors={_npcViews.Count + _playerViews.Count} actorTextures={_textures?.Count} bc={(_sceneView?.CompressedCount ?? 0) + (_textures?.Compressed ?? 0)} " +
                           UPal3AssetHelper.AssetStats;
                case "status":
                    return Status();
                case "advance":
                    _context?.AdvanceDialog();
                    return "ok";
                case "auto-story":
                    if (argument is "on" or "off" or "1" or "0") _story?.SetAutoStory(argument is "on" or "1");
                    return $"auto-story={_story?.AutoStory == true}";
                case "item-count":
                    return _context != null && int.TryParse(argument, out int item)
                        ? $"count={_context.PlayerGetItemCount(item)}" : "usage: item-count id";
                case "auto":
                    _autoDialog = argument is "1" or "on" or "true";
                    return $"auto={_autoDialog}";
                case "auto-dialogue":
                    if (argument is "1" or "on" or "true" or "0" or "off" or "false")
                        _story!.AutoDialogue = argument is "1" or "on" or "true";
                    return $"auto-dialogue={_story?.AutoDialogue == true}";
                case "skip":
                    return Skip(int.TryParse(argument, out int frames) ? frames : 60);
                case "step":
                    return Step(int.TryParse(argument, out int stepFrames) ? stepFrames : 30);
                case "filter":
                    if (_context != null && int.TryParse(argument, out int filterId))
                    {
                        _context.EffectSetFilterTexture(filterId, 0);
                        return $"filter {filterId}";
                    }
                    return "bad filter";
                case "flag":
                    {
                        string[] parts = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (_context != null && parts.Length == 2 &&
                            int.TryParse(parts[0], out int flagId) && int.TryParse(parts[1], out int flagValue))
                        {
                            _context.FlagSet(flagId, flagValue);
                            return $"flag {flagId}={flagValue}";
                        }
                        return "bad flag";
                    }
                case "game-menu":
                    return MenuAction(argument);
                case "pause":
                    if (_pauseMenu != null) ClosePause();
                    else OpenPause();
                    return _pauseMenu != null ? "pause open" : "pause closed";
                case "loading-test":
                    if (_data == null || _context?.Scene is not { } testScene) return "no scene";
                    _loading?.Dispose();
                    _loading = Pal5LoadingScreen.Create(_data, testScene);
                    _loading?.SetProgress(0.42f, "场景网格 104/245");
                    return _loading != null ? "loading shown" : "loading failed";
                case "loading-close":
                    _loading?.Dispose();
                    _loading = null;
                    return "loading closed";
                case "weather":
                    if (_context == null) return "not started";
                    string[] weatherArgs = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    int weatherType = weatherArgs.Length > 0 && int.TryParse(weatherArgs[0], out int wt) ? wt : 1;
                    int weatherCount = weatherArgs.Length > 1 && int.TryParse(weatherArgs[1], out int wc) ? wc : 240;
                    int weatherSpeed = weatherArgs.Length > 2 && int.TryParse(weatherArgs[2], out int ws) ? ws : 45;
                    _context.MapWeather(weatherType, weatherCount, weatherSpeed);
                    return $"weather {weatherType} count={weatherCount} speed={weatherSpeed}";
                case "choice-demo":
                    if (_context == null) return "not started";
                    _context.UiDialogChoose(new double[] { 20503, 24802, 72170, 72171, 72172, 70148 });
                    return "choice";
                case "choice-pick":
                    if (_context?.Choice == null || _choiceMenu == null) return "no choice";
                    if (!int.TryParse(argument, out int pick) &&
                        !_choiceMenu.TryOption(new UnrealSharp.Core.FName(argument), out pick))
                        return "bad choice";
                    if ((uint)pick >= _context.Choice.Options.Count) return "bad choice";
                    _context.ResolveChoice(pick);
                    return "picked";
                case "pause-settings":
                    if (_pauseMenu == null) return "no pause menu";
                    return MenuAction("pal4_menu_audio") == "ok" ? "settings" : "unavailable";
                case "title-skip":
                    if (_titleMenu == null) return "no title menu";
                    StartFromTitle();
                    return "ok";
                case "title-action":
                    return HandleTitleAction(argument);
                case "title-click":
                    if (_titleMenu == null) return "no title menu";
                    if (!_titleMenu.Widget.TryGetElementViewportRect(argument, out _, out _)) return "unknown title button";
                    TickTitleMenu(argument);
                    return Status();
                case "story":
                    if (_director != null && _context != null && uint.TryParse(argument, out uint storyId))
                    {
                        if (!_story!.StartScript(storyId)) return $"cannot start story {storyId}";
                        _audio?.StopLoop();
                        return $"story {storyId}";
                    }
                    return "bad story";
                case "scene":
                    if (_context != null && int.TryParse(argument, out int map))
                    {
                        _context.MapChange(0, map);
                        return $"scene {map}";
                    }
                    return "bad scene";
                case "camera":
                    return SetCamera(argument);
                case "flare":
                    if (argument is "1" or "0")
                    {
                        _flareEnabled = argument == "1";
                        UpdateFlare();
                    }
                    return $"flare={(_flareAvailable && _flareEnabled ? 1 : 0)} available={(_flareAvailable ? 1 : 0)}";
                case "scatter":
                    if (argument is "1" or "0" && _context?.Scene is { } scene)
                    {
                        _scatterEnabled = argument == "1";
                        UpdateScatterExposure(scene.Info?.ScatterExposure ?? 0.03f);
                    }
                    return $"scatter={(_scatter != null && _scatterEnabled ? 1 : 0)}";
                case "exposure":
                    return ChangeExposure(argument);
                case "grassshadow":
                    _sceneView?.SetGrassShadows(argument != "0");
                    return $"grassshadow {(argument != "0")}";
                case "treeshadow":
                    _sceneView?.SetTreeShadows(argument != "0");
                    return $"treeshadow {(argument != "0")}";
                case "terrashadow":
                    _sceneView?.SetTerrainShadows(argument != "0");
                    return $"terrashadow {(argument != "0")}";
                case "objshadow":
                    _sceneView?.SetObjectShadows(argument != "0");
                    return $"objshadow {(argument != "0")}";
                case "sun":
                    if (_sun == null || !float.TryParse(argument, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out float sunIntensity))
                        return "usage: sun <intensity>";
                    _sun.LightComponent.Intensity = sunIntensity;
                    return $"sun {sunIntensity:0.00}";
                case "move":
                    return MoveInput(argument);
                case "interact":
                    if (_context == null || _director == null) return "not started";
                    if (string.IsNullOrWhiteSpace(argument))
                        return TryInteractNearest() ? "ok" : "no target";
                    if (int.TryParse(argument, out int interactHandle))
                        return TryInteractNpc(interactHandle) ? $"ok {interactHandle}" : "cannot interact";
                    return "usage: interact [handle]";
                case "interact-info":
                    return InteractInfo();
                case "effects":
                    if (_context == null) return "not started";
                    return $"context={_context.ScriptEffects.Count} {_effects?.Describe() ?? "no view"}";
                case "warp":
                    return Warp(argument);
                case "exec":
                    UPal3DebugOverlay.ExecConsoleCommand(argument);
                    return "ok";
                case "tip-preview":
                    if (_context == null) return "not started";
                    if (int.TryParse(argument, out int messageId) && _context.Data.Config.String(messageId) == null)
                        return "unknown message";
                    _context.UiMessage(argument);
                    return "ok";
                case "ui-status":
                    return UiStatus();
                case "npcs":
                    return NpcStatus();
                case "quit":
                    if (_capturePaused) SetCapturePause(false);
                    _returnToLauncher = true;
                    return "quitting";
                default:
                    return $"unknown pal5 command '{command}'";
            }
        }
        catch (Exception error)
        {
            return "error: " + error.Message;
        }
    }

    private string NpcStatus()
    {
        if (_context == null) return "not started";
        var text = new System.Text.StringBuilder();
        foreach (Pal5NpcState npc in _context.Npcs.Values.OrderBy(n => n.Handle))
        {
            bool view = _npcViews.ContainsKey(npc.Handle);
            text.Append($"{npc.Handle}:{npc.ModelId}@{npc.Position.X:0},{npc.Position.Y:0},{npc.Position.Z:0}" +
                        $" vis={(npc.Visible ? 1 : 0)} view={(view ? 1 : 0)}" +
                        $" anim={npc.Animation} clip={(npc.HasAnimationClip ? "ok" : "bind")}; ");
        }
        return text.ToString();
    }

    private string UiStatus()
    {
        FVector2D origin = default, size = default;
        bool visible = false;
        if (_dialogWidget is { Visible: true })
            visible = _dialogWidget.Widget.TryGetElementViewportRect("dialog_root", out origin, out size);
        string speaker = string.Empty;
        if (_context?.Dialog is { Speaker: int handle } && _context.Npcs.TryGetValue(handle, out var npc))
            speaker = $"{handle}:{_data?.Config.NpcName(npc.NpcId)}";
        return $"widget={_dialogWidget != null} visible={visible} origin={origin.X:0},{origin.Y:0} " +
               $"size={size.X:0},{size.Y:0} dialog={_context?.Dialog != null} tip={_tips.Visible} " +
               $"speaker='{speaker}' text='{_context?.Dialog?.VisibleText}' fade={_context?.FadeAlpha:0.00} " +
               $"dialogRefreshes={_dialogRefreshes} fadeWrites={_fadeWrites} mapWrites={_hud?.MapWrites ?? 0} " +
               $"slotWrites={_pauseMenu?.RowWrites ?? 0} pageRefreshes={_pauseMenu?.PageRefreshes ?? 0}";
    }

    private string Status()
    {
        if (_context == null) return "not started";
        string dialog = _context.Dialog?.VisibleText.Replace('\n', ' ') ?? "-";
        string player = _context.Players.TryGetValue(_context.MainPlayerId, out var hero)
            ? $"player={hero.Position.X:0},{hero.Position.Y:0},{hero.Position.Z:0} anim={hero.Animation}" : "";
        var active = _titleDirector?.Context ?? _context;
        return $"scene={active.Scene?.Name ?? "-"} map={active.Scene?.MapId ?? 0} " +
               $"npcs={active.Npcs.Count} dialog='{dialog}' fad={_context.FadeAlpha:0.00} " +
               $"title={(_titleMenu != null ? 1 : 0)} music={active.MusicId} " +
               $"eye={_context.CameraEye.X:0},{_context.CameraEye.Y:0},{_context.CameraEye.Z:0} " +
               $"look={_context.CameraLook.X:0},{_context.CameraLook.Y:0},{_context.CameraLook.Z:0} " +
               $"flag{_context.Data.Profile.StoryFlag}={_context.StoryProgress} finished={_context.Finished} " +
               $"lastmsg='{_context.LastMessage}' filter={_context.FilterTextureId} cameraSe={_context.CameraSeId} " +
               $"events={_context.EventCount} choices={_context.Choice?.Options.Count ?? 0} menu={_pauseMenu?.Page ?? "none"} " +
               $"quest={_context.QuestId} party={_context.Players.Count} trigger={_context.StoryTrigger ?? 0} exit={_context.ExitTrigger ?? 0} " +
               (_director?.Error is { } error ? $"error='{error.Message}' " : "") +
               $"control={(_manualRoad ? 1 : 0)} {player} loading={(_sceneLoading || _dismissSceneCover || _titleBuild != null ? 1 : 0)} {CaptureStatus()} battle={_story?.Battle?.Team.Id ?? 0}";
    }

    private string Step(int frames)
    {
        if (_director == null || _context == null) return "not started";
        bool previous = _context.AutoAdvanceDialogs;
        _context.AutoAdvanceDialogs = false;
        for (int i = 0; i < Math.Clamp(frames, 1, 100000); i++)
        {
            _director.Update(1f / 30f);
            if (_context.IsDialogOpen || _context.Finished || _director.AwaitingBattle) break;
        }
        _context.AutoAdvanceDialogs = previous;
        return Status();
    }

    private string Skip(int frames)
    {
        if (_director == null || _context == null) return "not started";
        bool previous = _context.AutoAdvanceDialogs;
        bool fast = _director.FastForward;
        _context.AutoAdvanceDialogs = true;
        _director.FastForward = true;
        for (int i = 0; i < Math.Clamp(frames, 1, 10000); i++) _director.Update(1f / 30f);
        _director.FastForward = fast;
        _context.AutoAdvanceDialogs = previous;
        return Status();
    }

    private string SetCamera(string argument)
    {
        if (_context == null) return "not started";
        string[] parts = argument.Split(',', ' ');
        if (parts.Length < 6) return "usage: camera ex,ey,ez,lx,ly,lz";
        float[] values = new float[6];
        for (int i = 0; i < 6; i++)
        {
            if (!float.TryParse(parts[i], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out values[i])) return "bad number";
        }

        var eye = new Vector3(values[0], values[1], values[2]);
        var look = new Vector3(values[3], values[4], values[5]);
        if (!float.IsFinite((look - eye).LengthSquared()) || (look - eye).LengthSquared() < 0.001f)
            return "invalid camera pose";
        if (_titleOrbit)
        {
            if (parts.Length > 6)
            {
                if (!float.TryParse(parts[6], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float fov) || !(fov > 10 && fov < 170))
                    return "bad title fov";
                _titleFov = fov;
            }
            _titleCameraFixed = null;
            _titleEye = eye;
            _titleForward = Vector3.Normalize(look - eye);
            _titleCameraData = true;
        }
        _context.SetCameraPose(eye, look);
        return Status();
    }

    private string Warp(string argument)
    {
        if (_context == null) return "not started";
        string[] parts = argument.Split(',', ' ');
        if (parts.Length < 2 ||
            !float.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float x) ||
            !float.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float z))
            return "usage: warp x,z";
        _context.PlayerSetPos(x, z);
        return Status();
    }

    private void ReleaseFilterTexture()
    {
        if (_filterTexture == null) return;
        _filterWidget?.SetElementImage("filter", null!, 0f, 0f, 1f, 1f);
        UPal3AssetHelper.ReleaseTransientAsset(_filterTexture);
        _filterTexture = null;
    }

    private static void RemoveOverlay(ref URuntimeJsonWidget? widget)
    {
        if (widget != null && widget.IsValid()) URuntimeJsonWidgetLibrary.RemoveJsonWidget(widget);
        widget = null;
    }

    private void DisposeSession()
    {
        ReleaseBattleView(resume: false);
        if (_capturePaused) SetCapturePause(false);
        if (_director != null)
        {
            _director.Context.MarkFinished();
            _story!.Dispose();
            _story = null;
        }

        _weather?.Dispose();
        _weather = null;
        ReleaseTitleActors();
        _titleBuild?.Dispose();
        _titleBuild = null;
        _storyLoadingPrepared = false;
        _loadingSceneBase = 0f;
        _loadingSceneScale = 0.9f;
        _loading?.Dispose();
        _loading = null;
        _sceneLoading = false;
        _actorLoading = false;
        _dismissSceneCover = false;
        _shownSceneVersion = -1;
        _titleMenu?.Dispose();
        _titleMenu = null;
        ClosePause();
        _choiceMenu?.Dispose();
        _choiceMenu = null;
        _mapNameEffect?.Dispose();
        _mapNameEffect = null;
        _cameraSeEffect?.Dispose();
        _cameraSeEffect = null;
        _shownNameRevision = 0;
        _shownCameraSeRevision = 0;
        _tips.Dispose();
        _hud?.Dispose();
        _hud = null;
        _dialogWidget?.Dispose();
        _dialogWidget = null;
        RemoveOverlay(ref _fadeWidget);
        RemoveOverlay(ref _filterWidget);
        ReleaseFilterTexture();
        _shownFilterId = -1;
        _manualRoad = false;
        _remoteSeconds = 0;
        _stick.Dispose();
        _returnToLauncher = false;
        _elapsed = 0f;
        _clips.Clear();
        _skins.Clear();
        _actorMeshes.Clear();
        _actorStats = default;
        _failedModels.Clear();

        foreach (ActorEntry entry in _npcViews.Values) entry.Dispose();
        foreach (ActorEntry entry in _playerViews.Values) entry.Dispose();
        _npcViews.Clear();
        _playerViews.Clear();
        _effects?.Dispose();
        _effects = null;
        _sceneView?.Dispose();
        _sceneView = null;
        _textures?.Dispose();
        _textures = null;
        _audio?.Dispose();
        _audio = null;
        _movies?.Dispose();
        _movies = null;
        foreach (UTexture2D portrait in _portraits.Values) UPal3AssetHelper.ReleaseTransientAsset(portrait);
        _portraits.Clear();
        _portraitOrder.Clear();
        _scatter = null;
        if (_camera is { } camera && camera.IsValid()) camera.DestroyActor();
        _camera = null;
        _cameraLens = null;
        if (_fog is { } fog && fog.IsValid()) fog.DestroyActor();
        _fog = null;
        if (_sun is { } sun && sun.IsValid()) sun.DestroyActor();
        _sun = null;
        // Restore the host level to engine defaults (setter-only bindings).
        foreach (ADirectionalLight light in _levelSuns)
            if (light.IsValid() && light.LightComponent != null) light.LightComponent.Intensity = 10f;
        _levelSuns.Clear();
        foreach (ASkyLight sky in _levelSkies)
            if (sky.IsValid() && sky.LightComponent != null) sky.LightComponent.Intensity = 1f;
        _levelSkies.Clear();
        foreach (AExponentialHeightFog levelFog in _levelFogs)
            if (levelFog.IsValid() && levelFog.Component != null) levelFog.Component.FogDensity = 0.02f;
        _levelFogs.Clear();
        foreach (ASkyAtmosphere atmosphere in _levelAtmospheres)
            if (atmosphere.IsValid() && atmosphere.SkyAtmosphereComponent != null)
                atmosphere.SkyAtmosphereComponent.SetVisibility(true);
        _levelAtmospheres.Clear();
        foreach (AStaticMeshActor mesh in _levelMeshes)
            if (mesh.IsValid() && mesh.StaticMeshComponent != null)
            {
                mesh.StaticMeshComponent.CastShadow = true;
                mesh.StaticMeshComponent.SetVisibility(true);
            }
        _levelMeshes.Clear();
        _levelLightingSuppressed = false;
        _started = false;
        _saves = null;
        _data = null;
    }

    private sealed class ActorEntry(AActor actor, Pal5ActorView view) : IDisposable
    {
        public AActor Actor { get; } = actor;
        public Pal5ActorView View { get; } = view;

        public void Dispose()
        {
            View.Dispose();
            if (Actor.IsValid()) Actor.DestroyActor();
        }
    }
}
