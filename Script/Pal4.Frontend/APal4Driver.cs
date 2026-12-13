using GameHost.Contracts;
using Pal4.Core.AngelScript;
using Pal4.Core.Formats;
using Pal4.Core.Game;
using Pal4.Core.UI;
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

/// <summary>Projects the shared PAL4 session onto UE actors and JSON-UMG.</summary>
[UClass]
public partial class APal4Driver : AActor
{
    private const string LayoutFolder = "Script/Pal4.Frontend/Layouts/";
    private const float RenderWareReferenceFieldOfView = 45f;
    private const float MenuCameraFieldOfView = 60f;
    internal const int MpegAudioType = 6;

    /// <summary>Right-mouse-drag sensitivity (degrees per pixel).</summary>
    private static readonly float MouseSensitivity = ReadMouseSensitivity();

    private static float ReadMouseSensitivity()
    {
        string? text = Environment.GetEnvironmentVariable("PAL4_MOUSE_SENSITIVITY");
        return float.TryParse(text, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out float degrees) && degrees > 0f
            ? degrees
            : 2.0f;
    }
    private URuntimeJsonWidget? _titleMenu;
    private Pal4StartMenu? _startMenu;
    private Pal4WorldAssets? _menuWorld;
    private Pal4WorldView? _menuWorldView;
    private readonly List<Pal4MenuOverlay> _menuOverlays = new();
    private AActor? _menuCamera;
    private UCameraComponent? _menuCameraLens;
    private Pal4ScriptLibrary? _library;
    private Pal4SceneData? _sceneData;
    private Pal4GameSession? _game;
    private Pal4MoviePlayback? _movies;
    private Pal4MusicPlayback? _music;
    private Pal4SoundPlayback? _sounds;
    private Pal4RewardNotice? _rewardNotice;
    private Pal4AudioSettings? _audioSettings;
    private Pal4PresentationMenu? _presentationMenu;
    private float _voiceVolume = 1f;
    private Pal4DialogPortraits? _portraits;
    private AActor? _player;
    private AActor? _camera;
    private UCameraComponent? _cameraLens;
    private URuntimeJsonWidget? _dialogWidget;
    private Pal4PromptScreen? _promptScreen;
    private URuntimeJsonWidget? _storyHud;
    private string? _shownStoryTitle;
    private Pal4Compass? _compass;
    private Pal4PoetryScreen? _poetryScreen;
    private int _poetryRevision = -1;
    private float _poetryAlpha;
    private URuntimeJsonWidget? _gameMenu;
    private URuntimeJsonWidget? _interactionHint;
    private string _interactionPrompt = string.Empty;
    private Pal4WorldView? _worldView;
    private AExponentialHeightFog? _sceneFog;
    private Pal4PlayerView? _playerView;
    private Pal4PlayerView? _pendingPlayerGarb;
    private string? _failedPlayerGarb;
    private string? _playerArchive;
    private Pal4SceneEntitiesView? _sceneEntities;
    private (string Scene, string Block)? _shownWorld;
    private Pal4ScenePopulation? _shownPopulation;
    private (string? Scene, string? Block) _cameraBlock;
    private float? _freeCameraYaw;
    private readonly Pal4FollowCameraDistance _followDistance = new();
    private bool _nightMode;
    private int _cgEffect = -1;
    private int _cgEffectRevision = -1;
    private int _shownDialogCount;
    private string? _voiceDirectory;
    private int _dialogVoiceHandle;
    private bool _awaitingFolderGrant;
    private bool _awaitingStoragePermission;
    private bool _waitingTitleStorageAccess;
    private bool _titleStorageAccessRequested;
    private float _untilPermissionCheck;
    private URuntimeJsonWidget? _storyMenu;
    private int _storyPage;
    private readonly List<(string Label, Pal4StoryPoint? Point, Pal4MazeExit? Exit)> _storyEntries = new();
    private Pal4LoadMenu? _loadMenu;
    private Pal4WorldMapMenu? _worldMap;
    private bool _worldMapCursorShown;
    private Pal4LoadingScreen? _sceneLoading;
    private URuntimeJsonWidget? _screenFade;

    // Full-screen actdrop used by giFlashIn/OutBlack|White. Two borders let
    // the runtime pick black or white without recreating the widget.
    private const string ScreenFadeLayout = """
    {
      "root": { "type": "canvas", "children": [
        { "type": "border", "id": "black", "anchor": "full", "color": [0, 0, 0, 1] },
        { "type": "border", "id": "white", "anchor": "full", "color": [1, 1, 1, 1] }
      ]}
    }
    """;
    private URuntimeJsonWidget? _diagnostics;
    private bool _diagnosticsVisible;
    private float _diagnosticsTimer;
    private string _lastScriptName = "-";
    private readonly Queue<string> _diagnosticLog = new();
    private int _diagnosticLogVersion = -1;
    private int _shownDiagnosticLogVersion = -1;
    private Pal4SaveStore? _saveStore;
    private URuntimeJsonWidget? _saveMenu;
    private int _saveSelectedSlot;
    private int _saveOverwriteSlot = -1;
    private bool _saveReturnToGameMenu;
    private readonly List<Pal4SaveSlotInfo> _saveEntries = new();
    private Pal4SaveSnapshot? _pendingSaveSnapshot;
    private int? _pendingNativeLoadSlot;
    private float _pendingSaveApplyTime;
    private bool _autoSaveWaitForWalk;
    private float _autoSaveCooldown;
    private Pal4PendingArenaLoad? _trackedArenaLoad;
    private float _sceneLoadingWait;
    private float _sceneLoadingDismiss;
    private Pal4WorldAssets? _worldAssets;
    private bool _worldLoadActive;
    private bool _loadingPinned;
    private float _loadingPinTime;
    private readonly System.Diagnostics.Stopwatch _worldLoadClock = new();
    private Pal4EffectView? _effects;
    private readonly List<(Pal4ScenePopulation Population, Pal4EffectPlay Effect)> _pendingEffects = new();
    private Pal4StoryPoint? _pendingStoryPoint;
    private readonly Pal4TouchStick _touchStick = new();
    private readonly Pal4TouchButtons _touchButtons = new();
    private Pal4JumpHint? _jumpHint;
    private float _jumpCharge;
    private bool _jumpHeld;
    private float _jumpProbeTimer;
    private bool _jumpSpot;

    internal bool ReturnToLauncherRequested { get; private set; }

    internal void ShowTitleMenu()
    {
        // Android 11+ needs "All files access" to read Download/PAL4. Ask for
        // it at the title screen instead of waiting for New Game, otherwise a
        // first run shows the fallback title (no ui.cpk/BGM) without saying
        // why. The menu is rebuilt once the grant comes back.
        if (UGameplayStatics.PlatformName == "Android" &&
            !UProjectStorageLibrary.HasSharedStorageAccess())
        {
            _waitingTitleStorageAccess = true;
            if (!_titleStorageAccessRequested)
            {
                _titleStorageAccessRequested = true;
                UProjectStorageLibrary.RequestSharedStorageAccess();
            }
        }
        else
        {
            _waitingTitleStorageAccess = false;
        }

        string? dataRoot = ResolveDataRoot();
        // The title menu uses its own ZJM scene; a scene fog left over from a
        // previous session must not tint it.
        ApplySceneFog(Pal4FogSettings.None);
        // Re-entrant: a failed in-game checkpoint start falls back here with
        // the previous playback object still alive.
        _music?.Dispose();
        _music = new Pal4MusicPlayback(dataRoot);
        _sounds?.Dispose();
        _sounds = new Pal4SoundPlayback(dataRoot);
        ApplyAudioSettings(save: false);

        FVector2D viewport = UWidgetLayoutLibrary.ViewportSize;
        double viewportScale = Math.Max(0.001, UWidgetLayoutLibrary.ViewportScale);
        _startMenu = Pal4StartMenu.TryCreate(dataRoot, viewport.X / viewportScale, viewport.Y / viewportScale);
        if (_startMenu != null)
        {
            _titleMenu = _startMenu.Widget;
            SpawnMenuBackdrop(dataRoot);
            return;
        }

        _titleMenu = CreateInteractiveLayout("Pal4TitleMenu.xml", "Pal4TitleTheme.json");
        string artPath = Path.Combine(UProjectFileLibrary.ProjectDirectory, LayoutFolder, "Pal4TitleArt.jpg");
        if (RenderingLibrary.ImportFileAsTexture2D(artPath) is { } art)
        {
            _titleMenu.SetElementImage("title_art", art);
            _titleMenu.SetElementVisible("title_art", true);
        }
        else _titleMenu.SetElementVisible("title_art", false);

        if (_waitingTitleStorageAccess)
        {
            _titleMenu.SetElementText("title_error",
                "需要“所有文件访问”权限读取 Download/PAL4，请在弹出的系统设置中授权。");
        }
    }

    /// <summary>Loads the original ZJM start-menu scene behind the menu frame.</summary>
    private void SpawnMenuBackdrop(string? dataRoot)
    {
        if (string.IsNullOrWhiteSpace(dataRoot)) return;
        try
        {
            _menuWorld = Pal4WorldAssets.Open(Path.Combine(dataRoot, "ui.cpk"), "uiWorld/zjm/ZJM.bsp");
            if (_menuWorld == null)
            {
                UnrealSharp.Log.UnrealLogger.LogWarning("Pal4", "[pal4] ZJM start-menu BSP is missing");
                return;
            }

            _menuWorldView = new Pal4WorldView(this);
            // The ZJM water is drawn by the dedicated menu-overlay player
            // below; loading it here too would double-blend the surface.
            _menuWorldView.Upload(_menuWorld, withWater: false);
            AddMenuOverlay(_menuWorld, "uiWorld/zjm/ZJM_water.dff", "uiWorld/zjm/ZJM_water.uva");
            AddMenuOverlay(_menuWorld, "uiWorld/zjm/ZJM_trans.dff", "uiWorld/zjm/ZJM_trans.uva");

            _menuCamera = UObject.SpawnActor(
                actorType: new TSubclassOf<AActor>(typeof(AActor)),
                spawnTransform: default,
                spawnMethod: ESpawnActorCollisionHandlingMethod.AlwaysSpawn)
                ?? throw new InvalidOperationException("Cannot spawn the PAL4 menu camera.");
            _menuCameraLens = _menuCamera.AddComponentByClass<UCameraComponent>(false, new FTransform());
            _menuCameraLens.OverrideAspectRatioAxisConstraint = true;
            _menuCameraLens.AspectRatioAxisConstraint = EAspectRatioAxisConstraint.AspectRatio_MaintainYFOV;
            _menuCameraLens.FieldOfView = MenuCameraFieldOfView;
            ConfigureCameraLens(_menuCameraLens);

            // Original start-menu camera (OpenPAL3 start_menu.p7):
            // position (20,280,550), look at (20,370,0), vertical FOV 60.
            FVector position = Pal4WorldView.ToUnreal(20f, 280f, 550f);
            FVector target = Pal4WorldView.ToUnreal(20f, 370f, 0f);
            _menuCamera.SetActorLocation(position);
            _menuCamera.SetActorRotation(new FRotator(target - position));
            UGameplayStatics.GetPlayerController(0)?.SetViewTargetWithBlend(_menuCamera, 0f);
        }
        catch (Exception error)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning(
                "Pal4", "[pal4] start-menu backdrop unavailable: " + error.Message);
            DisposeMenuBackdrop();
        }
    }

    private void AddMenuOverlay(Pal4WorldAssets assets, string dffPath, string uvaPath)
    {
        try
        {
            Pal4MenuOverlay? overlay = Pal4MenuOverlay.TryCreate(this, assets, dffPath, uvaPath);
            if (overlay != null) _menuOverlays.Add(overlay);
        }
        catch (Exception error)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning(
                "Pal4", $"[pal4] menu overlay '{dffPath}' unavailable: {error.Message}");
        }
    }

    private void DisposeMenuBackdrop()
    {
        foreach (Pal4MenuOverlay overlay in _menuOverlays)
        {
            overlay.Dispose();
        }

        _menuOverlays.Clear();
        _menuWorldView?.Dispose();
        _menuWorldView = null;
        _menuWorld?.Dispose();
        _menuWorld = null;
        if (_menuCamera is { } camera && camera.IsValid()) camera.DestroyActor();
        _menuCamera = null;
        _menuCameraLens = null;
    }

    private static URuntimeJsonWidget CreateInteractiveLayout(string xmlFile, string themeFile)
    {
        string directory = Path.Combine(UProjectFileLibrary.ProjectDirectory, LayoutFolder);
        if (!UProjectFileLibrary.ReadText(Path.Combine(directory, xmlFile), out string xml) ||
            !UProjectFileLibrary.ReadText(Path.Combine(directory, themeFile), out string theme))
        {
            throw new FileNotFoundException($"Cannot read PAL4 layout '{xmlFile}' and theme '{themeFile}'.");
        }

        FVector2D viewport = UWidgetLayoutLibrary.ViewportSize;
        double scale = Math.Max(0.001, UWidgetLayoutLibrary.ViewportScale);
        string layout = CeguiLayoutTranslator.Translate(xml, theme, viewport.X / scale, viewport.Y / scale);
        return URuntimeJsonWidgetLibrary.CreateJsonWidget(layout, 100)
            ?? throw new InvalidOperationException($"Cannot open PAL4 layout '{xmlFile}'.");
    }

    public override void EndPlay(EEndPlayReason endPlayReason)
    {
        _music?.Dispose();
        _music = null;
        _sounds?.Dispose();
        _sounds = null;
        _touchStick.Dispose();
        _touchButtons.Dispose();
        _worldMap?.Dispose();
        _worldMap = null;
        CloseStoryMenu();
        CloseLoadMenu(restoreTitle: false);
        RemoveTitleMenu();
        ReleaseSession();
        if (_screenFade is { } fade && fade.IsValid()) URuntimeJsonWidgetLibrary.RemoveJsonWidget(fade);
        _screenFade = null;
        // The fog actor lives in the world, not on this driver. Without an
        // explicit destroy it survives a return to the GameHost launcher and
        // keeps tinting the title/lobby with the last scene's fog.
        if (_sceneFog is { } fog && fog.IsValid()) fog.DestroyActor();
        _sceneFog = null;
        base.EndPlay(endPlayReason);
    }

    private readonly Pal4TickProfile _tickProfile = new();
    private Pal4AutomationController? _automationController;
    private static readonly System.Text.Json.JsonSerializerOptions AutomationJson = new(System.Text.Json.JsonSerializerDefaults.Web) { IncludeFields = true };

    public override void Tick(float deltaTime)
    {
        using var trace = _tickProfile.Trace("PAL4.Tick");
        _effects?.BeginFrame(deltaTime);
        long start = _tickProfile.Begin();
        try { TickFrame(deltaTime); }
        finally { _effects?.EndFrame(); _tickProfile.End("total", start); }
    }

    private void TickFrame(float deltaTime)
    {
        base.Tick(deltaTime);
        if (_titleMenu != null)
        {
            HideScreenFade();
            foreach (Pal4MenuOverlay overlay in _menuOverlays) overlay.Tick(deltaTime);
            if (UGameplayStatics.GetPlayerController(0) is { } titlePc) _touchStick.Tick(titlePc, false, false);
            _touchButtons.Tick(inputBlocked: true, canWalk: false, dialogVisible: false, movie: false, jumpAvailable: false, interactionAvailable: false);
            PollMobileDataAccess(deltaTime);
            if (_titleMenu is not { } title) return;
            if (_storyMenu != null)
            {
                TickStoryMenu();
                if (_titleMenu != null && !ReturnToLauncherRequested) _music?.Tick("p01-1", 0, muted: false);
                return;
            }
            if (_loadMenu != null)
            {
                TickLoadMenu();
                if (_titleMenu != null && !ReturnToLauncherRequested) _music?.Tick("p01-1", 0, muted: false);
                return;
            }
            if (_saveMenu != null)
            {
                TickNativeSaveMenu(null);
                if (_titleMenu != null && !ReturnToLauncherRequested) _music?.Tick("p01-1", 0, muted: false);
                return;
            }
            if (title.ConsumeClickedButton(out var action))
            {
                HandleStartMenuAction(action.ToString());
            }
            if (_titleMenu != null && !ReturnToLauncherRequested) _music?.Tick("p01-1", 0, muted: false);
            return;
        }

        if (_game is { } game)
        {
            _rewardNotice?.Tick(deltaTime);
            // Drain sounds queued at the end of the previous tick (and any
            // block-entry reset) before menus can early-return below.
            _sounds?.Tick(game);
            // A scene load or shader hitch can produce a multi-second frame
            // delta; without a cap the scripted moves jump to their targets
            // in one tick and the characters appear to teleport.
            float simulationDelta = Math.Min(deltaTime, 0.05f);
            _sceneEntities?.StepSkinningChanges();
            if (game.GotoLogoRequested)
            {
                // M19's ending calls giGotoLogo after the final movie and the
                // 10/11/12 movie flags. Without this the script returns while
                // the scene is still black and the final battle BGM keeps
                // playing. Tear down the session and rebuild the title menu,
                // which also recreates the music player / p01-1 theme.
                game.AcknowledgeGotoLogo();
                UnrealSharp.Log.UnrealLogger.Log("Pal4", "[pal4] ending -> title menu");
                ReturnToPal4Title();
                return;
            }
            UpdateScreenFade(game);
            UpdateDiagnostics(game, deltaTime);
            // Keep the HUD in sync before the menu/save/loading early returns
            // below; menus collapse it instead of dimming it under a backdrop.
            UpdateStoryProgress(game);
            UpdateCompass(game);
            UpdateDisplayGrade(game);
            _autoSaveCooldown = Math.Max(0f, _autoSaveCooldown - deltaTime);
            if (_saveMenu != null)
            {
                TickNativeSaveMenu(game);
                _touchButtons.Tick(inputBlocked: true, canWalk: false, dialogVisible: false,
                    movie: false, jumpAvailable: false, interactionAvailable: false);
                if (UGameplayStatics.GetPlayerController(0) is { } savePc) _touchStick.Tick(savePc, false, false);
                HideInteractionHint();
                _music?.Tick(game.CurrentMusic, game.MusicRevision, muted: false);
                return;
            }
            if (!game.WorldMapOpen && _worldMapCursorShown)
            {
                _worldMap?.Tick(game, null);
                RestoreGameplayInput();
                _worldMapCursorShown = false;
            }
            if (game.WorldMapOpen)
            {
                APlayerController? mapPc = UGameplayStatics.GetPlayerController(0);
                _worldMap ??= new Pal4WorldMapMenu(ResolveDataRoot());
                _worldMap.Tick(game, mapPc);
                if (!_worldMapCursorShown && mapPc != null)
                {
                    mapPc.ShowMouseCursor = true;
                    _worldMapCursorShown = true;
                }
                _touchButtons.Tick(inputBlocked: true, canWalk: false, dialogVisible: false,
                    movie: false, jumpAvailable: false, interactionAvailable: false);
                if (mapPc != null) _touchStick.Tick(mapPc, false, false);
                HideInteractionHint();
                _music?.Tick(game.CurrentMusic, game.MusicRevision, muted: false);
                return;
            }
            TickSceneLoading(game, deltaTime);
            UpdateWorld(game);
            if (_worldLoadActive)
            {
                // Build the block in small per-frame slices while the loading
                // screen is up; scripts and input stay paused until the world
                // (and its entities) are ready. game.Tick() is skipped here,
                // so the actdrop needs its own advance to reach the target.
                game.TickScreenFade(deltaTime);
                UpdateScreenFade(game);
                StepWorldLoading();
                _sceneLoading?.Tick(deltaTime);
                if (UGameplayStatics.GetPlayerController(0) is { } loadPc) _touchStick.Tick(loadPc, false, false);
                _touchButtons.Tick(inputBlocked: true, canWalk: false, dialogVisible: false,
                    movie: false, jumpAvailable: false, interactionAvailable: false);
                HideInteractionHint();
                _music?.Tick(game.CurrentMusic, game.MusicRevision, muted: false);
                return;
            }

            // A loaded save restores NPCs/object overrides after the block
            // init has settled (i.e. the player can act again).
            if (_pendingSaveSnapshot is { } pending)
            {
                // The block init runs on the first normal game tick after the
                // staged load; wait for it before applying actor/object state.
                if (game.Ticks > 0 && game.CanWalk && !game.IsPlayerMoving)
                {
                    game.ApplySaveSnapshotAfterReady(pending);
                    _pendingSaveSnapshot = null;
                    _pendingSaveApplyTime = 0f;
                    AddDiagnosticLog("[save] restored actor/object state");
                }
                else
                {
                    _pendingSaveApplyTime -= deltaTime;
                    if (_pendingSaveApplyTime <= 0f)
                    {
                        UnrealSharp.Log.UnrealLogger.LogWarning("Pal4",
                            "[pal4] save restore timed out before the player became controllable");
                        // Do not continue with partial state or overwrite auto
                        // slot 0 after silently abandoning the actor restore.
                        ReturnToPal4Title();
                        SetTitleError("读档未能完成场景初始化，请重试或选择其他存档。");
                        return;
                    }
                }
            }

            // Auto-save once a freshly loaded block becomes controllable.
            if (_autoSaveWaitForWalk && _pendingSaveSnapshot == null &&
                game.Ticks > 0 && game.CanWalk && !game.IsPlayerMoving && _gameMenu == null)
            {
                _autoSaveWaitForWalk = false;
                if (_autoSaveCooldown <= 0f) SaveAutoSlot(game);
            }

            if (_storyMenu != null)
            {
                // In-game checkpoint list: pause the world while it is open.
                TickStoryMenu();
                _touchButtons.Tick(inputBlocked: true, canWalk: false, dialogVisible: false, movie: false, jumpAvailable: false, interactionAvailable: false);
                if (UGameplayStatics.GetPlayerController(0) is { } storyPc) _touchStick.Tick(storyPc, false, false);
                HideInteractionHint();
                if (_storyMenu != null) _music?.Tick(game.CurrentMusic, game.MusicRevision, muted: false);
                return;
            }
            if (_promptScreen?.Tick(game) == true)
            {
                if (!(_promptScreen?.Visible ?? false)) RestoreGameplayInput();
                _touchButtons.Tick(inputBlocked: true, canWalk: false, dialogVisible: false,
                    movie: false, jumpAvailable: false, interactionAvailable: false);
                if (UGameplayStatics.GetPlayerController(0) is { } promptPc) _touchStick.Tick(promptPc, false, false);
                StopDialogVoice();
                TickSimulation(game, simulationDelta);
                if (!UpdateWorld(game)) UpdateSceneViews(game, simulationDelta, walked: false, manualMove: 0f);
                HideInteractionHint();
                _music?.Tick(game.CurrentMusic, game.MusicRevision, muted: false);
                return;
            }

            bool moviePending = game.PendingMovie != null;
            _touchButtons.Tick(inputBlocked: _gameMenu != null,
                canWalk: game.CanWalk && !moviePending,
                dialogVisible: game.IsDialogVisible && !moviePending,
                movie: moviePending,
                jumpAvailable: game.CanWalk && _jumpSpot,
                interactionAvailable: game.CanWalk && (game.GetInteractionTarget() != null || game.GetNpcInteractionTarget() != null),
                worldMapAvailable: game.CanOpenWorldMap && !moviePending);
            string touchClick = _touchButtons.ConsumeClick();

            if (touchClick == Pal4TouchButtons.WorldMap && game.RequestWorldMap())
            {
                _touchButtons.Tick(inputBlocked: true, canWalk: false, dialogVisible: false,
                    movie: false, jumpAvailable: false, interactionAvailable: false);
                if (UGameplayStatics.GetPlayerController(0) is { } worldMapPc) _touchStick.Tick(worldMapPc, false, false);
                HideInteractionHint();
                return;
            }

            if (TickMovie(game, deltaTime, readSkipInput: true,
                    skipFromTouch: touchClick == Pal4TouchButtons.Continue))
            {
                if (UGameplayStatics.GetPlayerController(0) is { } moviePc) _touchStick.Tick(moviePc, false, false);
                HideInteractionHint();
                _music?.Tick(game.CurrentMusic, game.MusicRevision, muted: true);
                return;
            }

            bool menuHandledInput = TickGameMenu(game, touchClick == Pal4TouchButtons.Menu);
            TickDialogVoice(game, readInput: !menuHandledInput,
                advanceFromTouch: touchClick == Pal4TouchButtons.Continue);
            if (menuHandledInput)
            {
                _touchButtons.Tick(inputBlocked: true, canWalk: false, dialogVisible: false, movie: false, jumpAvailable: false, interactionAvailable: false);
                if (UGameplayStatics.GetPlayerController(0) is { } menuPc) _touchStick.Tick(menuPc, false, false);
                HideInteractionHint();
                _music?.Tick(game.CurrentMusic, game.MusicRevision, muted: false);
                return;
            }

            APlayerController? controller = UGameplayStatics.GetPlayerController(0);
            UpdateJump(game, controller, touchClick, deltaTime);
            if (game.CanOpenWorldMap && controller != null && controller.WasInputKeyJustPressed(Keys.M))
            {
                game.RequestWorldMap();
                return;
            }
            if (game.CanWalk && controller != null &&
                (controller.WasInputKeyJustPressed(Keys.E) || touchClick == Pal4TouchButtons.Interact))
            {
                // Near a jumpable trunk the same key/button crosses it.
                if (!game.TryInteract() && _jumpSpot)
                {
                    game.TryJump(1f);
                }
            }

            long movementStart = _tickProfile.Begin();
            bool automatedWalk = false;
            float manualMove = 0f;
            using (_tickProfile.Trace("PAL4.Movement.Update"))
            {
                (Vector2 Movement, float CameraX) touch = controller != null
                    ? _touchStick.Tick(controller, enabled: game.CanWalk, cameraEnabled: game.CanWalk)
                    : default;
                if (_automationController is { IsMoving: true } automation)
                {
                    long walkStart = _tickProfile.Begin();
                    using (_tickProfile.Trace("PAL4.Movement.AutomatedWalk"))
                    {
                        automatedWalk = automation.TickMovement(simulationDelta);
                    }
                    _tickProfile.End("walk", walkStart);
                }
                else
                {
                    manualMove = ReadMovement(game, simulationDelta, touch);
                }
            }
            _tickProfile.End("movement", movementStart);
            bool walked = automatedWalk || manualMove > 1e-4f;
            TickSimulation(game, simulationDelta);
            // giArenaLoad switches Population during this tick. Enter the
            // loading phase before ticking views against the new block; no
            // view may synchronously build models as a fallback.
            if (UpdateWorld(game))
            {
                _touchButtons.Tick(inputBlocked: true, canWalk: false, dialogVisible: false,
                    movie: false, jumpAvailable: false, interactionAvailable: false);
                if (controller != null) _touchStick.Tick(controller, false, false);
                HideInteractionHint();
                return;
            }
            bool playingMovie = TickMovie(game, deltaTime, readSkipInput: false);
            _music?.Tick(game.CurrentMusic, game.MusicRevision, muted: playingMovie);
            if (playingMovie)
            {
                HideInteractionHint();
                return;
            }
            UpdateSceneViews(game, simulationDelta, walked, manualMove);
        }
    }

    private void UpdateSceneViews(Pal4GameSession game, float simulationDelta, bool walked, float manualMove)
    {
        bool moving = walked || game.IsPlayerMoving;
        bool running = game.IsPlayerRunning || manualMove > 0.5f;
        long start = _tickProfile.Begin();
        _worldView?.Tick(simulationDelta);
        _tickProfile.Step("water", ref start);
        using (_tickProfile.Trace("PAL4.Entities.Update"))
        {
            _sceneEntities?.Tick(game, simulationDelta,
                _camera is { } camera
                    ? (float)camera.ActorRotation.Yaw
                    : Pal4WorldView.ToUnrealYaw(game.PlayerAngle), moving, running);
        }
        _tickProfile.Step("entities", ref start);
        long allocation = _tickProfile.BeginAllocation();
        using (_tickProfile.Trace("PAL4.Effects.Update"))
        {
            _effects?.Tick(game, simulationDelta,
                _tickProfile.Enabled || _tickProfile.TraceEnabled ? _tickProfile : null);
        }
        _tickProfile.EndAllocation("effects", allocation);
        _tickProfile.Step("effects", ref start);
        // Manual movement is analog now: half a stick or less plays the walk
        // clip, more than half plays run. Scripted movement keeps its authored
        // walk/run speed decision.
        // A scripted gesture (J14/J15...) must not override the walk/run
        // animation while the character is translating, otherwise the
        // actor slides to the target in an idle/gesture pose.
        using (_tickProfile.Trace("PAL4.Leader.Update"))
        {
            UpdatePlayerGarb(game);
            bool tianheIsLeader = game.LeaderSlot == 0;
            bool hasTianhe = game.TryGetPlayerPose(0, out Pal4CharacterPose tianhe);
            bool tianheMoving = tianheIsLeader ? moving : hasTianhe && tianhe.Moving;
            bool tianheRunning = tianheIsLeader ? running : hasTianhe && tianhe.Running;
            _playerView?.Tick(simulationDelta, tianheMoving, tianheRunning,
                tianheMoving ? null : tianhe.Action, game.ScreenFadeActive);
            if (_playerView != null)
            {
                _playerView.SetWeaponDrawn(game.IsWeaponEquippedForModel(_playerView.ActorId));
            }
        }
        _tickProfile.Step("leader", ref start);
        using (_tickProfile.Trace("PAL4.Camera.Update"))
        {
            UpdatePlayerAndCamera(game, simulationDelta);
        }
        _tickProfile.Step("camera", ref start);
        UpdateDialog(game);
        UpdatePoetry(game, simulationDelta);
        _promptScreen?.Synchronize(game);
        UpdateInteractionHint(game);
        _tickProfile.Step("presentation", ref start);
    }

    private void TickSimulation(Pal4GameSession game, float deltaTime)
    {
        long start = _tickProfile.Begin();
        game.Tick(deltaTime);
        // gi2DSoundPlay runs inside this tick; start the sample in the same
        // frame so cutscene hits stay on their authored cue.
        _sounds?.Tick(game);
        _tickProfile.End("simulation", start);
    }

    private static string AudioSettingsPath =>
        Path.Combine(UProjectFileLibrary.SavedDirectory, "PAL4Audio.json");

    private Pal4AudioSettings AudioSettings =>
        _audioSettings ??= Pal4AudioSettings.Load(AudioSettingsPath);

    /// <summary>The BGM slider also scales 2D/EFT effects; voice is separate.</summary>
    private void ApplyAudioSettings(bool save)
    {
        Pal4AudioSettings settings = AudioSettings;
        _music?.SetVolume(settings.BgmVolume);
        _sounds?.SetVolume(settings.BgmVolume);
        _voiceVolume = settings.VoiceVolume;
        if (_dialogVoiceHandle != 0)
        {
            UPal3AudioHelper.SetAudioVolume(_dialogVoiceHandle, _voiceVolume);
        }

        if (save) settings.Save(AudioSettingsPath);
    }

    private void ClosePresentationMenu()
    {
        _presentationMenu?.Dispose();
        _presentationMenu = null;
    }

    public string ExecutePal4Command(string command, string argument)
    {
        if (command == "automation") return ExecuteAutomation(argument);
        if (command == "title-action" && _titleMenu != null)
        {
            return HandleStartMenuAction(argument);
        }

        if (command == "save-menu-close" && _saveMenu != null)
        {
            CloseNativeSaveMenu();
            _saveReturnToGameMenu = false;
            RestoreInputAfterSaveMenu();
            return "ok";
        }

        if (command == "save-menu-load" && _saveMenu != null)
        {
            if (!int.TryParse(argument, out int slot) ||
                slot < 0 || slot > Pal4SaveStore.ManualSlots) return "bad-slot";
            _saveStore ??= new Pal4SaveStore();
            if (_saveStore.Read(slot) == null) return "not-found";
            LoadNativeSlot(slot);
            return "ok";
        }

        if (command == "sound")
        {
            if (_game is not { } soundGame) return "no-session";
            string[] parts = argument.Split(',');
            if (parts.Length == 0 || parts[0].Trim().Length == 0) return "bad-args";
            int mode = parts.Length > 1 && int.TryParse(parts[1], out int parsed) ? parsed : 1;
            int id = soundGame.QueueSound(parts[0].Trim(), mode);
            UnrealSharp.Log.UnrealLogger.Log("Pal4",
                $"[pal4] debug sound '{parts[0].Trim()}' mode={mode} id={id}");
            return $"ok id={id}";
        }

        if (command == "sound-stop")
        {
            if (_game is not { } stopGame) return "no-session";
            stopGame.QueueSoundStop();
            return "ok";
        }

        if (command == "sound-stopid")
        {
            if (_game is not { } stopIdGame) return "no-session";
            return int.TryParse(argument, out int id) && stopIdGame.QueueSoundStopId(id)
                ? "ok" : "bad-args";
        }

        if (command == "sound-stats")
        {
            string summary = _sounds?.Summary ?? "no-session";
            return $"{summary} bgm={AudioSettings.BgmVolume:0.##} voice={AudioSettings.VoiceVolume:0.##}";
        }

        if (command == "start-story")
        {
            Pal4StoryPoint? point = Pal4StoryPoints.Find(argument);
            if (point == null) return "not-found";
            TryStartStoryPoint(point);
            return "ok";
        }

        if (command == "load-page" && _loadMenu != null)
        {
            if (!int.TryParse(argument, out int page)) return "bad-page";
            _loadMenu.ShowPage(page);
            return $"page={_loadMenu.Page}";
        }

        if (command == "load-close" && _loadMenu != null)
        {
            CloseLoadMenu(restoreTitle: true);
            return "ok";
        }

        if (command == "load-slot" && _loadMenu != null)
        {
            if (!int.TryParse(argument, out int row) || _loadMenu.SlotAtRow(row) is not { } slot)
            {
                return "not-found";
            }

            var point = new Pal4StoryPoint(
                $"save-{slot.Index}", $"{slot.Title} #{slot.Index + 1}",
                slot.Scene, slot.Block, slot.Progress,
                X: slot.Position.X, Y: slot.Position.Y, Z: slot.Position.Z, Angle: slot.Angle, DataBlock: slot.DataBlock);
            TryStartStoryPoint(point);
            return "ok";
        }

        if (command == "effects-renderer")
        {
            if (argument == "sprite") Pal4EffectView.SetSpriteRenderer(true);
            else if (argument == "procedural") Pal4EffectView.SetSpriteRenderer(false);
            else if (argument != "" && argument != "stats") return "bad-effects-renderer";
            string renderer = _effects?.SpriteSummary ??
                $"enabled={Pal4EffectView.SpriteRendererEnabled} batches=0 instances=0 updates=0 submittedInstances=0";
            UnrealSharp.Log.UnrealLogger.Log("Pal4", "[pal4] effects-renderer " + renderer);
            return renderer;
        }

        if (command == "skinning")
        {
            if (argument is "gpu" or "cpu")
            {
                bool enabled = argument == "gpu";
                if (enabled != Pal4SkinCache.Enabled)
                {
                    Pal4SkinCache.SelectGpu(enabled);
                    _playerView?.ApplySkinningMode();
                    _sceneEntities?.QueueSkinningChanges();
                }
            }
            else if (argument != "" && argument != "stats") return "bad-skinning-action";
            int pending = _sceneEntities?.PendingSkinningChanges ?? 0;
            int sceneTotal = _sceneEntities?.CharacterCount ?? 0;
            int sceneActive = _sceneEntities?.GpuActiveCharacters ?? 0;
            return System.Text.Json.JsonSerializer.Serialize(new
            {
                enabled = Pal4SkinCache.Enabled,
                switching = pending > 0 || _worldLoadActive || _playerView is { Ready: false },
                pending,
                playerReady = _playerView?.GpuReady ?? false,
                playerActive = _playerView?.GpuActive ?? false,
                sceneTotal,
                sceneReady = _sceneEntities?.GpuReadyCharacters ?? 0,
                sceneActive,
                sceneFallback = Pal4SkinCache.Enabled ? sceneTotal - sceneActive : 0
            });
        }

        if (_game is not { } game)
        {
            return _titleMenu != null ? "title" : "not-started";
        }

        switch (command.ToLowerInvariant())
        {
            case "prompt-state":
            {
                var prompt = game.Prompts.Current;
                return System.Text.Json.JsonSerializer.Serialize(new
                {
                    active = prompt != null, id = prompt?.Id, kind = prompt?.Kind.ToString(),
                    text = prompt?.Text, choices = prompt?.Choices, defaultIndex = prompt?.DefaultIndex,
                    visible = _promptScreen?.Visible == true, canWalk = game.CanWalk,
                    function = game.Vm.CurrentFunctionName,
                });
            }
            case "prompt-preview":
            {
                if (_gameMenu != null || _saveMenu != null || _storyMenu != null) return "menu-open";
                try
                {
                    using var document = System.Text.Json.JsonDocument.Parse(argument);
                    var root = document.RootElement;
                    if (!root.TryGetProperty("kind", out var kindValue) ||
                        kindValue.ValueKind != System.Text.Json.JsonValueKind.String ||
                        !Enum.TryParse<Pal4PromptKind>(kindValue.GetString(), true, out var kind) ||
                        !root.TryGetProperty("text", out var textValue) ||
                        textValue.ValueKind != System.Text.Json.JsonValueKind.String) return "bad-preview";
                    var choices = new List<string>();
                    if (root.TryGetProperty("choices", out var items))
                    {
                        if (items.ValueKind != System.Text.Json.JsonValueKind.Array) return "bad-preview";
                        foreach (var choiceElement in items.EnumerateArray())
                        {
                            if (choiceElement.ValueKind != System.Text.Json.JsonValueKind.String) return "bad-preview";
                            choices.Add(choiceElement.GetString()!);
                        }
                    }
                    int selected = 0;
                    if (root.TryGetProperty("defaultIndex", out var defaultValue) &&
                        !defaultValue.TryGetInt32(out selected)) return "bad-preview";
                    return game.PreviewPrompt(kind, textValue.GetString()!, choices, selected) ? "ok" : "busy";
                }
                catch (System.Text.Json.JsonException) { return "bad-preview"; }
                catch (InvalidOperationException) { return "bad-preview"; }
            }
            case "dialog-choose":
            {
                string[] parts = argument.Split(',', 2);
                if (parts.Length != 2 || !long.TryParse(parts[0], out long id) ||
                    !int.TryParse(parts[1], out int index)) return "bad-choice";
                _promptScreen ??= new Pal4PromptScreen();
                if (!_promptScreen.Choose(game, id, index)) return "stale-or-invalid-choice";
                RestoreGameplayInput();
                return "ok";
            }
            case "prompt-action":
            {
                string[] parts = argument.Split(',', 2);
                if (parts.Length != 2 || !long.TryParse(parts[0], out long id)) return "bad-action";
                if (game.Prompts.Current?.Id != id) return "stale-or-invalid-choice";
                _promptScreen ??= new Pal4PromptScreen();
                _promptScreen.Synchronize(game);
                string result = _promptScreen.HandleAction(game, parts[1]);
                if (game.Prompts.Current == null) RestoreGameplayInput();
                return result;
            }
            case "object-visible":
                return game.IsObjectVisible(argument) ? "true" : "false";
            case "status":
                return $"scene={game.Scene}/{game.Block} data={game.DataBlock} fn={game.Vm.CurrentFunctionName} " +
                       $"running={game.Vm.IsRunning} dialogs={game.DialogCount} global0={game.GetSharedGlobal(0)} " +
                       $"faults={game.FaultCount} aborts={game.AbortCount} canWalk={game.CanWalk} leader={game.LeaderSlot} " +
                       $"location={Pal4WorldView.ToUnreal(game.PlayerPosition.X, game.PlayerPosition.Y, game.PlayerPosition.Z)} " +
                       $"pal4={game.PlayerPosition} " +
                       $"gobs={_sceneEntities?.PropCount ?? 0} npcs={_sceneEntities?.NpcCount ?? 0} companion={_sceneEntities?.CompanionVisible == true} " +
                       $"movie={game.PendingMovie ?? "-"} voice={game.LastDialogVoice ?? "-"} voicePlaying={game.IsDialogVoicePlaying} " +
                       $"menuOpen={_gameMenu != null} autoDialogue={game.AutoDialogueEnabled} dialogVisible={game.IsDialogVisible} " +
                       $"bgm={game.CurrentMusic ?? "-"} facingYaw={Pal4WorldView.ToUnrealYaw(game.PlayerAngle):F1} cameraYaw={_camera?.ActorRotation.Yaw:F1} " +
                       $"cameraShot={game.ScriptCameraShot ?? "-"} cameraMoving={game.IsCameraMoving} cameraEye={_camera?.ActorLocation} " +
                       $"cameraDist={_followDistance.Distance:0.#} " +
                       $"interaction={game.GetNpcInteractionTarget()?.Name ?? game.GetInteractionTarget()?.Name ?? "-"}";
            case "stub-stats":
            {
                string stats = game.HostApiStats();
                UnrealSharp.Log.UnrealLogger.Log("Pal4", "[pal4] " + stats);
                return stats;
            }
            case "item-count":
                return int.TryParse(argument, out int item) ? game.GetItemCount(item).ToString() : "bad-item";
            case "party-state":
                return System.Text.Json.JsonSerializer.Serialize(_sceneEntities?.PartySnapshot(game));
            case "party-show":
                game.DebugShowParty();
                return "ok";
            case "menu-action":
                return HandleGameMenuAction(game, argument);
            case "skip-movie":
                if (game.PendingMovie == null) return "no-movie";
                _movies?.Stop();
                game.CompleteMovie();
                return "ok";
            case "advance":
                AdvanceDialog(game);
                return "ok";
            case "dialog-preview":
                game.ShowDebugDialog(argument);
                return "ok";
            case "poetry":
            {
                string[] parts = argument.Split(',');
                if (parts.Length != 2 ||
                    !int.TryParse(parts[0], out int poetryId) ||
                    !int.TryParse(parts[1], out int show))
                {
                    return "bad-args";
                }

                game.SetPoetryVisible(poetryId, show != 0);
                return "ok";
            }
            case "effect":
            {
                if (_effects == null || _game is not { } effectGame) return "no-session";
                _effects.Play(new Pal4EffectPlay(argument.Trim(), effectGame.PlayerPosition,
                    effectGame.PlayerAngle, 1, Loop: false, Anchor: "debug"));
                return $"ok active={_effects.ActiveCount}";
            }
            case "effect-pos":
            {
                if (_effects == null) return "no-session";
                string[] parts = argument.Split(',');
                if (parts.Length != 4 ||
                    !float.TryParse(parts[1], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float fx) ||
                    !float.TryParse(parts[2], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float fy) ||
                    !float.TryParse(parts[3], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float fz))
                {
                    return "bad-args";
                }

                _effects.Play(new Pal4EffectPlay(parts[0].Trim(), new Vector3(fx, fy, fz),
                    0f, 1, Loop: false, Anchor: "debug"));
                return $"ok active={_effects.ActiveCount}";
            }
            case "night":
                game.DebugSetTempGameState(
                    string.Equals(argument, "on", StringComparison.OrdinalIgnoreCase) ? 1 : 0);
                return game.IsNight ? "night" : "day";
            case "effects":
                return _effects == null
                    ? "no-session"
                    : $"active={_effects.ActiveCount} placements={_effects.PlacementCount}";
            case "effects-detail":
                return _effects?.Describe(argument) ?? "no-session";
            case "effects-upload-stats":
            {
                if (argument == "reset") _effects?.ResetUploadStats();
                string value = _effects?.UploadSummary ?? "no-session";
                UnrealSharp.Log.UnrealLogger.Log("Pal4", "[pal4] effect uploads " + value);
                return value;
            }
            case "effects-gpu":
            {
                if(argument=="on") _effects?.SetGpuBillboards(true);
                else if(argument=="off") _effects?.SetGpuBillboards(false);
                else if(argument!="" && argument!="stats") return "bad-effects-gpu-action";
                string value=_effects?.GpuSummary??"no-session";
                UnrealSharp.Log.UnrealLogger.Log("Pal4","[pal4] gpu billboards "+value);
                return value;
            }
            case "tick-profile":
            {
                string value = _tickProfile.Control(argument);
                game.RecordWalkTiming = _tickProfile.Enabled ? _tickProfile.End : null;
                // Android's per-line log limit otherwise truncates detailed JSON.
                int parts = (value.Length + 599) / 600;
                for (int i = 0; i < parts; i++)
                    UnrealSharp.Log.UnrealLogger.Log("Pal4", $"[pal4] tick profile {i + 1}/{parts} " +
                        value.Substring(i * 600, Math.Min(600, value.Length - i * 600)));
                return value;
            }
            case "effects-state":
                return System.Text.Json.JsonSerializer.Serialize(_effects?.Snapshot());
            case "effect-placements":
                return System.Text.Json.JsonSerializer.Serialize(game.Population.Objects
                    .Where(o => o.Kind == GobKind.Effect && o.Parameters != null &&
                        o.Parameters.ContainsKey("PAL4_GameObject-effect-name"))
                    .Select(o => new {
                        gob = o.Name, effect = o.Parameters!["PAL4_GameObject-effect-name"],
                        position = new[] { o.Position.X, o.Position.Y, o.Position.Z },
                        rotation = new[] { o.Rotation.X, o.Rotation.Y, o.Rotation.Z }, scale = o.Scale,
                    }));
            case "fire":
                return game.FireTrigger(argument) ? "ok" : "not-found";
            case "scene":
            {
                string[] parts = argument.Split('/');
                if (parts.Length != 2 || !game.StartScene(parts[0], parts[1])) return "bad-scene";
                _movies?.Stop();
                StopDialogVoice();
                return "ok";
            }
            case "global":
            {
                string[] parts = argument.Split('=');
                if (parts.Length != 2 || !int.TryParse(parts[0], out int slot) ||
                    slot < 0 || slot >= AsGlobalContext.SharedGlobalCount ||
                    !uint.TryParse(parts[1], out uint value))
                {
                    return "bad-global";
                }

                game.SetSharedGlobal(slot, value);
                return "ok";
            }
            case "warp":
            {
                string[] parts = argument.Split(',');
                if (parts.Length != 3 ||
                    !float.TryParse(parts[0], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float x) ||
                    !float.TryParse(parts[1], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float y) ||
                    !float.TryParse(parts[2], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float z))
                {
                    return "bad-position";
                }

                game.DebugSetPlayerPosition(new Vector3(x, y, z));
                return "ok";
            }
            case "camera":
            {
                if (string.Equals(argument, "clear", StringComparison.OrdinalIgnoreCase))
                {
                    game.DebugClearCameraPose();
                    return "ok";
                }

                string[] parts = argument.Split(',');
                if (parts.Length != 6)
                {
                    return "bad-camera";
                }

                var values = new float[6];
                for (int i = 0; i < values.Length; i++)
                {
                    if (!float.TryParse(parts[i], System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out values[i]))
                    {
                        return "bad-camera";
                    }
                }

                game.DebugSetCameraPose(
                    new Vector3(values[0], values[1], values[2]),
                    new Vector3(values[3], values[4], values[5]));
                return "ok";
            }
            case "interact":
                return game.TryInteract() ? "ok" : "no-target";
            case "flash":
            {
                string[] parts = argument.Split(',',
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (parts.Length == 0) return "bad-flash";
                bool white = false;
                bool fadeIn = false;
                bool modeSeen = false;
                float seconds = 0.5f;
                foreach (string part in parts)
                {
                    if (part.Equals("white", StringComparison.OrdinalIgnoreCase))
                    {
                        white = true;
                    }
                    else if (part.Equals("in", StringComparison.OrdinalIgnoreCase))
                    {
                        fadeIn = true;
                        modeSeen = true;
                    }
                    else if (part.Equals("out", StringComparison.OrdinalIgnoreCase))
                    {
                        fadeIn = false;
                        modeSeen = true;
                    }
                    else if (float.TryParse(part, System.Globalization.NumberStyles.Float,
                                 System.Globalization.CultureInfo.InvariantCulture, out float parsed))
                    {
                        seconds = Math.Max(0f, parsed);
                    }
                }

                if (!modeSeen) return "bad-flash";
                game.SetScreenFade(fadeIn ? 1f : 0f, fadeIn ? 0f : 1f, seconds, white);
                return $"ok {(fadeIn ? "in" : "out")} {(white ? "white" : "black")} {seconds:0.##}s";
            }
            case "exec":
                // Console arguments keep spaces through the game command
                // channel, unlike the Android RUN broadcast's short cmd extra.
                UPal3DebugOverlay.ExecConsoleCommand(argument);
                return "ok";
            case "diagnostics":
                SetDiagnosticsVisible(argument switch
                {
                    "on" => true,
                    "off" => false,
                    _ => !_diagnosticsVisible,
                });
                return _diagnosticsVisible ? "on" : "off";
            case "native-save":
            {
                if (!int.TryParse(argument, out int slot) ||
                    slot < 0 || slot > Pal4SaveStore.ManualSlots) return "bad-slot";
                if (!game.CanSave) return "not-controllable";
                _saveStore ??= new Pal4SaveStore();
                Pal4SaveSnapshot snapshot = game.CaptureSaveSnapshot();
                if (!_saveStore.Write(slot, snapshot)) return "failed";
                if (slot == Pal4SaveStore.AutoSlot) _autoSaveCooldown = 120f;
                return $"ok slot={slot} scene={snapshot.Scene}/{snapshot.Block}";
            }
            case "native-load":
            {
                if (!int.TryParse(argument, out int slot) ||
                    slot < 0 || slot > Pal4SaveStore.ManualSlots) return "bad-slot";
                _saveStore ??= new Pal4SaveStore();
                if (_saveStore.Read(slot) == null) return "not-found";
                LoadNativeSlot(slot);
                return "ok";
            }
            case "native-saves":
            {
                _saveStore ??= new Pal4SaveStore();
                var text = new System.Text.StringBuilder();
                foreach (Pal4SaveSlotInfo entry in _saveStore.List())
                {
                    if (text.Length > 0) text.Append("; ");
                    text.Append($"{entry.Slot}:{entry.Scene}/{entry.Block}@{entry.Progress}");
                }
                return text.Length > 0 ? text.ToString() : "none";
            }
            case "save-menu-scroll":
            {
                if (_saveMenu == null) return "no-menu";
                if (!float.TryParse(argument, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float delta))
                {
                    return "bad-delta";
                }

                _saveMenu.ScrollScrollBoxBy("save_slots", delta);
                return "ok";
            }
            case "save-menu-select":
            {
                if (_saveMenu == null) return "no-menu";
                if (!int.TryParse(argument, out int slot) ||
                    slot < Pal4SaveStore.AutoSlot || slot > Pal4SaveStore.ManualSlots) return "bad-slot";
                _saveSelectedSlot = slot;
                _saveOverwriteSlot = -1;
                RefreshNativeSaveMenu();
                return "ok";
            }
            case "save-menu-save":
            {
                if (_saveMenu == null) return "no-menu";
                if (!int.TryParse(argument, out int slot) ||
                    slot <= Pal4SaveStore.AutoSlot || slot > Pal4SaveStore.ManualSlots) return "bad-slot";
                if (!game.CanWalk) return "not-controllable";
                SaveNativeSlot(game, slot);
                return "ok";
            }
            case "load-state":
                return $"canWalk={game.CanWalk} locked={game.IsPlayerLocked} vm={game.Vm.IsRunning} " +
                       $"moving={game.IsPlayerMoving} pending={game.PendingArenaLoad != null} " +
                       $"worldLoad={_worldLoadActive} pinned={_loadingPinned} screen={_sceneLoading != null} " +
                       $"stick={_touchStick.Visible} visible={game.PlayerVisible} night={game.IsNight} " +
                       $"cg={game.CgEffect}";
            case "script-fn":
                return game.Scene is { } scriptScene && game.StartFunction(scriptScene, argument)
                    ? "ok"
                    : "failed";
            case "trigger-state":
                return game.DebugTriggerState();
            case "jump-info":
            {
                Vector3 landing = default;
                bool spot = game.CanWalk && game.FindJumpSpot(out landing);
                return $"zone={game.JumpZoneName} canWalk={game.CanWalk} spot={spot} " +
                       $"landing=({landing.X:0.#},{landing.Y:0.#},{landing.Z:0.#})";
            }
            case "jump":
                return game.TryJump(1f) ? "ok" : "no-spot";
            case "jump-debug":
                return game.DebugJumpState();
            case "set-angle":
                if (!float.TryParse(argument, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float angle))
                {
                    return "bad-angle";
                }

                game.DebugSetPlayerAngle(angle % 360f);
                return "ok";
            case "leap-probe":
            {
                string[] parts = argument.Split(',');
                if (parts.Length != 2 ||
                    !float.TryParse(parts[0], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float probeAngle) ||
                    !float.TryParse(parts[1], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float maxDistance))
                {
                    return "bad-probe";
                }

                bool found = game.ProbeLeapRaw(probeAngle, maxDistance,
                    out Vector3 probeLanding, out float probeDistance);
                return $"ok={found} dist={probeDistance:0.#} " +
                       $"landing=({probeLanding.X:0.#},{probeLanding.Y:0.#},{probeLanding.Z:0.#})";
            }
            case "story-point":
            {
                Pal4StoryPoint? point = Pal4StoryPoints.Find(argument);
                if (point == null) return "not-found";
                return game.StartAtStoryPoint(point) ? "ok" : "failed";
            }
            case "save-load":
            {
                if (!int.TryParse(argument, out int slotIndex)) return "bad-slot";
                string? dataRoot = ResolveDataRoot();
                if (string.IsNullOrWhiteSpace(dataRoot)) return "no-data";
                Pal4SaveSlot? slot = null;
                foreach (Pal4SaveSlot candidate in Pal4SaveFile.Enumerate(dataRoot))
                {
                    if (candidate.Index != slotIndex) continue;
                    slot = candidate;
                    break;
                }

                if (slot == null) return "not-found";
                var point = new Pal4StoryPoint(
                    $"save-{slot.Index}", slot.Title, slot.Scene, slot.Block, slot.Progress,
                    X: slot.Position.X, Y: slot.Position.Y, Z: slot.Position.Z, Angle: slot.Angle, DataBlock: slot.DataBlock);
                return game.StartAtStoryPoint(point) ? "ok" : "failed";
            }
            default:
                return "unknown-command";
        }
    }

    private bool TickGameMenu(Pal4GameSession game, bool openFromTouch)
    {
        if (_presentationMenu is { } presentation)
        {
            // The game menu stays behind the panel; drop any clicks/Tab action
            // it captured so closing the panel cannot replay a stale command.
            if (_gameMenu is { } behind)
            {
                while (behind.ConsumeClickedButton(out _)) { }
            }

            if (presentation.TryConsumeAction(out string action)) HandleGameMenuAction(game, action);
            return true;
        }
        if (_gameMenu is { } menu)
        {
            if (menu.ConsumeClickedButton(out var action)) HandleGameMenuAction(game, action.ToString());
            return true;
        }
        return game.Block != null && UGameplayStatics.GetPlayerController(0) is { } controller &&
            (controller.WasInputKeyJustPressed(Keys.Tab) || openFromTouch) &&
            HandleGameMenuAction(game, "open") == "ok";
    }

    private string HandleGameMenuAction(Pal4GameSession game, string action)
    {
        switch (action)
        {
            case "open" when _gameMenu == null && game.Block != null && game.PendingMovie == null:
                try
                {
                    _gameMenu = CreateInteractiveLayout("Pal4GameMenu.xml", "Pal4GameMenuTheme.json");
                    RefreshAutoDialogueLabel(game);
                    // Keep the menu button in sync with RC diagnostics commands.
                    RefreshDiagnosticsLabel();
                    return "ok";
                }
                catch (Exception error)
                {
                    RemoveGameMenu();
                    RestoreGameplayInput();
                    UnrealSharp.Log.UnrealLogger.LogError("Pal4", "[pal4] cannot open in-game menu: " + error.Message);
                    return "menu-failed";
                }
            case "pal4_menu_auto" when _gameMenu != null:
                game.AutoDialogueEnabled = !game.AutoDialogueEnabled;
                RefreshAutoDialogueLabel(game);
                using (var hint = game.AutoDialogueEnabled
                    ? URuntimeJsonWidgetLibrary.GetLocalizedText("pal4.dialog.auto_hint", "空格 / 自动继续")
                    : URuntimeJsonWidgetLibrary.GetLocalizedText("pal4.dialog.manual_hint", "空格继续"))
                {
                    _dialogWidget?.SetElementTextValue("hint", hint);
                    _dialogWidget?.SetElementTextValue("hint_right", hint);
                }
                return "ok";
            case "pal4_menu_diagnostics" when _gameMenu != null:
                SetDiagnosticsVisible(!_diagnosticsVisible);
                return "ok";
            case "pal4_menu_saves" when _gameMenu != null:
            case "pal4_menu_save" when _gameMenu != null:
            case "pal4_menu_load" when _gameMenu != null:
                if (!OpenNativeSaveMenu(returnToGameMenu: true)) return "unavailable";
                RemoveGameMenu();
                return "ok";
            case "pal4_menu_story" when _gameMenu != null:
                // Reuse the title-screen checkpoint list; the world is paused
                // while it is open and a selection restarts the session.
                RemoveGameMenu();
                OpenStoryMenu();
                return "ok";
            case "pal4_menu_maze" when _gameMenu != null:
                // PAL3-style "maze exit or story point": the same list with
                // the block's scene-transfer events on top, then checkpoints.
                RemoveGameMenu();
                OpenStoryMenu(withMazeExits: true);
                return "ok";
            case "pal4_menu_audio" when _gameMenu != null:
                _presentationMenu ??= Pal4PresentationMenu.TryCreate(AudioSettings,
                    () => ApplyAudioSettings(save: true), _touchStick);
                return _presentationMenu != null ? "ok" : "unavailable";
            case "pal4_audio_close" when _presentationMenu != null:
                ClosePresentationMenu();
                return "ok";
            case "pal4_presentation_resume" when _presentationMenu != null:
            case "pal4_menu_resume" when _gameMenu != null:
                RemoveGameMenu();
                RestoreGameplayInput();
                return "ok";
            case "pal4_menu_mainmenu" when _gameMenu != null:
                RemoveGameMenu();
                ReturnToPal4Title();
                return "ok";
            default:
                if (_presentationMenu is { } settings)
                    return settings.HandleAudioAction(action) ? "ok" : settings.HandleGraphicsAction(action) ?? "unavailable";
                return "unavailable";
        }
    }

    /// <summary>
    /// Returns to the PAL4 title (not the GameHost launcher): closes overlays,
    /// disposes the session (world meshes, entities, player, camera, CPKs) and
    /// rebuilds the title menu plus its ZJM backdrop.
    /// </summary>
    private void ReturnToPal4Title()
    {
        CloseStoryMenu();
        CloseLoadMenu(restoreTitle: false);
        CloseNativeSaveMenu();
        ReleaseSession();
        ShowTitleMenu();
    }

    private void RefreshAutoDialogueLabel(Pal4GameSession game)
    {
        using var label = game.AutoDialogueEnabled
            ? URuntimeJsonWidgetLibrary.GetLocalizedText("pal4.menu.auto_on", "自动对话 · 开")
            : URuntimeJsonWidgetLibrary.GetLocalizedText("pal4.menu.auto_off", "自动对话 · 关");
        _gameMenu?.SetElementTextValue("pal4_menu_auto", label);
    }

    private void RemoveGameMenu()
    {
        ClosePresentationMenu();
        if (_gameMenu == null) return;
        URuntimeJsonWidgetLibrary.RemoveJsonWidget(_gameMenu);
        _gameMenu = null;
    }

    /// <summary>
    /// Shows the original loading screen while a script-requested block load
    /// is pending, and keeps it up while the staged world upload runs. The
    /// block is entered one frame after the screen has had a chance to
    /// render; the screen is dismissed 0.5s after the world is ready.
    /// </summary>
    private void TickSceneLoading(Pal4GameSession game, float deltaTime)
    {
        if (game.PendingArenaLoad is { } pending)
        {
            // A pending load is a new object for every giArenaLoad. Re-arm the
            // hold on each new one: chained loads (a block init that requests
            // another block in the same frame) otherwise inherit the previous
            // wait's expired state and never call ContinueArenaLoad.
            if (!ReferenceEquals(pending, _trackedArenaLoad))
            {
                _trackedArenaLoad = pending;
                _sceneLoadingDismiss = 0f;
                if (!pending.ShowLoading)
                {
                    game.ContinueArenaLoad();
                    return;
                }

                _sceneLoadingWait = 0.25f;
                EnsureLoadingScreen();
                if (_sceneLoading == null)
                {
                    // No ui.cpk or loading.xml: do not hold the VM hostage.
                    game.ContinueArenaLoad();
                    return;
                }

                _sceneLoading.SetProgress(0f);
                _sceneLoading.SetDestination(DescribeLoadingDestination(game, pending.Scene, pending.Block));
                _sceneLoading.SetTask("正在准备场景", $"{pending.Scene}/{pending.Block}");
            }

            _sceneLoading?.Tick(deltaTime);
            if (_sceneLoadingWait > 0)
            {
                _sceneLoadingWait -= deltaTime;
                if (_sceneLoadingWait <= 0)
                {
                    game.ContinueArenaLoad();
                }
            }
            return;
        }

        _trackedArenaLoad = null;
        if (_sceneLoading == null) return;
        _sceneLoading.Tick(deltaTime);
        if (_worldLoadActive)
        {
            _sceneLoadingDismiss = 0f;
            return;
        }

        if (_loadingPinned)
        {
            // A session that never produces a block must not pin a black
            // screen forever (e.g. a script that faults during startup).
            _loadingPinTime += deltaTime;
            if (_loadingPinTime < 5f)
            {
                _sceneLoadingDismiss = 0f;
                return;
            }

            _loadingPinned = false;
        }

        _sceneLoadingDismiss += deltaTime;
        if (_sceneLoadingDismiss >= 0.5f)
        {
            _sceneLoading.Dispose();
            _sceneLoading = null;
        }
    }

    /// <summary>Human-readable destination for the loading row: world-map
    /// titles first, then the area table, then the raw scene id.</summary>
    private static string DescribeLoadingDestination(Pal4GameSession game, string scene, string block)
    {
        if (Pal4WorldMapLayout.TitleForDestination(scene) is { Length: > 0 } title)
        {
            return title;
        }

        string area = Pal4AreaNames.Resolve(scene, block, game.StoryProgress);
        return area.Length > 0 ? area : scene;
    }

    private void UpdateScreenFade(Pal4GameSession game)
    {
        float alpha = Math.Clamp(game.ScreenFadeAlpha, 0f, 1f);
        if (alpha <= 0.001f)
        {
            HideScreenFade();
            return;
        }

        // Above HUD/dialogue, below movies (125), touch buttons (130) and the
        // loading screen (200): the actdrop covers the scene but keeps the
        // movie, skip/menu buttons and loading artwork visible.
        _screenFade ??= URuntimeJsonWidgetLibrary.CreatePassiveJsonWidget(ScreenFadeLayout, 120);
        if (_screenFade == null) return;
        bool white = game.ScreenFadeWhite;
        _screenFade.SetElementRenderOpacity("black", white ? 0f : alpha);
        _screenFade.SetElementRenderOpacity("white", white ? alpha : 0f);
        if (_screenFade.Visibility != ESlateVisibility.HitTestInvisible)
        {
            _screenFade.Visibility = ESlateVisibility.HitTestInvisible;
        }
    }

    private void HideScreenFade()
    {
        if (_screenFade is { } widget && widget.IsValid() &&
            widget.Visibility != ESlateVisibility.Collapsed)
        {
            widget.Visibility = ESlateVisibility.Collapsed;
        }
    }

    private void EnsureLoadingScreen()
    {
        _sceneLoading ??= Pal4LoadingScreen.TryCreate(ResolveDataRoot());
    }

    private void CloseSceneLoading()
    {
        _loadingPinned = false;
        _loadingPinTime = 0f;
        _worldLoadActive = false;
        _sceneLoading?.Dispose();
        _sceneLoading = null;
    }

    private void StepWorldLoading()
    {
        // Keep the frame under ~8ms; each item may decode a DDS and create a
        // procedural mesh section, so check the clock between items.
        _worldLoadClock.Restart();
        bool playerDone = TryFinishPlayerLoading();
        while (_worldLoadClock.ElapsedMilliseconds < 8)
        {
            bool worldDone = _worldView?.UploadComplete != false;
            bool entitiesDone = _sceneEntities is not { } entities || !entities.BuildActive;
            if (worldDone && entitiesDone)
            {
                if (playerDone)
                {
                    CompleteWorldLoading();
                    return;
                }
                break;
            }

            if (!worldDone)
            {
                _worldView!.StepUpload(1);
            }
            else if (_sceneEntities is { } pendingEntities && pendingEntities.StepScene(1) == 0)
            {
                // Give the Loading UI another frame when a worker is still
                // preparing the next model.
                break;
            }
        }

        UpdateWorldProgress();
    }

    private void CompleteWorldLoading()
    {
        _worldLoadActive = false;
        _loadingPinned = false;
        _loadingPinTime = 0f;
        ApplySceneFog(_worldView?.Fog ?? Pal4FogSettings.None);
        int effects = _effects?.PlacementCount ?? 0;
        _sceneLoading?.SetTask("场景就绪", effects > 0 ? $"环境特效 {effects} 处" : "加载完成");
        _sceneLoading?.SetProgress(1f);
        _sceneLoadingDismiss = 0f;
        _worldView?.FinishUpload();
        _worldAssets?.Dispose();
        _worldAssets = null;
        _worldLoadClock.Reset();
        _autoSaveWaitForWalk = true;
    }

    private void UpdateWorldProgress()
    {
        if (_sceneLoading == null) return;
        int worldTotal = _worldView?.UploadTotal ?? 0;
        int worldDone = _worldView?.UploadDone ?? 0;
        int entityTotal = _sceneEntities?.BuildTotal ?? 0;
        int entityDone = _sceneEntities?.BuildDone ?? 0;
        bool playerDone = _playerView?.Ready != false;
        int playerTotal = _playerView != null ? 1 : 0;
        int total = worldTotal + entityTotal + playerTotal;
        if (total <= 0) return;

        bool worldComplete = worldDone >= worldTotal;
        bool entitiesComplete = entityDone >= entityTotal;
        string phase;
        string detail;
        if (!worldComplete)
        {
            phase = "正在加载场景网格";
            detail = _worldView?.CurrentTask ?? string.Empty;
        }
        else if (!entitiesComplete)
        {
            phase = "角色与物件加载中";
            detail = _sceneEntities?.CurrentTask ?? string.Empty;
        }
        else if (!playerDone)
        {
            phase = "角色与物件加载中";
            detail = "正在准备主角动作";
        }
        else
        {
            phase = "场景就绪";
            int effects = _effects?.PlacementCount ?? 0;
            detail = effects > 0 ? $"环境特效 {effects} 处" : string.Empty;
        }

        _sceneLoading.SetTask(phase, detail);
        _sceneLoading.SetProgress((float)(worldDone + entityDone + (playerDone ? playerTotal : 0)) / total);
    }

    private void PlayEffect(Pal4EffectPlay request)
    {
        if (_game is { } game && !ReferenceEquals(_shownPopulation, game.Population))
            _pendingEffects.Add((game.Population, request));
        else _effects?.Play(request);
    }

    private void StopEffect(string anchor) => _effects?.Stop(anchor);

    private void AddDiagnosticLog(string message)
    {
        if (string.IsNullOrEmpty(message)) return;
        string text = message.Replace('\n', ' ').Replace('\r', ' ');
        if (text.Length > 140) text = text[..140] + "…";
        if (_diagnosticLog.Count >= 64) _diagnosticLog.Dequeue();
        _diagnosticLog.Enqueue(text);
        _diagnosticLogVersion++;
    }

    private void SetDiagnosticsVisible(bool visible)
    {
        _diagnosticsVisible = visible;
        if (!visible)
        {
            if (_diagnostics != null)
            {
                URuntimeJsonWidgetLibrary.RemoveJsonWidget(_diagnostics);
                _diagnostics = null;
            }
        }
        else if (_game != null)
        {
            _diagnostics ??= URuntimeJsonWidgetLibrary.CreateJsonWidgetFromFile(
                LayoutFolder + "Pal4Diagnostics.json", 120, false);
            if (_diagnostics == null)
            {
                _diagnosticsVisible = false;
            }
            else
            {
                _diagnosticsTimer = 0f;
                _shownDiagnosticLogVersion = -1;
            }
        }

        RefreshDiagnosticsLabel();
    }

    private void RefreshDiagnosticsLabel()
    {
        _gameMenu?.SetElementText("pal4_menu_diagnostics",
            _diagnosticsVisible ? "诊断面板 · 开" : "诊断面板 · 关");
    }

    private void UpdateDiagnostics(Pal4GameSession game, float deltaTime)
    {
        if (!_diagnosticsVisible || _diagnostics == null) return;
        _diagnosticsTimer -= deltaTime;
        if (_diagnosticsTimer > 0f) return;
        _diagnosticsTimer = 0.2f;

        string function = game.Vm.CurrentFunctionName;
        if (!string.IsNullOrEmpty(function) && function != "<none>")
        {
            _lastScriptName = $"{game.Scene}.{function}";
        }

        Vector3 position = game.PlayerPosition;
        string status =
            $"script={_lastScriptName}\n" +
            $"scene={game.Scene}/{game.Block} data={game.DataBlock} global0={game.GetSharedGlobal(0)}\n" +
            $"vm={game.Vm.IsRunning} dialogs={game.DialogCount} faults={game.FaultCount} " +
            $"aborts={game.AbortCount} canWalk={game.CanWalk} locked={game.IsPlayerLocked} " +
            $"visible={game.PlayerVisible}\n" +
            $"pendingLoad={game.PendingArenaLoad != null} worldLoad={_worldLoadActive} " +
            $"loading={_sceneLoading != null}\n" +
            $"pos=({position.X:0.#},{position.Y:0.#},{position.Z:0.#}) angle={game.PlayerAngle:0.#}";
        _diagnostics.SetElementText("diag_status", status);

        if (_diagnosticLogVersion != _shownDiagnosticLogVersion)
        {
            var lines = new System.Text.StringBuilder();
            int skip = Math.Max(0, _diagnosticLog.Count - 10);
            int index = 0;
            foreach (string line in _diagnosticLog)
            {
                if (index++ < skip) continue;
                lines.AppendLine(line);
            }

            _diagnostics.SetElementText("diag_lines", lines.ToString());
            _shownDiagnosticLogVersion = _diagnosticLogVersion;
        }
    }

    private bool OpenNativeSaveMenu(bool returnToGameMenu)
    {
        if (_saveMenu != null) return false;
        _saveStore ??= new Pal4SaveStore();
        _saveEntries.Clear();
        _saveEntries.AddRange(_saveStore.List());
        try
        {
            FVector2D viewport = UWidgetLayoutLibrary.ViewportSize;
            double dpi = Math.Max(0.001, UWidgetLayoutLibrary.ViewportScale);
            _saveMenu = URuntimeJsonWidgetLibrary.CreateJsonWidget(
                Pal4SaveMenuLayout.Build(viewport.X / dpi, viewport.Y / dpi, Pal4SaveStore.ManualSlots), 120);
        }
        catch (Exception error)
        {
            UnrealSharp.Log.UnrealLogger.LogError("Pal4", "[pal4] cannot open save menu: " + error);
            return false;
        }

        if (_saveMenu == null) return false;
        _saveReturnToGameMenu = returnToGameMenu && _game != null;
        _saveSelectedSlot = Pal4SaveStore.AutoSlot;
        _saveOverwriteSlot = -1;
        RefreshNativeSaveMenu();
        _saveMenu.ResetScrollBox("save_slots");
        // Keep the title/menu visible behind the panel; only the interactive
        // save screen takes input.
        return true;
    }

    private void CloseNativeSaveMenu()
    {
        if (_saveMenu == null) return;
        URuntimeJsonWidgetLibrary.RemoveJsonWidget(_saveMenu);
        _saveMenu = null;
    }

    private void RefreshNativeSaveMenu()
    {
        if (_saveMenu is not { } menu) return;
        for (int slot = Pal4SaveStore.AutoSlot; slot <= Pal4SaveStore.ManualSlots; slot++)
        {
            Pal4SaveSlotInfo? entry = FindSaveEntry(slot);
            string selection = slot == _saveSelectedSlot ? "> " : string.Empty;
            string text;
            if (entry != null)
            {
                string story = Pal4StoryProgress.Describe(entry.Progress, null, null);
                string map = Pal4AreaNames.Resolve(entry.Scene, entry.Block, entry.Progress);
                if (map.Length == 0) map = entry.Scene + "/" + entry.Block;
                string date = entry.SavedAtUtc.ToLocalTime().ToString("yyyy.MM.dd HH:mm");
                string label = slot == Pal4SaveStore.AutoSlot ? "自动存档" : $"存档 {slot:00}";
                // The selected-row marker is safe now that JsonWidget gives
                // auto-wrapped labels the full button width: the text block
                // no longer re-wraps at the width of the previous short text
                // (e.g. "槽位 5 · 空") right after a save.
                text = $"{selection}{label} · {story} · {map} · {date}";
            }
            else
            {
                string label = slot == Pal4SaveStore.AutoSlot ? "自动存档" : $"槽位 {slot}";
                text = $"{selection}{label} · 空";
            }

            menu.SetElementText($"slot_{slot}", text);
        }

        RefreshSaveSelection();
        menu.SetElementText("menu_status", string.Empty);
    }

    private void RefreshSaveSelection()
    {
        if (_saveMenu is not { } menu) return;
        int slot = _saveSelectedSlot;
        Pal4SaveSlotInfo? entry = FindSaveEntry(slot);
        menu.SetElementText("selected_slot_title",
            slot == Pal4SaveStore.AutoSlot ? "自动存档" : $"存档 {slot}");

        if (entry != null)
        {
            string story = Pal4StoryProgress.Describe(entry.Progress, null, null);
            string map = Pal4AreaNames.Resolve(entry.Scene, entry.Block, entry.Progress);
            menu.SetElementText("selected_slot_status",
                (story.Length > 0 ? story + "\n" : string.Empty) +
                (map.Length > 0 ? map + "\n" : string.Empty) +
                $"{entry.Scene}/{entry.Block} · {entry.Progress}\n" +
                $"游玩 {FormatSavePlayTime(entry.PlaySeconds)}\n" +
                $"{entry.SavedAtUtc.ToLocalTime():yyyy.MM.dd HH:mm}");
        }
        else
        {
            menu.SetElementText("selected_slot_status", "空存档");
        }

        bool canSave = slot > Pal4SaveStore.AutoSlot && _game is { CanSave: true };
        menu.SetElementVisible("load_selected", entry != null);
        menu.SetElementVisible("save_selected", canSave);
        menu.SetElementVisible("save_hint", !canSave);
        menu.SetElementVisible("saves_original", _game == null);
        menu.SetElementText("save_hint",
            slot == Pal4SaveStore.AutoSlot ? "由系统自动写入"
            : _game == null ? "进入游戏后可存档"
            : "角色可操作时可存档");
        menu.SetElementText("save_selected",
            _saveOverwriteSlot == slot ? "确认覆盖存档" : "写入存档");
    }

    private void TickNativeSaveMenu(Pal4GameSession? game)
    {
        if (_saveMenu is not { } menu) return;
        if (!menu.ConsumeClickedButton(out var clicked)) return;

        string action = clicked.ToString();
        if (string.Equals(action, "save_close", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(action, "saves_back", StringComparison.OrdinalIgnoreCase))
        {
            CloseNativeSaveMenu();
            if (_saveReturnToGameMenu && game != null)
            {
                _saveReturnToGameMenu = false;
                HandleGameMenuAction(game, "open");
            }
            else
            {
                RestoreInputAfterSaveMenu();
            }
            return;
        }

        if (string.Equals(action, "saves_original", StringComparison.OrdinalIgnoreCase))
        {
            // Title-only escape hatch for the original 83 Steam saves.
            CloseNativeSaveMenu();
            OpenSaveMenu();
            return;
        }

        if (string.Equals(action, "save_scroll_up", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(action, "save_scroll_down", StringComparison.OrdinalIgnoreCase))
        {
            // Touch drags often start on a slot button, which captures the
            // gesture; explicit paging keeps the list usable on Android.
            float delta = action.EndsWith("up", StringComparison.OrdinalIgnoreCase) ? -448f : 448f;
            menu.ScrollScrollBoxBy("save_slots", delta);
            return;
        }

        if (action.StartsWith("slot_", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(action.AsSpan(5), out int clickedSlot) &&
            clickedSlot >= Pal4SaveStore.AutoSlot && clickedSlot <= Pal4SaveStore.ManualSlots)
        {
            if (clickedSlot == _saveSelectedSlot) return;
            _saveSelectedSlot = clickedSlot;
            _saveOverwriteSlot = -1;
            RefreshNativeSaveMenu();
            return;
        }

        if (string.Equals(action, "load_selected", StringComparison.OrdinalIgnoreCase))
        {
            if (FindSaveEntry(_saveSelectedSlot) == null)
            {
                menu.SetElementText("menu_status", "该槽位没有存档。");
                return;
            }

            LoadNativeSlot(_saveSelectedSlot);
            return;
        }

        if (string.Equals(action, "save_selected", StringComparison.OrdinalIgnoreCase))
        {
            if (game is not { CanSave: true } || _saveSelectedSlot <= Pal4SaveStore.AutoSlot)
            {
                menu.SetElementText("menu_status", "当前状态不能存档。");
                return;
            }

            if (_saveOverwriteSlot != _saveSelectedSlot && FindSaveEntry(_saveSelectedSlot) != null)
            {
                _saveOverwriteSlot = _saveSelectedSlot;
                RefreshSaveSelection();
                menu.SetElementText("menu_status",
                    $"再次点击“确认覆盖存档”覆盖槽位 {_saveSelectedSlot}。");
                return;
            }

            SaveNativeSlot(game, _saveSelectedSlot);
        }
    }

    private void RestoreInputAfterSaveMenu()
    {
        if (_game != null)
        {
            RestoreGameplayInput();
            return;
        }

        if (UGameplayStatics.GetPlayerController(0) is { } titlePc)
        {
            // Back at the title: keep UMG input alive for the title buttons.
            WidgetLibrary.SetInputModeGameAndUI(titlePc, null, EMouseLockMode.DoNotLock,
                hideCursorDuringCapture: false, flushInput: true);
            titlePc.ShowMouseCursor = true;
        }
    }

    private void SaveNativeSlot(Pal4GameSession game, int slot)
    {
        _saveStore ??= new Pal4SaveStore();
        Pal4SaveSnapshot snapshot = game.CaptureSaveSnapshot();
        if (!_saveStore.Write(slot, snapshot))
        {
            _saveMenu?.SetElementText("menu_status", "写入存档失败，请查看日志。");
            return;
        }

        AddDiagnosticLog($"[save] slot {slot} {snapshot.Scene}/{snapshot.Block} progress={snapshot.Globals[0]}");
        _saveEntries.Clear();
        _saveEntries.AddRange(_saveStore.List());
        _saveOverwriteSlot = -1;
        RefreshNativeSaveMenu();
        _saveMenu?.SetElementText("menu_status", $"已保存到槽位 {slot}。");
    }

    private void SaveAutoSlot(Pal4GameSession game)
    {
        if (!game.CanSave) return;
        _saveStore ??= new Pal4SaveStore();
        Pal4SaveSnapshot snapshot = game.CaptureSaveSnapshot();
        if (!_saveStore.Write(Pal4SaveStore.AutoSlot, snapshot)) return;
        _autoSaveCooldown = 120f;
        AddDiagnosticLog(
            $"[save] auto slot 0 {snapshot.Scene}/{snapshot.Block} " +
            $"progress={(snapshot.Globals.Count > 0 ? snapshot.Globals[0] : 0)}");
    }

    private void LoadNativeSlot(int slot)
    {
        _pendingNativeLoadSlot = null;
        _saveStore ??= new Pal4SaveStore();
        Pal4SaveSnapshot? snapshot = _saveStore.Read(slot);
        if (snapshot == null)
        {
            if (_saveMenu != null) _saveMenu.SetElementText("menu_status", "读取存档失败。");
            else SetTitleError("读取存档失败，请重新选择存档。");
            return;
        }

        _saveReturnToGameMenu = false;
        CloseNativeSaveMenu();
        bool inGame = _game != null;
        if (inGame) ReleaseSession();
        try
        {
            if (!StartSessionCore(null, snapshot))
            {
                // The selected slot must survive the folder/permission UI;
                // retrying a null story point would otherwise start NewGame.
                _pendingNativeLoadSlot = slot;
                CloseSceneLoading();
                if (inGame) ShowTitleMenu();
                _titleMenu?.SetElementText("title_error", "等待游戏数据目录授权，完成后继续读取所选存档。");
                return;
            }
        }
        catch (Exception error)
        {
            ReleaseSession();
            if (inGame) ShowTitleMenu();
            _titleMenu?.SetElementText("title_error", "读档失败：" + error.Message);
            UnrealSharp.Log.UnrealLogger.LogError("Pal4", $"[pal4] load save {slot} failed: {error}");
            return;
        }

        _pendingStoryPoint = null;
        CloseStoryMenu();
        CloseLoadMenu(restoreTitle: false);
        _music?.Stop();
        RemoveTitleMenu();
        RestoreGameplayInput();
    }

    private Pal4SaveSlotInfo? FindSaveEntry(int slot)
    {
        foreach (Pal4SaveSlotInfo entry in _saveEntries)
        {
            if (entry.Slot == slot) return entry;
        }

        return null;
    }

    private static string FormatSavePlayTime(int seconds)
    {
        return $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}";
    }

    private bool TickMovie(Pal4GameSession game, float deltaTime, bool readSkipInput,
        bool skipFromTouch = false)
    {
        if (game.PendingMovie is not { } movie) return false;

        StopDialogVoice();
        game.IsDialogVoicePlaying = false;
        bool skip = readSkipInput && (skipFromTouch ||
            (UGameplayStatics.GetPlayerController(0) is { } controller &&
             (controller.WasInputKeyJustPressed(Keys.SpaceBar) ||
              controller.WasInputKeyJustPressed(Keys.Gamepad_FaceButton_Bottom))));
        if (_movies?.Tick(movie, skip, deltaTime) == true) return true;

        game.CompleteMovie();
        return false;
    }

    private string HandleTitleAction(string action)
    {
        if (action == "title_return")
        {
            ReturnToLauncherRequested = true;
            return "ok";
        }
        if (action == "title_story")
        {
            OpenStoryMenu();
            return "ok";
        }
        if (action != "title_new" || ReturnToLauncherRequested)
        {
            return "unknown-action";
        }

        _pendingNativeLoadSlot = null;
        try
        {
            if (!StartSession())
            {
                // Waiting for the mobile data permission: the session did not
                // start, so drop the pinned loading screen again.
                CloseSceneLoading();
                return "waiting";
            }
        }
        catch (Exception error)
        {
            ReleaseSession();
            _titleMenu?.SetElementText("title_error", error.Message);
            UnrealSharp.Log.UnrealLogger.LogError("Pal4", "[pal4] start failed: " + error);
            return "start-failed";
        }

        _music?.Stop();
        RemoveTitleMenu();
        RestoreGameplayInput();
        return "ok";
    }

    /// <summary>Maps the original MainWindow.xml button names and the fallback layout ids.</summary>
    private string HandleStartMenuAction(string action)
    {
        switch (action)
        {
            case "title_new":
            case "BtnNewGame":
                return HandleTitleAction("title_new");
            case "title_story":
                return HandleTitleAction("title_story");
            case "title_return":
            case "BtnExit":
                return HandleTitleAction("title_return");
            case "BtnLoadGame":
                return OpenNativeSaveMenu(returnToGameMenu: false) ? "ok" : "unavailable";
            case "BtnMovie":
            case "BtnInfomation":
            case "BtnAboutPal":
            case "BtnQuest":
            case "BtnPicture":
                _titleMenu?.SetElementText("title_error", "该功能尚未接入");
                return "unavailable";
            default:
                return "unknown-action";
        }
    }

    /// <summary>
    /// Opens the original "旧的回忆" load window (<c>layouts/loadWindow.xml</c>)
    /// over the title screen. Each save stores scene, block, story progress
    /// and player position, so the list doubles as a checkpoint browser.
    /// </summary>
    private string OpenSaveMenu()
    {
        try
        {
            return OpenSaveMenuCore();
        }
        catch (Exception error)
        {
            UnrealSharp.Log.UnrealLogger.LogError("Pal4", "[pal4] open save menu failed: " + error);
            _titleMenu?.SetElementText("title_error", "打开存档界面失败：" + error.Message);
            return "error";
        }
    }

    private string OpenSaveMenuCore()
    {
        if (_loadMenu != null) return "open";
        string? dataRoot = ResolveDataRoot();
        if (string.IsNullOrWhiteSpace(dataRoot))
        {
            _titleMenu?.SetElementText("title_error", "找不到游戏数据，无法读取存档。");
            return "no-data";
        }

        string saveDirectory = Pal4SaveFile.FindSaveDirectory(dataRoot);
        IReadOnlyList<Pal4SaveSlot> slots = Pal4SaveFile.Enumerate(dataRoot);
        if (slots.Count == 0)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning(
                "Pal4", $"[pal4] no saves under '{saveDirectory}' (data root '{dataRoot}')");
            _titleMenu?.SetElementText("title_error",
                $"没有找到存档：{saveDirectory}；请把原版 save/*.dat 和 *.png 放到这里。");
            return "no-saves";
        }

        UnrealSharp.Log.UnrealLogger.Log("Pal4",
            $"[pal4] load menu: {slots.Count} saves from '{saveDirectory}'");

        FVector2D viewport = UWidgetLayoutLibrary.ViewportSize;
        double viewportScale = Math.Max(0.001, UWidgetLayoutLibrary.ViewportScale);
        _loadMenu = Pal4LoadMenu.TryCreate(dataRoot, viewport.X / viewportScale, viewport.Y / viewportScale);
        if (_loadMenu == null)
        {
            _titleMenu?.SetElementText("title_error", "无法打开原版存档界面（ui.cpk 读取失败）。");
            return "no-ui";
        }

        // The original screen has its own full-frame border; keep the title
        // widget alive (only hidden) so closing the window needs no rebuild.
        if (_titleMenu != null) _titleMenu.Visibility = ESlateVisibility.Collapsed;
        return "ok";
    }

    private void TickLoadMenu()
    {
        if (_loadMenu is not { } menu) return;
        if (!menu.Widget.ConsumeClickedButton(out var clicked)) return;

        string action = clicked.ToString();
        if (string.Equals(action, "BtnClose", StringComparison.OrdinalIgnoreCase))
        {
            CloseLoadMenu(restoreTitle: true);
            return;
        }

        if (action.StartsWith("BtnLoad", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(action.AsSpan(7), out int page))
        {
            menu.ShowPage(page);
            return;
        }

        if (action.StartsWith("load_row_", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(action.AsSpan(9), out int row))
        {
            if (menu.SlotAtRow(row) is not { } slot) return;
            var point = new Pal4StoryPoint(
                $"save-{slot.Index}", $"{slot.Title} #{slot.Index + 1}",
                slot.Scene, slot.Block, slot.Progress,
                X: slot.Position.X, Y: slot.Position.Y, Z: slot.Position.Z);
            TryStartStoryPoint(point);
        }
    }

    private void CloseLoadMenu(bool restoreTitle)
    {
        if (_loadMenu == null) return;
        if (_loadMenu.Widget.IsValid())
        {
            URuntimeJsonWidgetLibrary.RemoveJsonWidget(_loadMenu.Widget);
        }

        _loadMenu.Dispose();
        _loadMenu = null;
        if (restoreTitle && _titleMenu != null)
        {
            _titleMenu.Visibility = ESlateVisibility.Visible;
        }
    }

    private static void RestoreGameplayInput()
    {
        if (UGameplayStatics.GetPlayerController(0) is not { } controller) return;

        // Desktop: keep the mouse cursor visible at all times. GameAndUI with
        // hideCursorDuringCapture=false avoids the GameOnly cursor flicker and
        // still delivers mouse deltas for the RMB camera.
        string platform = UGameplayStatics.PlatformName;
        if (platform is "Mac" or "Windows" or "Linux")
        {
            WidgetLibrary.SetInputModeGameAndUI(controller, null, EMouseLockMode.LockOnCapture,
                hideCursorDuringCapture: false, flushInput: true);
            controller.ShowMouseCursor = true;
            return;
        }

        controller.ShowMouseCursor = false;
        WidgetLibrary.SetInputMode_GameOnly(controller, flushInput: true);
    }

    private void RemoveTitleMenu()
    {
        if (_titleMenu != null)
        {
            URuntimeJsonWidgetLibrary.RemoveJsonWidget(_titleMenu);
            _titleMenu = null;
        }

        if (_startMenu != null)
        {
            _startMenu.Dispose();
            _startMenu = null;
        }

        DisposeMenuBackdrop();
    }

    private void OpenStoryMenu(bool withMazeExits = false)
    {
        if (_storyMenu != null) return;
        _storyEntries.Clear();
        if (withMazeExits && _game is { } session)
        {
            foreach (Pal4MazeExit exit in session.FindMazeExits())
            {
                _storyEntries.Add(($"迷宫出口 → {exit.Scene}/{exit.Block}", null, exit));
            }
        }

        foreach (Pal4StoryPoint point in Pal4StoryPoints.All)
        {
            _storyEntries.Add((point.Label, point, null));
        }

        try
        {
            _storyMenu = URuntimeJsonWidgetLibrary.CreateJsonWidgetFromFile(
                LayoutFolder + "Pal4StoryMenu.json", 110, true);
        }
        catch (Exception error)
        {
            UnrealSharp.Log.UnrealLogger.LogError("Pal4", "[pal4] cannot open story menu: " + error.Message);
            _titleMenu?.SetElementText("title_error", "无法打开剧情点列表：" + error.Message);
            return;
        }

        if (_storyMenu == null)
        {
            UnrealSharp.Log.UnrealLogger.LogError("Pal4", "[pal4] story menu widget was not created");
            _titleMenu?.SetElementText("title_error", "无法打开剧情点列表。");
            return;
        }

        _storyMenu.SetElementText("story_title", "选择剧情点");

        _storyPage = 0;
        RefreshStoryMenu();
    }

    private void RefreshStoryMenu()
    {
        if (_storyMenu is not { } menu) return;

        int total = _storyEntries.Count;
        int pages = Math.Max(1, (total + StoryRowsPerPage - 1) / StoryRowsPerPage);
        _storyPage = Math.Clamp(_storyPage, 0, pages - 1);
        for (int slot = 0; slot < StoryRowsPerPage; slot++)
        {
            int index = _storyPage * StoryRowsPerPage + slot;
            string row = "story_" + slot.ToString(System.Globalization.CultureInfo.InvariantCulture);
            bool visible = index < total;
            menu.SetElementVisible(row, visible);
            if (visible) menu.SetElementText(row, _storyEntries[index].Label);
        }

        menu.SetElementText("story_page", $"{_storyPage + 1}/{pages}");
        menu.SetElementVisible("story_prev", _storyPage > 0);
        menu.SetElementVisible("story_next", _storyPage + 1 < pages);
        menu.SetElementText("story_error", string.Empty);
    }

    private void TickStoryMenu()
    {
        if (_storyMenu is not { } menu) return;
        if (!menu.ConsumeClickedButton(out var clicked)) return;

        string action = clicked.ToString();
        switch (action)
        {
            case "story_close":
                CloseStoryMenu();
                // The interactive list switched the viewport to UI input mode;
                // back in-game, restore the gameplay mode/cursor policy.
                if (_game != null) RestoreGameplayInput();
                return;
            case "story_prev":
                _storyPage--;
                RefreshStoryMenu();
                return;
            case "story_next":
                _storyPage++;
                RefreshStoryMenu();
                return;
        }

        if (action.StartsWith("story_", StringComparison.Ordinal) &&
            int.TryParse(action.AsSpan(6), out int slot) && slot < StoryRowsPerPage)
        {
            int index = _storyPage * StoryRowsPerPage + slot;
            if (slot < 0 || index < 0 || index >= _storyEntries.Count) return;
            (string label, Pal4StoryPoint? point, Pal4MazeExit? exit) = _storyEntries[index];
            if (exit != null)
            {
                CloseStoryMenu();
                if (_game is { } session && session.UseMazeExit(exit))
                {
                    StopDialogVoice();
                    RestoreGameplayInput();
                }
                else
                {
                    UnrealSharp.Log.UnrealLogger.LogWarning(
                        "Pal4", $"[pal4] maze exit '{label}' could not start");
                }

                return;
            }

            if (point != null) TryStartStoryPoint(point);
        }
    }

    private void CloseStoryMenu()
    {
        if (_storyMenu == null) return;
        URuntimeJsonWidgetLibrary.RemoveJsonWidget(_storyMenu);
        _storyMenu = null;
    }

    private void TryStartStoryPoint(Pal4StoryPoint point)
    {
        _pendingNativeLoadSlot = null;
        // Called from the title screen (no session yet) or the in-game menu.
        // In-game the current session must go first; otherwise its player,
        // camera, world view and scene entities survive behind the checkpoint
        // and overlap the newly spawned ones.
        bool inGame = _game != null;
        if (inGame) ReleaseSession();

        try
        {
            if (!StartSessionCore(point))
            {
                // Waiting for the mobile data folder/permission. That flow is
                // serviced by the title-screen tick, so in-game we must return
                // to the title instead of leaving a dead list over no session.
                CloseSceneLoading();
                if (inGame)
                {
                    CloseStoryMenu();
                    ShowTitleMenu();
                    _titleMenu?.SetElementText("title_error", "请先完成游戏数据目录授权。");
                }
                else
                {
                    if (_loadMenu != null) _loadMenu.SetError("请先完成游戏数据目录授权。");
                    else _storyMenu?.SetElementText("story_error", "请先完成游戏数据目录授权。");
                }
                return;
            }
        }
        catch (Exception error)
        {
            ReleaseSession();
            if (inGame)
            {
                // The old session is already gone; fall back to the title
                // screen instead of leaving an empty world behind the list.
                CloseStoryMenu();
                ShowTitleMenu();
                _titleMenu?.SetElementText("title_error", $"剧情点 '{point.Id}' 启动失败：{error.Message}");
            }
            else
            {
                if (_loadMenu != null) _loadMenu.SetError(error.Message);
                else _storyMenu?.SetElementText("story_error", error.Message);
            }
            UnrealSharp.Log.UnrealLogger.LogError("Pal4", $"[pal4] story '{point.Id}' failed: {error}");
            return;
        }

        _pendingStoryPoint = null;
        CloseStoryMenu();
        CloseLoadMenu(restoreTitle: false);
        _music?.Stop();
        RemoveTitleMenu();
        RestoreGameplayInput();
    }

    private bool StartSession() => StartSessionCore(null);

    private bool StartSessionCore(Pal4StoryPoint? point, Pal4SaveSnapshot? restore = null)
    {
        string? resolved = ResolveDataRoot() ?? PromptForDataRoot();
        if (!HasGameData(resolved))
        {
            if (TryBeginMobileDataAccess())
            {
                _pendingStoryPoint = point;
                return false;
            }
            throw new FileNotFoundException(MissingDataMessage());
        }

        string dataRoot = resolved!;

        // Saves and story points enter a block directly. NewGame plays the
        // opening movies first, then giArenaLoad shows the first map's screen.
        _sceneLoading?.Dispose();
        _sceneLoading = point != null || restore != null ? Pal4LoadingScreen.TryCreate(dataRoot) : null;
        _loadingPinned = _sceneLoading != null;
        _loadingPinTime = 0f;
        _sceneLoading?.SetProgress(-1f);

        // The title menu is created before a data folder may have been chosen
        // (desktop folder picker / iOS grant), so its player can have no root.
        // Re-root it for this session; otherwise all BGM is silently skipped.
        _music?.Dispose();
        _music = new Pal4MusicPlayback(dataRoot);
        _sounds?.Dispose();
        _sounds = new Pal4SoundPlayback(dataRoot);
        _rewardNotice?.Dispose();
        _rewardNotice = new Pal4RewardNotice(dataRoot);
        ApplyAudioSettings(save: false);

        // Remember the folder the game actually started from so the next
        // launch does not need the environment variable.
        GameHostServices.DataPaths?.Set(GameId, PersistableGameRoot(dataRoot));

        string scriptCpk = Path.Combine(dataRoot, "script.cpk");
        string sceneCpk = Path.Combine(dataRoot, "scenedata.cpk");

        _library = new Pal4ScriptLibrary(scriptCpk);
        _sceneData = new Pal4SceneData(sceneCpk);
        var game = new Pal4GameSession(_library, dialogSeconds: 1.4f)
        {
            SceneData = _sceneData,
            DataRoot = dataRoot,
            WaitForMoviePlayback = true,
            WaitForArenaLoading = true,
        };
        game.Log += message =>
        {
            UnrealSharp.Log.UnrealLogger.Log("Pal4", message);
            AddDiagnosticLog(message);
        };
        _diagnosticLog.Clear();
        _diagnosticLogVersion++;
        AddDiagnosticLog(point == null
            ? "[session] new-game"
            : $"[session] {point.Id} -> {point.Scene}/{point.Block}");
        bool started;
        if (restore != null)
        {
            started = game.StartFromSaveSnapshot(restore);
        }
        else
        {
            started = point != null ? game.StartAtStoryPoint(point) : game.StartNewGame();
        }

        if (!started)
        {
            throw new InvalidOperationException(restore != null
                ? $"Cannot load save '{restore.Scene}/{restore.Block}'."
                : point != null
                    ? $"Cannot start story point '{point.Id}'."
                    : "Cannot start the PAL4 NewGame script.");
        }

        // Direct session starts (title story points / load-save) never pass
        // through giArenaLoad, so TickSceneLoading cannot fill the
        // "前往<map>" row. Seed it from the requested block here.
        string? initialScene = point?.Scene ?? restore?.Scene;
        string? initialBlock = point?.Block ?? restore?.Block;
        if (_sceneLoading != null && initialScene != null && initialBlock != null)
        {
            _sceneLoading.SetDestination(DescribeLoadingDestination(game, initialScene, initialBlock));
            _sceneLoading.SetTask("正在准备场景", $"{initialScene}/{initialBlock}");
        }

        string cachePath = Path.GetFullPath(Path.Combine(UProjectFileLibrary.SavedDirectory, "Movies", "PAL4"));
        _movies = new Pal4MoviePlayback(dataRoot, cachePath, LayoutFolder + "Pal4MovieLoading.json");
        _voiceDirectory = Path.Combine(dataRoot, "PALSound");
        string ui = Path.Combine(dataRoot, "ui.cpk");
        try
        {
            if (File.Exists(ui)) _portraits = new Pal4DialogPortraits(ui, LayoutFolder + "Pal4DialogPortraits.json");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or System.Xml.XmlException or FormatException)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal4", "[pal4] dialogue portraits unavailable: " + error.Message);
        }
        SpawnPlayer(dataRoot, game.PlayerModel(0));
        _sceneEntities = new Pal4SceneEntitiesView(dataRoot);
        _effects = new Pal4EffectView(dataRoot, this,
            (file, loop) => _sounds?.PlayEffect(file, loop) ?? 0,
            handle => _sounds?.StopEffect(handle));
        game.EffectPlayRequested += PlayEffect;
        game.ItemRewarded += _rewardNotice.Show;
        game.EffectStopRequested += StopEffect;
        SpawnCamera();
        CreateDialogWidget();
        _promptScreen = new Pal4PromptScreen();
        CreateStoryHud();
        CreateCompass();
        _game = game;
        game.RecordWalkTiming = _tickProfile.Enabled ? _tickProfile.End : null;
        _automationController = new Pal4AutomationController(game);
        _pendingStoryPoint = null;
        _pendingSaveSnapshot = restore;
        _pendingSaveApplyTime = restore != null ? 120f : 0f;
        _autoSaveWaitForWalk = false;
        _autoSaveCooldown = restore != null ? 120f : 0f;
        return true;
    }

    private void ReleaseSession()
    {
        _sceneLoading?.Dispose();
        _sceneLoading = null;
        if (_diagnostics != null)
        {
            URuntimeJsonWidgetLibrary.RemoveJsonWidget(_diagnostics);
            _diagnostics = null;
        }
        _diagnosticsVisible = false;
        _diagnosticsTimer = 0f;
        CloseNativeSaveMenu();
        _worldMap?.Dispose();
        _worldMap = null;
        _worldMapCursorShown = false;
        _saveReturnToGameMenu = false;
        _saveOverwriteSlot = -1;
        _pendingSaveSnapshot = null;
        _pendingNativeLoadSlot = null;
        _pendingSaveApplyTime = 0f;
        _autoSaveWaitForWalk = false;
        _autoSaveCooldown = 0f;
        _nightMode = false;
        _cgEffect = -1;
        _cgEffectRevision = -1;
        _worldAssets?.Dispose();
        _worldAssets = null;
        _worldLoadActive = false;
        _loadingPinned = false;
        _loadingPinTime = 0f;
        _worldLoadClock.Reset();
        _jumpHint?.Dispose();
        _jumpHint = null;
        _jumpSpot = false;
        _jumpHeld = false;
        _jumpCharge = 0f;
        RemoveGameMenu();
        if (_interactionHint != null) URuntimeJsonWidgetLibrary.RemoveJsonWidget(_interactionHint);
        _interactionHint = null;
        StopDialogVoice();
        _promptScreen?.Dispose();
        _promptScreen = null;
        _voiceDirectory = null;
        _game = null;
        _automationController = null;
        _movies?.Dispose();
        _movies = null;
        // One-shots queued by the ending/cutscene must not leak into the title.
        _sounds?.Dispose();
        _sounds = null;
        _rewardNotice?.Dispose();
        _rewardNotice = null;
        _portraits?.Dispose();
        _portraits = null;
        _sceneEntities?.Dispose();
        _sceneEntities = null;
        _effects?.Dispose();
        _effects = null;
        _pendingEffects.Clear();
        _sceneData?.Dispose();
        _sceneData = null;
        _library?.Dispose();
        _library = null;

        if (_dialogWidget != null)
        {
            URuntimeJsonWidgetLibrary.RemoveJsonWidget(_dialogWidget);
            _dialogWidget = null;
        }

        if (_storyHud != null)
        {
            URuntimeJsonWidgetLibrary.RemoveJsonWidget(_storyHud);
            _storyHud = null;
        }
        _shownStoryTitle = null;
        _compass?.Dispose();
        _compass = null;
        _poetryScreen?.Dispose();
        _poetryScreen = null;
        _poetryRevision = -1;
        _poetryAlpha = 0f;

        if (_camera is { } camera && camera.IsValid())
        {
            camera.DestroyActor();
        }

        _playerView?.Dispose();
        _playerView = null;
        _pendingPlayerGarb?.Dispose();
        _pendingPlayerGarb = null;
        _failedPlayerGarb = null;
        _playerArchive = null;
        if (_player is { } player && player.IsValid())
        {
            player.DestroyActor();
        }

        _camera = null;
        _cameraLens = null;
        _player = null;
        _worldView?.Dispose();
        _worldView = null;
        _shownWorld = null;
        _shownPopulation = null;
        _cameraBlock = default;
        _freeCameraYaw = null;
        _shownDialogCount = 0;
    }

    private const string GameId = "pal4";
    private const string StorageKey = "PAL4";
    private const string DataPathEnvironmentVariable = "PAL4_DATA_PATH";
    private const int StoryRowsPerPage = 8;

    private static string? MobileGameRoot(string platform) => platform switch
    {
        "Android" => "/sdcard/Download/PAL4",
        "IOS" => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PAL4"),
        _ => null,
    };

    private static string ToDataRoot(string gameRoot)
    {
        string trimmed = Path.TrimEndingDirectorySeparator(gameRoot);
        return string.Equals(Path.GetFileName(trimmed), "gamedata", StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : Path.Combine(trimmed, "gamedata");
    }

    private static string PersistableGameRoot(string dataRoot) =>
        string.Equals(Path.GetFileName(dataRoot), "gamedata", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(dataRoot) ?? dataRoot
            : dataRoot;

    private static bool HasGameData(string? dataRoot) =>
        !string.IsNullOrWhiteSpace(dataRoot) &&
        File.Exists(Path.Combine(dataRoot, "script.cpk")) &&
        File.Exists(Path.Combine(dataRoot, "scenedata.cpk"));

    /// <summary>
    /// A valid environment override or saved directory takes precedence over discovery.
    /// </summary>
    private static string? ResolveDataRoot()
    {
        string? environment = Environment.GetEnvironmentVariable(DataPathEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(environment))
        {
            string candidate = ToDataRoot(environment.Trim());
            if (HasGameData(candidate)) return candidate;
        }

        if (GameHostServices.DataPaths?.Get(GameId) is { } saved)
        {
            string candidate = ToDataRoot(saved.Trim());
            if (HasGameData(candidate)) return candidate;
        }

        string platform = UGameplayStatics.PlatformName;
        if (platform == "IOS")
        {
            string granted = UProjectStorageLibrary.ResolveAuthorizedFolder(StorageKey);
            if (!string.IsNullOrEmpty(granted))
            {
                string candidate = ToDataRoot(granted);
                if (HasGameData(candidate)) return candidate;
            }
        }

        if (platform is "Windows" or "Mac")
        {
            string? install = SteamGameInstallations.Find(GameId, root => HasGameData(ToDataRoot(root)));
            return install == null ? null : ToDataRoot(install);
        }

        string? fallback = MobileGameRoot(platform);
        return fallback != null && HasGameData(ToDataRoot(fallback)) ? ToDataRoot(fallback) : null;
    }

    /// <summary>PAL3-style desktop fallback when no configured folder holds the data.</summary>
    private static string? PromptForDataRoot()
    {
        if (!UProjectStorageLibrary.SupportsDesktopFolderSelection()) return null;

        string initial = GameHostServices.DataPaths?.Get(GameId)
            ?? Environment.GetEnvironmentVariable(DataPathEnvironmentVariable)
            ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        initial = Path.TrimEndingDirectorySeparator(initial);
        if (!Directory.Exists(initial)) initial = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        string selected = UProjectStorageLibrary.SelectDesktopFolder(
            "请选择包含原版仙剑四数据的游戏目录（内有 gamedata）", initial);
        if (string.IsNullOrEmpty(selected)) return null;

        string dataRoot = ToDataRoot(selected);
        if (!HasGameData(dataRoot))
        {
            throw new FileNotFoundException("所选文件夹中没有 gamedata/script.cpk，请选择原版游戏目录。");
        }

        return dataRoot;
    }

    /// <summary>iOS document picker / Android shared-storage grant for the title screen.</summary>
    private bool TryBeginMobileDataAccess()
    {
        string platform = UGameplayStatics.PlatformName;
        if (platform == "IOS")
        {
            if (_awaitingFolderGrant) return true;
            _awaitingFolderGrant = true;
            _titleMenu?.SetElementText("title_error", "请选择包含原版仙剑四数据的 gamedata 文件夹。");
            UProjectStorageLibrary.RequestFolderSelection(StorageKey, "script.cpk");
            return true;
        }

        if (platform == "Android" && !UProjectStorageLibrary.HasSharedStorageAccess())
        {
            if (!_awaitingStoragePermission)
            {
                _awaitingStoragePermission = true;
                _untilPermissionCheck = 0.5f;
                UProjectStorageLibrary.RequestSharedStorageAccess();
            }

            _titleMenu?.SetElementText("title_error", "读取 Download/PAL4 需要文件访问权限，请在系统设置中授权。");
            return true;
        }

        return false;
    }

    private void PollMobileDataAccess(float deltaTime)
    {
        // Title-screen auto-request: once "All files access" is granted,
        // rebuild the menu so the original ui.cpk screen replaces the
        // fallback without restarting the app.
        if (_waitingTitleStorageAccess)
        {
            if (UProjectStorageLibrary.HasSharedStorageAccess())
            {
                _waitingTitleStorageAccess = false;
                _titleStorageAccessRequested = false;
                RemoveTitleMenu();
                ShowTitleMenu();
            }

            return;
        }

        if (_awaitingFolderGrant)
        {
            switch (UProjectStorageLibrary.ConsumePal3FolderSelectionResult())
            {
                case EPal3FolderSelectionResult.Selected:
                    _awaitingFolderGrant = false;
                    RetryPendingStart();
                    return;
                case EPal3FolderSelectionResult.MissingData:
                    _awaitingFolderGrant = false;
                    SetTitleError("所选文件夹中没有 script.cpk，请选择 gamedata 文件夹。");
                    break;
                case EPal3FolderSelectionResult.Unavailable:
                    _awaitingFolderGrant = false;
                    SetTitleError("无法访问所选文件夹，请重新选择。");
                    break;
                case EPal3FolderSelectionResult.Cancelled:
                    _awaitingFolderGrant = false;
                    SetTitleError("未选择数据目录。");
                    break;
            }
        }

        if (!_awaitingStoragePermission) return;
        _untilPermissionCheck -= deltaTime;
        if (_untilPermissionCheck > 0f) return;
        _untilPermissionCheck = 0.5f;
        if (!UProjectStorageLibrary.HasSharedStorageAccess()) return;
        _awaitingStoragePermission = false;
        RetryPendingStart();
    }

    private void RetryPendingStart()
    {
        if (_pendingNativeLoadSlot is { } slot)
        {
            LoadNativeSlot(slot);
            return;
        }
        Pal4StoryPoint? point = _pendingStoryPoint;
        _pendingStoryPoint = null;
        if (point != null)
        {
            TryStartStoryPoint(point);
            return;
        }

        HandleTitleAction("title_new");
    }

    private void SetTitleError(string message)
    {
        if (_pendingStoryPoint != null && _storyMenu != null)
        {
            _storyMenu.SetElementText("story_error", message);
        }
        else
        {
            _titleMenu?.SetElementText("title_error", message);
        }
    }

    private static string MissingDataMessage() => UGameplayStatics.PlatformName switch
    {
        "Android" => "未找到 /sdcard/Download/PAL4/gamedata/script.cpk。请放入原版数据后重试。",
        "IOS" => "找不到游戏数据。请选择包含 script.cpk 的 gamedata 文件夹。",
        _ => "找不到游戏数据。请选择原版仙剑四游戏目录，或设置 PAL4_DATA_PATH；" +
             "选择结果会保存到 Saved/GameHost/GamePaths.ini。",
    };

    private void SpawnPlayer(string dataRoot, string model)
    {
        _player = UObject.SpawnActor(
            actorType: new TSubclassOf<AActor>(typeof(AActor)),
            spawnTransform: default,
            spawnMethod: ESpawnActorCollisionHandlingMethod.AlwaysSpawn)
            ?? throw new InvalidOperationException("Cannot spawn PAL4 player actor.");

        try
        {
            _playerArchive = Path.Combine(dataRoot, "PALActor.cpk");
            _playerView = new Pal4PlayerView(_player, _playerArchive, model);
            return;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException)
        {
            UnrealSharp.Log.UnrealLogger.LogError("Pal4", $"[pal4] player model unavailable: {error.Message}");
        }

        CreateFallbackPlayerMesh();
    }

    private void UpdatePlayerGarb(Pal4GameSession game)
    {
        if (_player == null || _playerArchive == null || _playerView == null) return;
        string model = game.PlayerModel(0);
        if (_pendingPlayerGarb != null && _pendingPlayerGarb.ActorId != model)
        {
            _pendingPlayerGarb.Dispose();
            _pendingPlayerGarb = null;
        }
        if (_playerView.ActorId == model || _failedPlayerGarb == model) return;
        try
        {
            _pendingPlayerGarb ??= new Pal4PlayerView(_player, _playerArchive, model);
            if (!_pendingPlayerGarb.TryFinishLoading()) return;
            _playerView.Dispose();
            _playerView = _pendingPlayerGarb;
            _pendingPlayerGarb = null;
            _failedPlayerGarb = null;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException)
        {
            _pendingPlayerGarb?.Dispose();
            _pendingPlayerGarb = null;
            _failedPlayerGarb = model;
            UnrealSharp.Log.UnrealLogger.LogError("Pal4", $"[pal4] player garb {model} unavailable: {error.Message}");
        }
    }

    private bool TryFinishPlayerLoading()
    {
        if (_playerView == null) return true;
        try { return _playerView.TryFinishLoading(); }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException)
        {
            UnrealSharp.Log.UnrealLogger.LogError("Pal4", $"[pal4] player model unavailable: {error.Message}");
            _playerView.Dispose();
            _playerView = null;
            CreateFallbackPlayerMesh();
            return true;
        }
    }

    private void CreateFallbackPlayerMesh()
    {
        UStaticMeshComponent mesh =
            _player!.AddComponentByClass<UStaticMeshComponent>(false, new FTransform());
        mesh.SetStaticMesh(UObject.StaticLoadObject<UStaticMesh>("/Engine/BasicShapes/Cylinder.Cylinder"));
        mesh.RelativeScale3D = new FVector(0.6f, 0.6f, 1.8f);
        mesh.RelativeLocation = new FVector(0, 0, 90);
    }

    private void SpawnCamera()
    {
        _camera = UObject.SpawnActor(
            actorType: new TSubclassOf<AActor>(typeof(AActor)),
            spawnTransform: default,
            spawnMethod: ESpawnActorCollisionHandlingMethod.AlwaysSpawn)
            ?? throw new InvalidOperationException("Cannot spawn PAL4 camera actor.");

        _cameraLens = _camera.AddComponentByClass<UCameraComponent>(false, new FTransform());
        _cameraLens.OverrideAspectRatioAxisConstraint = true;
        _cameraLens.AspectRatioAxisConstraint = EAspectRatioAxisConstraint.AspectRatio_MaintainXFOV;
        _cameraLens.FieldOfView = GetCameraFieldOfView();
        ConfigureCameraLens(_cameraLens);
        _cgEffect = -1;
        _cgEffectRevision = -1;
        ApplyDisplayGrade();
        UGameplayStatics.GetPlayerController(0)?.SetViewTargetWithBlend(_camera, 0f);
    }

    /// <summary>PAL4's neutral display transform: manual 0 EV, no tone curve, no vignette.</summary>
    private static void ConfigureCameraLens(UCameraComponent lens)
    {
        FPostProcessSettings display = lens.PostProcessSettings;
        display.Override_ToneCurveAmount = true;
        display.ToneCurveAmount = 0;
        display.Override_ExpandGamut = true;
        display.ExpandGamut = 0;
        display.Override_BlueCorrection = true;
        display.BlueCorrection = 0;
        display.Override_AutoExposureMethod = true;
        display.MeteringMode = EAutoExposureMethod.AEM_Manual;
        display.Override_AutoExposureApplyPhysicalCameraExposure = true;
        display.ApplyPhysicalCameraExposure = false;
        display.Override_AutoExposureBias = true;
        display.ExposureCompensation = 0;
        display.Override_LocalExposureHighlightContrastScale = true;
        display.HighlightContrast = 1;
        display.Override_LocalExposureShadowContrastScale = true;
        display.ShadowContrast = 1;
        display.Override_VignetteIntensity = true;
        display.VignetteIntensity = 0;
        lens.PostProcessSettings = display;
        lens.PostProcessBlendWeight = 1;
    }

    private void CreateDialogWidget()
    {
        _dialogWidget = URuntimeJsonWidgetLibrary.CreateJsonWidgetFromFile(
            LayoutFolder + "Pal4Dialog.json", 80, false);
        if (_dialogWidget == null)
        {
            UnrealSharp.Log.UnrealLogger.LogError("Pal4", "[pal4] dialog layout failed to load");
            return;
        }

        _dialogWidget.Visibility = ESlateVisibility.Collapsed;
        _dialogWidget.SetElementVisible("hint_right", false);
    }

    private void UpdatePlayerAndCamera(Pal4GameSession game, float deltaTime)
    {
        if (_player == null || _camera == null)
        {
            return;
        }

        var position = game.PlayerPosition;
        if (game.TryGetPlayerPose(0, out Pal4CharacterPose tianhe))
        {
            _player.SetActorLocation(Pal4WorldView.ToUnreal(tianhe.Position.X, tianhe.Position.Y, tianhe.Position.Z));
            _player.SetActorRotation(new FRotator(0, Pal4WorldView.ToUnrealYaw(tianhe.Angle), 0));
            _player.ActorHiddenInGame = !tianhe.Visible;
        }
        else _player.ActorHiddenInGame = true;

        var block = (game.Scene, game.Block);
        if (_cameraBlock != block || !game.CanWalk)
        {
            _cameraBlock = block;
            _freeCameraYaw = null;
            _followDistance.Reset();
        }

        if ((game.DebugCameraPose ?? game.ScriptCameraPose) is { } scripted)
        {
            ApplyCamera(scripted);
            // Returning from a scripted shot re-initializes the follow
            // distance instead of easing from a completely different pose.
            _followDistance.Reset();
            return;
        }

        Vector2 forward = CameraForward(_freeCameraYaw ?? game.PlayerAngle);
        bool closeFollow = game.CameraMode == 2;
        bool outdoors = _worldView?.HasSky == true;
        float distance = closeFollow ? 110f : outdoors ? 350f : 190f;
        float height = closeFollow ? 110f : outdoors ? 205f : 152f;
        Vector3 focus = position + new Vector3(0, 54f, 0);
        var desiredEye = position + new Vector3(-forward.X * distance, height, -forward.Y * distance);
        Vector3 eye = desiredEye;
        if (_sceneData is { } sceneData && game.Scene is { } scene && game.Block is { } sceneBlock)
        {
            long collisionStart = _tickProfile.Begin();
            using (_tickProfile.Trace("PAL4.Camera.Collision"))
            {
                eye = sceneData.ConstrainCamera(scene, sceneBlock, focus, desiredEye);
            }
            _tickProfile.End("cameraCollision", collisionStart);
        }

        // The collision probe can shorten the boom abruptly. Ease both
        // directions (retract faster than extend) and hold the retracted
        // length briefly so a wall edge cannot pump the camera. The floor
        // keeps the boom off the character's body in tight corners.
        Vector3 desiredOffset = desiredEye - focus;
        Vector3 constrainedOffset = eye - focus;
        float targetDistance = constrainedOffset.Length();
        float minimumDistance = closeFollow ? 120f : 150f;
        _followDistance.Tick(targetDistance, deltaTime, minimumDistance);

        if (desiredOffset.LengthSquared() > 1e-6f)
        {
            eye = focus + Vector3.Normalize(desiredOffset) * _followDistance.Distance;
        }

        var follow = new Pal4CameraPose(eye, focus, 0);
        game.FollowCameraPose = follow;
        ApplyCamera(follow);
    }

    private void ApplyCamera(Pal4CameraPose pose)
    {
        if (_camera == null) return;
        Vector3 look = pose.Target - pose.Eye;
        FVector eye = Pal4WorldView.ToUnreal(pose.Eye.X, pose.Eye.Y, pose.Eye.Z);
        _camera.SetActorLocation(eye);
        var rotation = new FRotator(Pal4WorldView.ToUnreal(look.X, look.Y, look.Z)) { Roll = -pose.Roll };
        _camera.SetActorRotation(rotation);
        float fieldOfView = GetCameraFieldOfView();
        if (_cameraLens != null && Math.Abs(_cameraLens.FieldOfView - fieldOfView) >= 0.01f)
        {
            _cameraLens.FieldOfView = fieldOfView;
        }
    }

    private static float GetCameraFieldOfView()
    {
        FVector2D viewport = UWidgetLayoutLibrary.ViewportSize;
        double aspect = viewport.X > 0 && viewport.Y > 0 ? viewport.X / viewport.Y : 4d / 3;
        if (aspect > 1) return (float)Math.Min(170, RenderWareReferenceFieldOfView * 0.75 * aspect);

        // The reference uses a vertical field of view for portrait viewports.
        double halfVertical = RenderWareReferenceFieldOfView * Math.PI / 360;
        return (float)(2 * Math.Atan(Math.Tan(halfVertical) * aspect) * 180 / Math.PI);
    }

    /// <summary>
    /// Charge-and-release jump next to a low obstacle, matching the original
    /// hold-Space bar. Touch uses a fixed strong charge on the 跳跃 button.
    /// </summary>
    private void UpdateJump(Pal4GameSession game, APlayerController? controller, string touchClick,
        float deltaTime)
    {
        _jumpProbeTimer -= deltaTime;
        if (_jumpProbeTimer <= 0f)
        {
            _jumpProbeTimer = 0.12f;
            if (game.CanWalk)
            {
                long probeStart = _tickProfile.Begin();
                using (_tickProfile.Trace("PAL4.Jump.Probe"))
                {
                    _jumpSpot = game.FindJumpSpot(out _);
                }
                _tickProfile.End("jumpProbe", probeStart);
            }
            else
            {
                _jumpSpot = false;
            }
        }

        bool canJump = _jumpSpot && game.CanWalk;
        bool charging = false;
        if (controller != null && canJump)
        {
            bool held = controller.IsInputKeyDown(Keys.SpaceBar);
            if (held)
            {
                _jumpHeld = true;
                _jumpCharge = Math.Min(1f, _jumpCharge + deltaTime / 1.2f);
                charging = true;
            }
            else if (_jumpHeld)
            {
                _jumpHeld = false;
                game.TryJump(Math.Max(0.35f, _jumpCharge));
                _jumpCharge = 0f;
            }
        }
        else
        {
            _jumpHeld = false;
            _jumpCharge = 0f;
        }

        if (touchClick == Pal4TouchButtons.Jump && canJump)
        {
            game.TryJump(1f);
        }

        _jumpHint ??= Pal4JumpHint.TryCreate(ResolveDataRoot());
        _jumpHint?.SetArrow(canJump);
        _jumpHint?.SetBar(charging, _jumpCharge);
        if (canJump && controller != null)
        {
            Vector3 player = game.PlayerPosition;
            if (UWidgetLayoutLibrary.ProjectWorldLocationToWidgetPosition(controller,
                    Pal4WorldView.ToUnreal(player.X, player.Y + 75f, player.Z),
                    out FVector2D screen, false))
            {
                _jumpHint?.SetArrowScreenPosition(screen);
            }
        }
        _jumpHint?.Tick(deltaTime);
    }

    private float ReadMovement(Pal4GameSession game, float deltaTime, (Vector2 Movement, float CameraX) touch)
    {
        if (!game.CanWalk || UGameplayStatics.GetPlayerController(0) is not { } controller)
        {
            return 0f;
        }

        // Keyboard Q/R and the touch stick have different comfortable
        // speeds: the mouse is 2.0 deg/px (doubled after play-testing), Q/R
        // is deliberately slower so fine keyboard turns do not overshoot,
        // and the analog stick keeps the faster rate. PAL4_MOUSE_SENSITIVITY
        // overrides the mouse value for tuning without a rebuild.
        const float keyboardTurnSpeed = 120f;
        const float touchTurnSpeed = 200f;
        float mouseTurnDegreesPerPixel = MouseSensitivity;
        // The stick's +X is screen-right. Positive yaw turns the view left in
        // this mapping (the mouse needs -mouseX for the same reason), so the
        // camera stick axis is mirrored before it feeds the yaw.
        float touchTurn = Math.Clamp(
            MathF.Abs(touch.CameraX) < 0.2f ? 0f : -touch.CameraX, -1f, 1f);
        float keyboardTurn =
            (controller.IsInputKeyDown(Keys.Q) ? 1f : 0f) -
            (controller.IsInputKeyDown(Keys.R) ? 1f : 0f);

        // Hold the right mouse button and drag to turn the follow camera.
        // The camera yaw is opposite to the raw mouse X axis in this
        // coordinate mapping: dragging right must turn the camera right.
        float mouseTurn = 0f;
        if (controller.IsInputKeyDown(Keys.RightMouseButton))
        {
            controller.GetInputMouseDelta(out float mouseX, out _);
            mouseTurn = -mouseX * mouseTurnDegreesPerPixel;
        }

        float yaw = MathF.IEEERemainder(
            (_freeCameraYaw ?? game.PlayerAngle)
            + keyboardTurn * keyboardTurnSpeed * deltaTime
            + touchTurn * touchTurnSpeed * deltaTime
            + mouseTurn, 360f);
        _freeCameraYaw = yaw;

        float lateral = (controller.IsInputKeyDown(Keys.D) ? 1f : 0f) -
                        (controller.IsInputKeyDown(Keys.A) ? 1f : 0f) + touch.Movement.X;
        float longitudinal = (controller.IsInputKeyDown(Keys.W) ? 1f : 0f) -
                             (controller.IsInputKeyDown(Keys.S) ? 1f : 0f) + touch.Movement.Y;
        Vector2 forward = CameraForward(yaw);
        Vector2 right = new(-forward.Y, forward.X);
        Vector2 direction = longitudinal * forward + lateral * right;

        // Analog sticks keep their magnitude; keyboard input and combined
        // keyboard+touch never exceed full speed.
        float magnitude = direction.Length();
        if (magnitude > 1f) direction /= magnitude;
        // Manual movement uses the original PAL4 run speed (+50% after
        // play-testing); the player view therefore plays C03 instead of the
        // much slower C02 walk cycle.
        const float runSpeed = 225f;
        if (magnitude <= 1e-4f) return 0f;
        long walkStart = _tickProfile.Begin();
        bool moved;
        using (_tickProfile.Trace("PAL4.Movement.TryWalkPlayer"))
        {
            moved = game.TryWalkPlayer(direction * (runSpeed * deltaTime));
        }
        _tickProfile.End("walk", walkStart);
        return moved ? Math.Min(magnitude, 1f) : 0f;
    }

    private static Vector2 CameraForward(float yaw)
    {
        float radians = yaw * MathF.PI / 180f;
        return new Vector2(MathF.Sin(radians), MathF.Cos(radians));
    }

    private void UpdateInteractionHint(Pal4GameSession game)
    {
        if (UGameplayStatics.GetPlayerController(0) is not { } controller)
        {
            HideInteractionHint();
            return;
        }

        FVector position;
        string prompt;
        // Keep the hint and E-button in the same priority order as
        // Pal4GameSession.TryInteract: an NPC first, then a nearby GOB.
        if (game.GetNpcInteractionTarget() is { } npc && game.TryGetNpcPose(npc.Name, out var npcPose))
        {
            const float defaultHeadHeight = 74f;
            const float hintClearance = 8f;
            float headHeight = _sceneEntities?.GetNpcHeadAnchorHeight(npc.Name) ?? defaultHeadHeight;
            Vector3 anchor = npcPose.Position + Vector3.UnitY * (headHeight + hintClearance);
            position = Pal4WorldView.ToUnreal(anchor.X, anchor.Y, anchor.Z);
            prompt = Pal4TouchStick.IsSupported ? "对话" : "E  对话";
        }
        else if (game.GetInteractionTarget() is { } target)
        {
            position = _sceneEntities != null && _sceneEntities.TryGetPropHintPosition(target.Name, out FVector aboveProp)
                ? aboveProp
                : Pal4WorldView.ToUnreal(target.Position.X, target.Position.Y + 38f, target.Position.Z);
            prompt = Pal4TouchStick.IsSupported ? "交互" : "E  交互";
        }
        else if (_jumpSpot && game.CanWalk)
        {
            Vector3 player = game.PlayerPosition;
            // Above the yellow arrow (which sits at +90), so both stay readable.
            position = Pal4WorldView.ToUnreal(player.X, player.Y + 140f, player.Z);
            prompt = Pal4TouchStick.IsSupported ? "跳跃" : "E  跳跃";
        }
        else
        {
            HideInteractionHint();
            return;
        }

        if (!UWidgetLayoutLibrary.ProjectWorldLocationToWidgetPosition(controller, position, out var screen, false))
        {
            HideInteractionHint();
            return;
        }

        if (_interactionHint == null)
        {
            _interactionHint = URuntimeJsonWidgetLibrary.CreateJsonWidgetFromFile(
                "Script/Pal3.Frontend/Layouts/Pal3InteractionHint.json", 55, false);
            // A fresh widget starts with the layout's default prompt.
            _interactionPrompt = string.Empty;
        }
        if (_interactionHint == null) return;
        if (_interactionPrompt != prompt)
        {
            _interactionHint.SetElementText("prompt", prompt);
            _interactionPrompt = prompt;
        }
        _interactionHint.SetElementRenderTranslation("target", screen);
        _interactionHint.Visibility = ESlateVisibility.HitTestInvisible;
    }

    private void HideInteractionHint()
    {
        if (_interactionHint != null) _interactionHint.Visibility = ESlateVisibility.Collapsed;
    }

    private bool UpdateWorld(Pal4GameSession game)
    {
        if (game.Scene is not { } scene || game.Block is not { } block ||
            (_shownWorld == (scene, block) && ReferenceEquals(_shownPopulation, game.Population)))
        {
            return false;
        }

        _shownWorld = (scene, block);
        _shownPopulation = game.Population;
        _worldView?.Clear();
        _worldAssets?.Dispose();
        _worldAssets = null;
        EnsureLoadingScreen();
        _sceneLoading?.SetProgress(0f);
        _sceneEntities?.BeginScene(game);
        _effects?.BeginScene(game);
        foreach (var pending in _pendingEffects)
            if (ReferenceEquals(pending.Population, game.Population)) _effects?.Play(pending.Effect);
        _pendingEffects.Clear();
        _worldLoadActive = true;
        _loadingPinned = false;
        _loadingPinTime = 0f;
        try
        {
            _worldAssets = _sceneData?.OpenWorld(scene, block);
            if (_worldAssets != null)
            {
                _worldView ??= new Pal4WorldView(this);
                // BuildSections runs here; the per-section texture decode and
                // mesh upload are applied a few steps per frame by
                // StepWorldLoading so a big block never blocks one frame.
                _worldView.BeginUpload(_worldAssets);
            }
        }
        catch (Exception error) when (error is InvalidDataException or IOException)
        {
            _worldAssets?.Dispose();
            _worldAssets = null;
            _worldView?.Clear();
            UnrealSharp.Log.UnrealLogger.LogError("Pal4", $"Cannot show BSP for {scene}/{block}: {error.Message}");
        }
        return true;
    }

    /// <summary>
    /// Applies the block's linear fog from <c>&lt;block&gt;_fog</c> to an
    /// exponential height fog actor with zero height falloff (distance fog).
    /// </summary>
    private void ApplySceneFog(Pal4FogSettings fog)
    {
        if (_sceneFog == null)
        {
            if (!fog.Enabled) return;
            _sceneFog = UObject.SpawnActor(
                actorType: new TSubclassOf<AExponentialHeightFog>(typeof(AExponentialHeightFog)),
                spawnTransform: default,
                spawnMethod: ESpawnActorCollisionHandlingMethod.AlwaysSpawn);
            if (_sceneFog == null) return;
        }

        UExponentialHeightFogComponent? component = _sceneFog.Component;
        if (component == null) return;
        if (!fog.Enabled)
        {
            component.FogDensity = 0f;
            return;
        }

        component.FogHeightFalloff = 0f;
        component.StartDistance = fog.Start;
        // PAL4 mode 3 is D3D9 linear fog: visibility is 1 until Start and
        // linearly reaches the fog colour at End. Feeding the stored
        // exponential density straight into UE height fog made near geometry
        // (save points, river banks) hazy; approximate the linear ramp with
        // an exponential density derived from the Start..End span instead.
        float density = fog.Density;
        if (fog.Mode == 3 && fog.End > fog.Start)
        {
            density = 1.2f / (fog.End - fog.Start);
        }
        component.FogDensity = Math.Max(0.00001f, density);
        component.FogInscatteringColor = new FLinearColor(
            MathF.Pow(fog.R, 2.2f), MathF.Pow(fog.G, 2.2f), MathF.Pow(fog.B, 2.2f), 1f);
        UnrealSharp.Log.UnrealLogger.Log("Pal4",
            $"[pal4] fog mode={fog.Mode} rgb=({fog.R:0.00},{fog.G:0.00},{fog.B:0.00}) " +
            $"start={fog.Start:0} end={fog.End:0} density={density:0.#####}");
    }

    private void CreateStoryHud()
    {
        try
        {
            _storyHud = URuntimeJsonWidgetLibrary.CreateJsonWidgetFromFile(
                LayoutFolder + "Pal4StoryHud.json", 85, false);
        }
        catch (Exception error)
        {
            _storyHud = null;
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal4",
                "[pal4] story progress layout failed: " + error.Message);
        }

        _shownStoryTitle = null;
    }

    private void UpdateStoryProgress(Pal4GameSession game)
    {
        if (_storyHud == null) return;

        // The menu backdrop covers the whole screen and sits above the HUD;
        // collapse the HUD while a menu/panel is open instead of dimming it.
        bool menuOpen = _gameMenu != null || _saveMenu != null || _storyMenu != null ||
                        _loadMenu != null || _diagnosticsVisible;
        ESlateVisibility visibility = menuOpen
            ? ESlateVisibility.Collapsed
            : ESlateVisibility.HitTestInvisible;
        if (_storyHud.Visibility != visibility) _storyHud.Visibility = visibility;

        uint progress = game.GetSharedGlobal(0);
        string story = Pal4StoryProgress.Describe(progress, game.Scene, game.Block);
        if (string.Equals(story, _shownStoryTitle, StringComparison.Ordinal)) return;
        _shownStoryTitle = story;
        _storyHud.SetElementText("story_progress", story.Length > 0 ? "剧情 · " + story : string.Empty);
    }

    private void CreateCompass()
    {
        try
        {
            _compass = new Pal4Compass(LayoutFolder + "Pal4Compass.json");
        }
        catch (Exception error)
        {
            _compass = null;
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal4",
                "[pal4] compass layout failed: " + error.Message);
        }
    }

    private void UpdateCompass(Pal4GameSession game)
    {
        if (_compass == null) return;
        bool menuOpen = _gameMenu != null || _saveMenu != null || _storyMenu != null ||
                        _loadMenu != null || _diagnosticsVisible;
        // The original minimap is north-up and its 北 is opposite the port's
        // Unreal +X camera-forward axis (PAL4 +Z). At 寿阳城's gate the
        // original player arrow points south while our compass showed north,
        // so the card is rotated 180 degrees to match the original.
        float heading = _camera is { } camera
            ? (float)camera.ActorRotation.Yaw + 180f
            : Pal4WorldView.ToUnrealYaw(game.PlayerAngle) + 180f;
        _compass.Update(heading, !menuOpen);
    }

    private void UpdateDisplayGrade(Pal4GameSession game)
    {
        bool night = game.IsNight;
        if (night == _nightMode && game.CgEffectRevision == _cgEffectRevision) return;
        bool nightChanged = night != _nightMode;
        _nightMode = night;
        _cgEffect = game.CgEffect;
        _cgEffectRevision = game.CgEffectRevision;
        ApplyDisplayGrade();
        if (nightChanged) AddDiagnosticLog($"[light] night={_nightMode}");
        AddDiagnosticLog(_cgEffect >= 0
            ? $"[cg] effect={_cgEffect} ({Pal4CgEffects.Name(_cgEffect)})"
            : "[cg] effect=off");
    }

    /// <summary>
    /// Composes the base night grade with the active giCGEffPlay full-screen
    /// effect. Type 11 is the engine's 老电视 look used by the 石沉溪洞 father
    /// memory: desaturated warm tint with a vignette and light film grain.
    /// Types the scripts do not reach are recorded in the session but leave
    /// the display grade neutral instead of guessing.
    /// </summary>
    private void ApplyDisplayGrade()
    {
        if (_cameraLens == null) return;
        bool night = _nightMode;
        FVector4 gain = night ? new FVector4(0.40, 0.47, 0.78, 1.0) : new FVector4(1, 1, 1, 1);
        FVector4 saturation = night ? new FVector4(0.82, 0.82, 0.82, 1.0) : new FVector4(1, 1, 1, 1);
        float vignette = 0f;
        float grain = 0f;
        float bloom = 0f;
        float motionBlur = 0f;
        bool overrideBloom = false;
        switch (_cgEffect)
        {
            case Pal4CgEffects.Grayscale:
                saturation = new FVector4(0, 0, 0, 1);
                break;
            case Pal4CgEffects.SoftBright:
                gain = new FVector4(gain.X * 1.18, gain.Y * 1.18, gain.Z * 1.18, 1);
                bloom = 2.5f;
                overrideBloom = true;
                break;
            case Pal4CgEffects.Bright:
                gain = new FVector4(gain.X * 1.45, gain.Y * 1.45, gain.Z * 1.45, 1);
                break;
            case Pal4CgEffects.MotionBlur:
                motionBlur = 1f;
                break;
            case Pal4CgEffects.Frame:
                vignette = 0.85f;
                break;
            case Pal4CgEffects.OldTelevision:
                saturation = new FVector4(saturation.X * 0.18, saturation.Y * 0.18, saturation.Z * 0.18, 1);
                gain = new FVector4(gain.X * 1.35, gain.Y * 1.12, gain.Z * 0.68, 1);
                vignette = 0.5f;
                grain = 0.12f;
                break;
            case Pal4CgEffects.RedScreen:
                gain = new FVector4(gain.X * 1.35, gain.Y * 0.60, gain.Z * 0.60, 1);
                saturation = new FVector4(saturation.X * 0.85, saturation.Y * 0.85, saturation.Z * 0.85, 1);
                vignette = 0.25f;
                break;
        }

        FPostProcessSettings settings = _cameraLens.PostProcessSettings;
        settings.Override_ColorGain = true;
        settings.ColorGain = gain;
        settings.Override_ColorSaturation = true;
        settings.ColorSaturation = saturation;
        settings.Override_VignetteIntensity = true;
        settings.VignetteIntensity = vignette;
        settings.Override_FilmGrainIntensity = grain > 0f;
        settings.FilmGrainIntensity = grain;
        settings.Override_BloomIntensity = overrideBloom;
        if (overrideBloom) settings.BloomIntensity = bloom;
        settings.Override_MotionBlurAmount = motionBlur > 0f;
        if (motionBlur > 0f) settings.Amount = motionBlur;
        _cameraLens.PostProcessSettings = settings;
    }

    private void UpdatePoetry(Pal4GameSession game, float deltaTime)
    {
        if (game.PoetryRevision != _poetryRevision)
        {
            _poetryRevision = game.PoetryRevision;
            if (game.IsPoetryVisible)
            {
                FVector2D viewport = UWidgetLayoutLibrary.ViewportSize;
                double viewportScale = Math.Max(0.001, UWidgetLayoutLibrary.ViewportScale);
                _poetryScreen?.Dispose();
                _poetryScreen = Pal4PoetryScreen.TryCreate(ResolveDataRoot(), game.PoetryId,
                    viewport.X / viewportScale, viewport.Y / viewportScale);
                _poetryAlpha = 0f;
            }
        }

        if (_poetryScreen == null) return;
        float target = game.IsPoetryVisible ? 1f : 0f;
        float rate = target > _poetryAlpha ? 6f : 4f;
        float alpha = 1f - MathF.Exp(-rate * Math.Clamp(deltaTime, 0f, 0.1f));
        _poetryAlpha += (target - _poetryAlpha) * alpha;
        if (MathF.Abs(target - _poetryAlpha) < 0.01f) _poetryAlpha = target;
        _poetryScreen.SetOpacity(_poetryAlpha);
        if (!game.IsPoetryVisible && _poetryAlpha <= 0.01f)
        {
            _poetryScreen.Dispose();
            _poetryScreen = null;
            _poetryAlpha = 0f;
        }
    }

    private void UpdateDialog(Pal4GameSession game)
    {
        if (_shownDialogCount != game.DialogCount)
        {
            _shownDialogCount = game.DialogCount;
            if (_dialogWidget is { } dialogue)
            {
                bool hasPortrait = _portraits?.Show(game.LastDialogPortrait, game.LastDialogPortraitLeft) == true;
                bool portraitLeft = hasPortrait && game.LastDialogPortraitLeft;
                bool portraitRight = hasPortrait && !game.LastDialogPortraitLeft;
                dialogue.SetElementVisible("scroll", !hasPortrait);
                dialogue.SetElementVisible("scroll_left", portraitLeft);
                dialogue.SetElementVisible("scroll_right", portraitRight);
                dialogue.SetElementText(portraitLeft ? "text_left" : portraitRight ? "text_right" : "text",
                    Pal4DialogMarkup.ToUnrealMarkup(game.LastDialogText));
                dialogue.SetElementVisible("hint", !portraitRight);
                dialogue.SetElementVisible("hint_right", portraitRight);
            }
            game.IsDialogVoicePlaying = PlayDialogVoice(game.LastDialogVoice);
        }

        if (_dialogWidget != null)
        {
            _dialogWidget.Visibility = game.IsDialogVisible
                ? ESlateVisibility.HitTestInvisible
                : ESlateVisibility.Collapsed;
        }
        _portraits?.SetDialogueVisible(_dialogWidget != null && game.IsDialogVisible);
    }

    private void TickDialogVoice(Pal4GameSession game, bool readInput, bool advanceFromTouch)
    {
        if (_dialogVoiceHandle != 0 && !UPal3AudioHelper.IsAudioPlaying(_dialogVoiceHandle))
        {
            StopDialogVoice();
            game.IsDialogVoicePlaying = false;
        }

        if (readInput && game.IsDialogVisible &&
            (advanceFromTouch ||
             (UGameplayStatics.GetPlayerController(0) is { } controller &&
              controller.WasInputKeyJustPressed(Keys.SpaceBar))))
        {
            AdvanceDialog(game);
        }
    }

    private void AdvanceDialog(Pal4GameSession game)
    {
        StopDialogVoice();
        game.AdvanceDialog();
    }

    private bool PlayDialogVoice(string? voice)
    {
        StopDialogVoice();
        if (_voiceDirectory == null || voice is not { Length: 5 } || voice[0] != '4' || !voice.All(char.IsAsciiDigit))
        {
            return false;
        }

        try
        {
            string path = Path.Combine(_voiceDirectory, voice + ".mp3");
            if (!File.Exists(path)) return false;

            _dialogVoiceHandle = UPal3AudioHelper.PlayAudio(File.ReadAllBytes(path),
                MpegAudioType, _voiceVolume, 1);
            if (_dialogVoiceHandle != 0)
            {
                UnrealSharp.Log.UnrealLogger.Log("Pal4", $"[pal4] playing dialogue voice '{voice}'");
                return true;
            }
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal4", $"[pal4] audio could not start for dialogue voice '{voice}'");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal4", $"[pal4] cannot read dialogue voice '{voice}': {error.Message}");
        }
        return false;
    }

    private void StopDialogVoice()
    {
        if (_dialogVoiceHandle == 0) return;
        UPal3AudioHelper.StopAudio(_dialogVoiceHandle);
        _dialogVoiceHandle = 0;
    }
}
