using System.Text.Json.Nodes;
using GameHost.Contracts;
using Pal4.Core.Formats;
using Pal5.Core.Formats;
using Pal5.Core.Game;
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
    private Pal5ScriptContext? _context;
    private Pal5LuaDirector? _director;
    private Pal5TextureCache? _textures;
    private Pal5AudioPlayback? _audio;
    private Pal5MoviePlayback? _movies;
    private Pal5SceneView? _sceneView;
    private readonly Dictionary<int, ActorEntry> _npcViews = new();
    private readonly Dictionary<int, ActorEntry> _playerViews = new();
    private readonly Dictionary<(uint ModelId, int AnimationId), Pal4Animation?> _clips = new();
    private readonly HashSet<uint> _failedModels = new();
    private readonly Dictionary<string, UTexture2D> _portraits = new(StringComparer.OrdinalIgnoreCase);
    private AActor? _camera;
    private UCameraComponent? _cameraLens;
    private URuntimeJsonWidget? _dialogWidget;
    private URuntimeJsonWidget? _fadeWidget;
    private URuntimeJsonWidget? _filterWidget;
    private URuntimeJsonWidget? _advanceWidget;
    private Pal5TitleMenu? _titleMenu;
    private Pal5Hud? _hud;
    private Pal5ChoiceMenu? _choiceMenu;
    private Pal5PauseMenu? _pauseMenu;
    private string _hudMapName = string.Empty;
    private float _hudMapTimer;
    private Pal5LoadingScreen? _loading;
    private Pal5WeatherView? _weather;
    private bool _sceneLoading;
    private int _loadingSceneVersion;
    private UTexture2D? _filterTexture;
    private int _shownFilterId = -1;
    private AExponentialHeightFog? _fog;
    private ADirectionalLight? _sun;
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
    private bool _autoDialog;
    private float _dialogShownTime;
    private float _autoDialogSeconds;
    private bool _started;
    private bool _returnToLauncher;
    private bool _capturePaused;
    private float _elapsed;
    private readonly HashSet<uint> _startedStoryScripts = new();
    private uint? _nextStoryScript;
    private float _nextStoryDelay;
    private bool _autoStory;

    public bool ReturnToLauncherRequested => _returnToLauncher;

    public override void BeginPlay()
    {
        base.BeginPlay();
        // Keep the capture hotkey available when the world clock is stopped.
        TickableWhenPaused = true;
        try
        {
            StartStory(ResolveDataPath());
        }
        catch (Exception error)
        {
            UnrealSharp.Log.UnrealLogger.LogError("Pal5", $"[pal5] startup failed: {error}");
        }
    }

    public override void Tick(float deltaTime)
    {
        base.Tick(deltaTime);
        if (!_started || _director == null || _context == null) return;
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
            if (_titleMenu != null)
            {
                TickTitleMenu();
                return;
            }

            if (_pauseMenu != null)
            {
                TickPauseMenu(dt);
                _audio?.Tick(dt);
                return;
            }

            if (PauseRequested())
            {
                OpenPause();
                TickPauseMenu(dt);
                _audio?.Tick(dt);
                return;
            }

            if (_sceneLoading)
            {
                StepSceneLoading(dt);
                _audio?.Tick(dt);
                return;
            }

            _director.Update(dt);
            SyncChoiceMenu();
            AdvanceStory(dt);
            _audio?.Tick(dt);
            if (_context.MoviePlaying && _movies != null && !_movies.Tick()) _context.EndMovie();
            if (_context.SceneVersion != _shownSceneVersion)
            {
                BeginSceneLoad();
                StepSceneLoading(dt);
                return;
            }

            SyncActors();
            UpdateCamera(dt);
            SyncOverlays(dt);
        }
        catch (Exception error)
        {
            UnrealSharp.Log.UnrealLogger.LogError("Pal5", $"[pal5] tick failed: {error}");
        }
    }

    public override void EndPlay(EEndPlayReason endPlayReason)
    {
        DisposeSession();
        base.EndPlay(endPlayReason);
    }

    public void StartStory(string? dataPath)
    {
        if (string.IsNullOrWhiteSpace(dataPath))
        {
            throw new DirectoryNotFoundException(
                "PAL5 data directory is not configured. Set PAL5_DATA or the pal5 DataPath in GameHost.");
        }

        DisposeSession();
        _data = Pal5GameData.Load(dataPath);
        _textures = new Pal5TextureCache();
        _audio = new Pal5AudioPlayback(_data);
        _movies = new Pal5MoviePlayback(_data);
        _context = new Pal5ScriptContext(_data);
        _context.AutoAdvanceDialogs = false;
        _director = new Pal5LuaDirector(_context);
        // The opening movie is skipped until Bink playback is wired; the
        // script's WaitForCgEnd then completes immediately.
        _context.MovieRequested += id =>
        {
            // The opening CG is 136 MiB of Bink 1; conversion is opt-in until
            // the cached MP4 path has been validated on a clean machine.
            if (Environment.GetEnvironmentVariable("PAL5_PLAY_CG") == "1") _movies.Play(id);
            else _context.EndMovie();
        };
        _context.MusicRequested += (id, volume) => _audio.PlayMusic(id, volume);
        _context.MusicFadeInRequested += milliseconds => _audio.FadeIn(milliseconds);
        _context.MusicFadeOutRequested += milliseconds => _audio.FadeOut(milliseconds);
        _context.SoundRequested += (id, volume) => _audio.PlaySound(id, volume);
        _context.SoundLoopRequested += (id, volume) => _audio.PlaySoundLoop(id, volume);
        _context.VoiceRequested += stringId => _audio.PlayVoice(stringId);
        _context.VoiceStopRequested += _audio.StopVoice;
        float.TryParse(Environment.GetEnvironmentVariable("PAL5_AUTO_DIALOG_SECONDS"),
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture,
            out _autoDialogSeconds);
        _autoDialog = Environment.GetEnvironmentVariable("PAL5_AUTO_DIALOG") == "1";
        _autoStory = Environment.GetEnvironmentVariable("PAL5_AUTO_STORY") != "0";
        _startedStoryScripts.Add(1);
        _startedStoryScripts.Add(7001);
        SpawnCamera();
        CreateOverlays();
        _hud = Pal5Hud.Create();
        _weather = new Pal5WeatherView(this);
        _started = true;
        // Automation (PAL5_AUTO_STORY=0) drives scripts directly and must not
        // block on the interactive title menu.
        if (_autoStory) _titleMenu = Pal5TitleMenu.Create(_data);
        UnrealSharp.Log.UnrealLogger.Log("Pal5", $"[pal5] story started from {_data.Vfs.Root}");
    }

    private static string? ResolveDataPath()
    {
        string? path = Environment.GetEnvironmentVariable("PAL5_DATA");
        if (!string.IsNullOrWhiteSpace(path)) return path;
        string? configured = GameHostServices.DataPaths?.Get("pal5");
        if (!string.IsNullOrWhiteSpace(configured)) return configured;
        const string steam = @"E:\Program Files (x86)\Steam\steamapps\common\Chinese Paladin 5";
        return Directory.Exists(Path.Combine(steam, "Config", "Data")) ? steam : null;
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
        // PAL5's D3D9 pipeline uses HDR + glow + dynamic eye adaptation
        // (Config/option.ini HDR=1 Glow=1; the apitrace shows 64x360 glow
        // ping-pong RTs and a 32x180 luminance pass). Keep UE's tone curve and
        // auto exposure on instead of the flat PAL4-style linear output;
        // PAL5_HDR=0 restores the old linear look for A/B.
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
        display.MeteringMode = hdr ? EAutoExposureMethod.AEM_Histogram : EAutoExposureMethod.AEM_Manual;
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
        try
        {
            // Above the HUD (101): the HUD's full-screen canvas otherwise
            // swallows touch before the dialog's 继续 button sees it.
            _dialogWidget = URuntimeJsonWidgetLibrary.CreateJsonWidgetFromFile(
                LayoutFolder + "Pal5Dialog.json", 110, true);
        }
        catch (Exception error)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] dialog layout missing: {error.Message}");
        }

        try
        {
            double dpi = Math.Max(0.001, UWidgetLayoutLibrary.ViewportScale);
            float s = (float)(1.0 / dpi);
            var advance = new JsonObject
            {
                ["root"] = new JsonObject
                {
                    ["type"] = "canvas",
                    ["children"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["type"] = "button",
                            ["id"] = "dialog_advance",
                            ["anchor"] = "bottom_right",
                            ["position"] = new JsonArray(-40 * s, -40 * s),
                            ["size"] = new JsonArray(230 * s, 74 * s),
                            ["text"] = "继续 ▶",
                            ["fontSize"] = 28 * s,
                            ["align"] = "center",
                            ["color"] = new JsonArray(0.95, 0.88, 0.68, 1),
                            ["normalColor"] = new JsonArray(0.10f, 0.26f, 0.24f, 0.88f),
                            ["hoverColor"] = new JsonArray(0.18f, 0.42f, 0.34f, 0.95f),
                            ["pressedColor"] = new JsonArray(0.26f, 0.54f, 0.42f, 1),
                        },
                    },
                },
            };
            // Separate interactive widget: the dialog layout is a display
            // widget and a passive-layer touch never reached its button.
            _advanceWidget = URuntimeJsonWidgetLibrary.CreateJsonWidget(
                advance.ToJsonString(), 112);
            _advanceWidget?.SetElementVisible("dialog_advance", false);
        }
        catch (Exception error)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] advance button missing: {error.Message}");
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
                // Keep the fade below the CG widget (125) so the opening
                // fade-out does not black out the movie itself.
                _fadeWidget = URuntimeJsonWidgetLibrary.CreateJsonWidgetFromFile(
                    LayoutFolder + "Pal5Fade.json", 120, false);
                _fadeWidget?.SetElementRenderOpacity("fade", 0f);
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
        _loadingSceneVersion = _context.SceneVersion;
        foreach (ActorEntry entry in _npcViews.Values) entry.Dispose();
        foreach (ActorEntry entry in _playerViews.Values) entry.Dispose();
        _npcViews.Clear();
        _playerViews.Clear();

        Pal5MapInfo? info = scene.Info;
        // .env Ambient is authored as an RGB ambience; MapInfo Ambient/PreLit
        // are per-map scalars. The original terrain shader adds MapInfo
        // Ambient to the sun term and multiplies by the baked vertex color.
        float envAmbient = scene.Env is { } env
            ? (env.Ambient.X + env.Ambient.Y + env.Ambient.Z) / 3f
            : 0.6f;
        float amb = info?.Ambient ?? envAmbient;
        float ambientScale = float.TryParse(
            Environment.GetEnvironmentVariable("PAL5_AMBIENT_SCALE"),
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out float ambientOverride)
            ? ambientOverride
            : 1f;
        Pal5SurfaceMaterial.Ambient = Math.Clamp(
            (0.18f + 0.42f * amb) * ambientScale, 0.05f, 0.8f);

        _loading?.Dispose();
        _loading = Pal5LoadingScreen.Create(_data, scene);
        _sceneView ??= new Pal5SceneView(this);
        _sceneView.BeginBuild(_data, scene, ambientScale);
        _hudMapName = _data.Config.MapName(scene.MapId) ?? scene.Name;
        _hudMapTimer = 6f;
        SuppressLevelLighting();
        if (Environment.GetEnvironmentVariable("PAL5_DISABLE_FOG") != "1") ApplyFog(scene.Env);
        ApplyLighting(scene);
        ConfigureScatter(scene);
        _clips.Clear();
        _sceneLoading = true;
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

            UGameplayStatics.GetAllActorsOfClass<ASkyAtmosphere>(out IList<ASkyAtmosphere> atmospheres);
            foreach (ASkyAtmosphere atmosphere in atmospheres)
            {
                _levelAtmospheres.Add(atmosphere);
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

        bool done = _sceneView.StepBuild(3, 6);
        _loading?.SetProgress(_sceneView.BuildProgress, _sceneView.BuildDetail);
        if (!done) return;

        Pal5Scene? scene = _context?.Scene;
        _shownSceneVersion = _loadingSceneVersion;
        _sceneLoading = false;
        _loading?.Dispose();
        _loading = null;
        if (scene != null)
        {
            UnrealSharp.Log.UnrealLogger.Log("Pal5",
                $"[pal5] map {scene.MapId} '{scene.Name}' shown: {scene.PatchCount} patches, {scene.Nod.Nodes.Count} nodes");
        }
    }

    private void SyncActors()
    {
        if (_data == null || _context == null) return;
        var live = new HashSet<int>(_context.Npcs.Keys);
        foreach (int handle in _npcViews.Keys.Where(handle => !live.Contains(handle)).ToList())
        {
            _npcViews[handle].Dispose();
            _npcViews.Remove(handle);
        }

        foreach (Pal5NpcState npc in _context.Npcs.Values)
        {
            if (!npc.Visible) continue;
            if (!_npcViews.TryGetValue(npc.Handle, out ActorEntry? entry))
            {
                entry = CreateActorEntry((uint)npc.ModelId);
                if (entry == null) continue;
                _npcViews[npc.Handle] = entry;
            }

            Pal4Animation? clip = npc.Animation >= 0 ? LoadClip((uint)npc.ModelId, npc.Animation, entry.View.BoneCount) : null;
            entry.View.Update(_data, npc.Position, npc.Facing, npc.AnimationTime, clip, npc.Visible);
        }

        var livePlayers = new HashSet<int>(_context.Players.Keys);
        foreach (int model in _playerViews.Keys.Where(model => !livePlayers.Contains(model)).ToList())
        {
            _playerViews[model].Dispose();
            _playerViews.Remove(model);
        }

        foreach (Pal5PlayerState player in _context.Players.Values)
        {
            if (!player.Visible) continue;
            if (!_playerViews.TryGetValue(player.ModelId, out ActorEntry? entry))
            {
                entry = CreateActorEntry((uint)player.ModelId);
                if (entry == null) continue;
                _playerViews[player.ModelId] = entry;
            }

            entry.View.Update(_data, player.Position, player.Facing, 0f, null, true);
        }
    }

    private ActorEntry? CreateActorEntry(uint modelId)
    {
        if (_failedModels.Contains(modelId)) return null;
        try
        {
            AActor actor = UObject.SpawnActor(
                actorType: new TSubclassOf<AActor>(typeof(AActor)),
                spawnTransform: default,
                spawnMethod: ESpawnActorCollisionHandlingMethod.AlwaysSpawn)
                ?? throw new InvalidOperationException("Cannot spawn PAL5 actor.");
            var view = new Pal5ActorView(actor, _data!, modelId, _textures!);
            return new ActorEntry(actor, view);
        }
        catch (Exception error)
        {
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
        if (_context.ShakeSeconds > 0f)
        {
            float t = _elapsed * 31f;
            float amount = _context.ShakeStrength;
            eye += new Vector3(MathF.Sin(t) * amount, MathF.Cos(t * 1.7f) * amount, MathF.Sin(t * 0.6f) * amount);
        }

        FVector ueEye = Pal5SceneView.Pal5ToUnreal(eye.X, eye.Y, eye.Z);
        FVector ueLook = Pal5SceneView.Pal5ToUnreal(look.X, look.Y, look.Z);
        _camera.SetActorLocation(ueEye);
        _camera.SetActorRotation(new FRotator(ueLook - ueEye));
        if (_cameraLens != null) _cameraLens.FieldOfView = _context.CameraFieldOfView;
        _sceneView?.UpdateSky(eye);
        _sceneView?.UpdateSceneMotion(_elapsed);
        _weather?.Tick(_elapsed, _context, eye, look);
    }

    private void SyncOverlays(float deltaTime)
    {
        if (_context == null) return;
        Pal5DialogState? dialog = _context.Dialog;
        if (_dialogWidget != null)
        {
            _dialogWidget.SetElementVisible("dialog_root", dialog != null);
            if (dialog != null)
            {
                string speaker = string.Empty;
                if (dialog.Speaker is int handle && _context.Npcs.TryGetValue(handle, out Pal5NpcState? npc))
                {
                    speaker = _data?.Config.NpcName(npc.NpcId) ?? string.Empty;
                }

                _dialogWidget.SetElementText("speaker", speaker);
                _dialogWidget.SetElementText("text", dialog.VisibleText);
                SyncPortrait(dialog);
            }
        }

        if (dialog == null)
        {
            _dialogWidget?.SetElementVisible("portrait_left", false);
            _dialogWidget?.SetElementVisible("portrait_right", false);
        }

        _hudMapTimer = MathF.Max(0f, _hudMapTimer - deltaTime);
        _hud?.ShowMap(_hudMapName, MathF.Min(1f, _hudMapTimer));
        SyncFilter();
        _fadeWidget?.SetElementRenderOpacity("fade", _context.FadeWhite ? 0f : _context.FadeAlpha);
        _fadeWidget?.SetElementRenderOpacity("fade_white", _context.FadeWhite ? _context.FadeAlpha : 0f);

        bool clickedAdvance = false;
        if (_advanceWidget != null)
        {
            _advanceWidget.SetElementVisible("dialog_advance", dialog != null);
            if (dialog != null && _advanceWidget.ConsumeClickedButton(out var advanceId) &&
                advanceId.ToString() == "dialog_advance")
            {
                clickedAdvance = true;
            }
        }

        if (dialog != null && _dialogWidget != null &&
            _dialogWidget.ConsumeClickedButton(out var dialogId))
        {
            string clicked = dialogId.ToString();
            clickedAdvance |= clicked is "dialog_advance" or "dialog_advance_area";
        }

        APlayerController? controller = UGameplayStatics.GetPlayerController(0);
        bool advance = clickedAdvance || (controller != null &&
                       (controller.WasInputKeyJustPressed(Keys.SpaceBar) ||
                        controller.WasInputKeyJustPressed(Keys.Enter) ||
                        controller.WasInputKeyJustPressed(Keys.LeftMouseButton) ||
                        controller.WasInputKeyJustPressed(Keys.Gamepad_FaceButton_Bottom)));
        if (_context.MoviePlaying && advance)
        {
            _movies?.Skip();
            _context.EndMovie();
        }

        if (dialog != null && _context.Choice == null)
        {
            _dialogShownTime += deltaTime;
            float hold = dialog.IsMessage
                ? MathF.Max(_autoDialogSeconds, 2.5f)
                : _autoDialogSeconds > 0f || _autoDialog
                    ? MathF.Max(_autoDialogSeconds, _audio?.VoiceHoldSeconds ?? 0f)
                    : 0f;
            if (advance || _autoDialog || (hold > 0f && _dialogShownTime >= hold))
            {
                _context.AdvanceDialog();
                _dialogShownTime = 0f;
            }
        }
        else
        {
            _dialogShownTime = 0f;
        }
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

        DdsImage? image;
        try
        {
            image = _data.LoadOverlayImage(id);
        }
        catch (InvalidDataException error)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] filter {id} unreadable: {error.Message}");
            _filterWidget.SetElementVisible("filter", false);
            return;
        }

        if (image == null)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] filter {id} is missing");
            _filterWidget.SetElementVisible("filter", false);
            return;
        }

        // The UI masks are white/transparent alpha letterboxes; draw black
        // where the mask is opaque so the result matches PAL5's cinematic bars.
        byte[] black = new byte[image.Pixels.Length];
        for (int i = 3; i < image.Pixels.Length; i += 4)
        {
            black[i] = image.Pixels[i];
        }

        _filterTexture = UPal3AssetHelper.CreateMippedTextureFromRgba(image.Width, image.Height, black);
        if (_filterTexture == null)
        {
            _filterWidget.SetElementVisible("filter", false);
            return;
        }

        _filterWidget.SetElementImage("filter", _filterTexture, 0f, 0f, 1f, 1f);
        _filterWidget.SetElementVisible("filter", true);
        UnrealSharp.Log.UnrealLogger.Log("Pal5", $"[pal5] filter {id} {image.Width}x{image.Height}");
    }

    private void SyncPortrait(Pal5DialogState dialog)
    {
        if (_dialogWidget == null || _data == null) return;
        string? sheet = null;
        if (dialog.Speaker is int handle && _context!.Npcs.TryGetValue(handle, out Pal5NpcState? npc))
        {
            sheet = npc.ModelId switch
            {
                1 => "bq-l@",
                2 => "bq-t@",
                4 => "bq-m@",   // 小蛮 (npcdata 3 -> model 4)
                8 => "bq-l1@",  // 龙幽 (npcdata 4 -> model 8)
                104 => "bq-2NPC2@",
                106 => "bq-2NPC8@",
                _ => null,
            };
        }

        if (sheet == null || !TryLoadPortrait(sheet, out UTexture2D? texture))
        {
            _dialogWidget.SetElementVisible("portrait_left", false);
            _dialogWidget.SetElementVisible("portrait_right", false);
            return;
        }

        const int columns = 5;
        int index = Math.Clamp(dialog.Expression, 0, 19);
        float u0 = (index % columns) / (float)columns;
        float v0 = (index / columns) / 4f;
        string id = dialog.Side == 0 ? "portrait_left" : "portrait_right";
        _dialogWidget.SetElementVisible(dialog.Side == 0 ? "portrait_right" : "portrait_left", false);
        _dialogWidget.SetElementVisible(id, true);
        _dialogWidget.SetElementImage(id, texture!, u0, v0, u0 + 1f / columns, v0 + 0.25f);
    }

    private bool TryLoadPortrait(string sheet, out UTexture2D? texture)
    {
        if (_portraits.TryGetValue(sheet, out texture)) return texture != null;
        texture = null;
        byte[]? bytes = _data?.LoadUiImage(sheet);
        if (bytes != null)
        {
            try
            {
                DdsImage image = DdsReader.Read(bytes);
                texture = UPal3AssetHelper.CreateMippedTextureFromRgba(image.Width, image.Height, image.Pixels);
            }
            catch (InvalidDataException)
            {
                texture = null;
            }
        }

        if (texture != null) _portraits[sheet] = texture;
        return texture != null;
    }

    private void ConfigureScatter(Pal5Scene scene)
    {
        if (_cameraLens == null) return;
        if (_scatter != null) _cameraLens.RemoveBlendable(_scatter);
        _scatter = null;
        _flareAvailable = false;
        if (scene.Env is not { SkyboxAssetId: not null } env ||
            Environment.GetEnvironmentVariable("PAL5_DISABLE_SKY") == "1") return;
        // 25745221 has exposure 0.03 even though the opening map omits
        // scatterExp. An explicit zero in MapInfo still disables the pass.
        float exposure = scene.Info?.ScatterExposure ?? 0.03f;
        // Only the daylight dome 2003 is confirmed to draw this sun. Other
        // skies may have a moon or no disc at all. Flare and scatter are independent.
        bool daylight = env.SkyboxAssetId == 2003;
        if (exposure <= 0f && !daylight) return;
        var parent = UObject.StaticLoadObject<UMaterialInterface>(
            "/Game/PAL5/Materials/M_Pal5Scatter.M_Pal5Scatter");
        if (parent == null) return;
        _scatter = MaterialLibrary.CreateDynamicMaterialInstance(parent);
        if (_scatter == null) return;
        Vector3 sun = -env.SunRay;
        _scatter.SetVectorParameterValue(new UnrealSharp.Core.FName("SunDirection"),
            new FLinearColor(sun.Z, -sun.X, sun.Y, 1));
        UpdateScatterExposure(exposure);
        _flareAvailable = daylight && _data != null && _sceneView?.BindSunTextures(_data, _scatter) == true;
        UpdateFlare();
        _scatter.SetScalarParameterValue(new UnrealSharp.Core.FName("SkyDistance"),
            scene.Info?.VisLenScale is > 0f and < 50000f ? scene.Info.VisLenScale.Value : 3600f);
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

        // A second directional light competes with the sun for forward
        // shading (UE logs a warning and picks one by brightness), so the
        // ambient fill is carried by the material's Ambient emissive term
        // instead of a fill light.
        ConfigureExposure(info);
    }

    /// <summary>
    /// PAL5's HDR chain scales the scene by MapInfo HDRExp before the filmic
    /// final pass, so the retail shots read much darker than UE's histogram
    /// auto-exposure. Use a fixed exposure derived from HDRExp instead.
    /// </summary>
    private void ConfigureExposure(Pal5MapInfo? info)
    {
        if (_cameraLens == null || Environment.GetEnvironmentVariable("PAL5_HDR") == "0") return;
        float hdrExp = info?.HDRExp ?? 0.08f;
        float ev = 0.2f + MathF.Log2(MathF.Max(hdrExp, 0.005f) / 0.08f);
        ev = _exposureOverride ?? EnvFloat("PAL5_EXPOSURE_EV", ev);
        FPostProcessSettings display = _cameraLens.PostProcessSettings;
        display.Override_AutoExposureMethod = true;
        display.MeteringMode = EAutoExposureMethod.AEM_Manual;
        display.Override_AutoExposureBias = true;
        display.ExposureCompensation = ev;
        display.Override_AutoExposureApplyPhysicalCameraExposure = true;
        display.ApplyPhysicalCameraExposure = false;
        _cameraLens.PostProcessSettings = display;
        UnrealSharp.Log.UnrealLogger.Log("Pal5",
            $"[pal5] exposure hdrExp={hdrExp:0.000} ev={ev:0.00}");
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

    private void OpenPause()
    {
        if (_pauseMenu != null || _audio == null) return;
        _pauseMenu = Pal5PauseMenu.Create(_audio.MusicGain, _audio.VoiceGain,
            UWidgetLayoutLibrary.ViewportSize.X);
    }

    private void ClosePause()
    {
        _pauseMenu?.Dispose();
        _pauseMenu = null;
    }

    private void TickPauseMenu(float deltaTime)
    {
        if (_pauseMenu == null) return;
        APlayerController? controller = UGameplayStatics.GetPlayerController(0);
        if (controller != null && controller.WasInputKeyJustPressed(Keys.Escape))
        {
            ClosePause();
            return;
        }

        if (!_pauseMenu.ConsumeClicked(out string action)) return;
        switch (action)
        {
            case Pal5PauseMenu.Resume:
                ClosePause();
                return;
            case Pal5PauseMenu.OpenSettings:
                _pauseMenu.ShowSettings(true);
                return;
            case Pal5PauseMenu.Back:
                _pauseMenu.ShowSettings(false);
                return;
            case Pal5PauseMenu.MusicDown:
                AdjustMusic(-0.1f);
                return;
            case Pal5PauseMenu.MusicUp:
                AdjustMusic(0.1f);
                return;
            case Pal5PauseMenu.VoiceDown:
                AdjustVoice(-0.1f);
                return;
            case Pal5PauseMenu.VoiceUp:
                AdjustVoice(0.1f);
                return;
            case Pal5PauseMenu.Launcher:
            case Pal5PauseMenu.Quit:
                ClosePause();
                _returnToLauncher = true;
                return;
        }
    }

    private void AdjustMusic(float delta)
    {
        if (_audio == null || _pauseMenu == null) return;
        _audio.SetMusicGain(_audio.MusicGain + delta);
        _pauseMenu.SetVolumes(_audio.MusicGain, _audio.VoiceGain);
    }

    private void AdjustVoice(float delta)
    {
        if (_audio == null || _pauseMenu == null) return;
        _audio.SetVoiceGain(_audio.VoiceGain + delta);
        _pauseMenu.SetVolumes(_audio.MusicGain, _audio.VoiceGain);
    }

    private void SyncChoiceMenu()
    {
        if (_context?.Choice is not { } choice)
        {
            _choiceMenu?.Dispose();
            _choiceMenu = null;
            return;
        }

        _choiceMenu ??= Pal5ChoiceMenu.Create(choice, UWidgetLayoutLibrary.ViewportSize.X);
        if (_choiceMenu != null && _choiceMenu.ConsumeClicked(out int index))
            _context.ResolveChoice(index);
    }

    private void TickTitleMenu()
    {
        Pal5TitleMenu? menu = _titleMenu;
        if (menu == null) return;
        APlayerController? controller = UGameplayStatics.GetPlayerController(0);
        bool enter = controller != null &&
                     (controller.WasInputKeyJustPressed(Keys.Enter) ||
                      controller.WasInputKeyJustPressed(Keys.SpaceBar));
        bool escape = controller != null && controller.WasInputKeyJustPressed(Keys.Escape);
        if (menu.ConsumeClicked(out string action))
        {
            switch (action)
            {
                case Pal5TitleMenu.NewGame:
                    _titleMenu = null;
                    menu.Dispose();
                    return;
                case Pal5TitleMenu.LoadGame:
                    menu.SetStatus("存档/读档尚未实现（剧情流程优先）。");
                    return;
                case Pal5TitleMenu.Gallery:
                    menu.SetStatus("前尘忆梦回廊尚未实现。");
                    return;
                case Pal5TitleMenu.About:
                    menu.SetStatus("仙剑奇侠传五 · SharpDemo story port · UnrealSharp");
                    return;
                case Pal5TitleMenu.Quit:
                    _returnToLauncher = true;
                    _titleMenu = null;
                    menu.Dispose();
                    return;
            }
        }

        if (enter)
        {
            _titleMenu = null;
            menu.Dispose();
        }
        else if (escape)
        {
            _returnToLauncher = true;
            _titleMenu = null;
            menu.Dispose();
        }
    }

    private void AdvanceStory(float deltaTime)
    {
        if (!_autoStory || _director == null || _director.Error != null || _context == null || _data == null) return;
        if (!_director.Finished)
        {
            _nextStoryScript = null;
            return;
        }

        // The retail game reaches m001_2 through the map EVT trigger after
        // walking up the mountain, then gates m001_3 behind battle 1031. The
        // story-only port skips those gameplay gates and starts the adjacent
        // cutscene when the previous one has set its checkpoint flag.
        uint flag = (uint)_context.FlagGet(5001);
        if (_nextStoryScript == null)
        {
            // Mainline cutscenes are numbered m001_1 .. and their script id is
            // 7000 + the checkpoint flag (m001_1=7001, m002_1=7007, ...).
            // When a cutscene ends, start the next mainline script if that id
            // exists; gameplay/battle scripts are filtered out. This is the
            // story-only equivalent of the map EVT trigger.
            if (Pal5StoryFlow.Next(_data, _director, (int)flag) is uint scriptId &&
                _startedStoryScripts.Add(scriptId))
            {
                Pal5StoryFlow.SatisfyGate(_data, _context, scriptId);
                _nextStoryScript = scriptId;
                _nextStoryDelay = 2f;
            }
        }

        if (_nextStoryScript is not uint next) return;
        _nextStoryDelay -= deltaTime;
        if (_nextStoryDelay > 0f) return;
        _nextStoryScript = null;
        if (Pal5MapResolver.Resolve(_data, next, _context.Scene?.MapId ?? 0) is int storyMap && _context.Scene?.MapId != storyMap)
        {
            _context.MapChange(0, storyMap);
            UnrealSharp.Log.UnrealLogger.Log("Pal5", $"[pal5] map {storyMap} selected for story {next}");
        }

        if (_director.StartScript(next))
            UnrealSharp.Log.UnrealLogger.Log("Pal5", $"[pal5] story script {next} started");
    }

    private void ApplyFog(Pal5EnvFile? env)
    {
        if (env == null) return;
        // UseFog=0 disables the volume here. Retail props still blend
        // distance fog in their shaders, including on Kuangfengzhai.
        if (_context?.Scene?.Info?.UseFog == 0)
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
        float start = env.FogParamA * 3600f;
        float end = env.FogParamB * 3600f;
        if (end <= start + 1f)
        {
            component.FogDensity = 0f;
            return;
        }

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

    public string ExecutePal5Command(string command, string argument)
    {
        try
        {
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
                case "status":
                    return Status();
                case "advance":
                    _context?.AdvanceDialog();
                    return "ok";
                case "auto":
                    _autoDialog = argument is "1" or "on" or "true";
                    return $"auto={_autoDialog}";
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
                    if (_context == null) return "not started";
                    _context.ResolveChoice(int.TryParse(argument, out int pick) ? pick : 0);
                    return "picked";
                case "pause-settings":
                    if (_pauseMenu == null) return "no pause menu";
                    _pauseMenu.ShowSettings(true);
                    return "settings";
                case "title-skip":
                    if (_titleMenu == null) return "no title menu";
                    _titleMenu.Dispose();
                    _titleMenu = null;
                    return "ok";
                case "story":
                    if (_director != null && _context != null && uint.TryParse(argument, out uint storyId))
                    {
                        if (Pal5MapResolver.Resolve(_data!, storyId, _context.Scene?.MapId ?? 0) is int storyMap && _context.Scene?.MapId != storyMap)
                            _context.MapChange(0, storyMap);
                        if (!_director.StartScript(storyId)) return $"cannot start story {storyId}";
                        _startedStoryScripts.Add(storyId);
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
                    if (!float.TryParse(argument, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out float ev))
                        return "usage: exposure <ev>";
                    _exposureOverride = ev;
                    ConfigureExposure(_context?.Scene?.Info);
                    return $"exposure ev={ev:0.00}";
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
                case "warp":
                    return Warp(argument);
                case "exec":
                    UPal3DebugOverlay.ExecConsoleCommand(argument);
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
                        $" vis={(npc.Visible ? 1 : 0)} view={(view ? 1 : 0)}; ");
        }
        return text.ToString();
    }

    private string UiStatus()
    {
        FVector2D origin = default, size = default;
        bool visible = false;
        if (_dialogWidget != null)
            visible = _dialogWidget.TryGetElementViewportRect("dialog_root", out origin, out size);
        return $"widget={_dialogWidget != null} visible={visible} origin={origin.X:0},{origin.Y:0} " +
               $"size={size.X:0},{size.Y:0} dialog={_context?.Dialog != null} " +
               $"text='{_context?.Dialog?.VisibleText}' fade={_context?.FadeAlpha:0.00}";
    }

    private string Status()
    {
        if (_context == null) return "not started";
        string dialog = _context.Dialog?.VisibleText.Replace('\n', ' ') ?? "-";
        return $"scene={_context.Scene?.Name ?? "-"} map={_context.Scene?.MapId ?? 0} " +
               $"npcs={_context.Npcs.Count} dialog='{dialog}' fad={_context.FadeAlpha:0.00} " +
               $"eye={_context.CameraEye.X:0},{_context.CameraEye.Y:0},{_context.CameraEye.Z:0} " +
               $"look={_context.CameraLook.X:0},{_context.CameraLook.Y:0},{_context.CameraLook.Z:0} " +
               $"flag5001={_context.FlagGet(5001):0} finished={_context.Finished} " +
               $"lastmsg='{_context.LastMessage}' filter={_context.FilterTextureId} " +
               $"loading={(_sceneLoading ? 1 : 0)} {CaptureStatus()}";
    }

    private string Step(int frames)
    {
        if (_director == null || _context == null) return "not started";
        bool previous = _context.AutoAdvanceDialogs;
        _context.AutoAdvanceDialogs = false;
        for (int i = 0; i < Math.Clamp(frames, 1, 100000); i++)
        {
            _director.Update(1f / 30f);
            if (_context.IsDialogOpen || _context.Finished) break;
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

        _context.SetCameraPose(new Vector3(values[0], values[1], values[2]),
            new Vector3(values[3], values[4], values[5]));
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
        if (_capturePaused) SetCapturePause(false);
        if (_director != null)
        {
            _director.Context.MarkFinished();
            _director.Dispose();
            _director = null;
        }

        _weather?.Dispose();
        _weather = null;
        _loading?.Dispose();
        _loading = null;
        _sceneLoading = false;
        _shownSceneVersion = -1;
        _titleMenu?.Dispose();
        _titleMenu = null;
        ClosePause();
        _choiceMenu?.Dispose();
        _choiceMenu = null;
        _hud?.Dispose();
        _hud = null;
        RemoveOverlay(ref _advanceWidget);
        RemoveOverlay(ref _dialogWidget);
        RemoveOverlay(ref _fadeWidget);
        RemoveOverlay(ref _filterWidget);
        ReleaseFilterTexture();
        _shownFilterId = -1;
        _startedStoryScripts.Clear();
        _nextStoryScript = null;
        _returnToLauncher = false;
        _dialogShownTime = 0f;
        _elapsed = 0f;
        _clips.Clear();
        _failedModels.Clear();

        foreach (ActorEntry entry in _npcViews.Values) entry.Dispose();
        foreach (ActorEntry entry in _playerViews.Values) entry.Dispose();
        _npcViews.Clear();
        _playerViews.Clear();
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
        _levelAtmospheres.Clear();
        foreach (AStaticMeshActor mesh in _levelMeshes)
            if (mesh.IsValid() && mesh.StaticMeshComponent != null) mesh.StaticMeshComponent.CastShadow = true;
        _levelMeshes.Clear();
        _levelLightingSuppressed = false;
        _started = false;
        _context = null;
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
