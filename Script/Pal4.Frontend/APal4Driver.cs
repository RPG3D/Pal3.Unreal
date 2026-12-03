using GameHost.Contracts;
using Pal4.Core.AngelScript;
using Pal4.Core.Formats;
using Pal4.Core.Game;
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
    private Pal4DialogPortraits? _portraits;
    private AActor? _player;
    private AActor? _camera;
    private UCameraComponent? _cameraLens;
    private URuntimeJsonWidget? _dialogWidget;
    private URuntimeJsonWidget? _gameMenu;
    private URuntimeJsonWidget? _interactionHint;
    private string _interactionPrompt = string.Empty;
    private Pal4WorldView? _worldView;
    private AExponentialHeightFog? _sceneFog;
    private Pal4PlayerView? _playerView;
    private Pal4SceneEntitiesView? _sceneEntities;
    private (string Scene, string Block)? _shownWorld;
    private (string? Scene, string? Block) _cameraBlock;
    private float? _freeCameraYaw;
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
    private Pal4LoadingScreen? _sceneLoading;
    private Pal4PendingArenaLoad? _trackedArenaLoad;
    private float _sceneLoadingWait;
    private float _sceneLoadingDismiss;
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
        _touchStick.Dispose();
        _touchButtons.Dispose();
        CloseStoryMenu();
        CloseLoadMenu(restoreTitle: false);
        RemoveTitleMenu();
        ReleaseSession();
        // The fog actor lives in the world, not on this driver. Without an
        // explicit destroy it survives a return to the GameHost launcher and
        // keeps tinting the title/lobby with the last scene's fog.
        if (_sceneFog is { } fog && fog.IsValid()) fog.DestroyActor();
        _sceneFog = null;
        base.EndPlay(endPlayReason);
    }

    public override void Tick(float deltaTime)
    {
        base.Tick(deltaTime);
        if (_titleMenu != null)
        {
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
            if (title.ConsumeClickedButton(out var action))
            {
                HandleStartMenuAction(action.ToString());
            }
            if (_titleMenu != null && !ReturnToLauncherRequested) _music?.Tick("p01-1", 0, muted: false);
            return;
        }

        if (_game is { } game)
        {
            // A scene load or shader hitch can produce a multi-second frame
            // delta; without a cap the scripted moves jump to their targets
            // in one tick and the characters appear to teleport.
            float simulationDelta = Math.Min(deltaTime, 0.05f);
            TickSceneLoading(game, deltaTime);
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
            bool moviePending = game.PendingMovie != null;
            _touchButtons.Tick(inputBlocked: _gameMenu != null,
                canWalk: game.CanWalk && !moviePending,
                dialogVisible: game.IsDialogVisible && !moviePending,
                movie: moviePending,
                jumpAvailable: game.CanWalk && _jumpSpot,
                interactionAvailable: game.CanWalk && game.GetInteractionTarget() != null);
            string touchClick = _touchButtons.ConsumeClick();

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
            if (game.CanWalk && controller != null &&
                (controller.WasInputKeyJustPressed(Keys.E) || touchClick == Pal4TouchButtons.Interact))
            {
                // Near a jumpable trunk the same key/button crosses it.
                if (!game.TryInteract() && _jumpSpot)
                {
                    game.TryJump(1f);
                }
            }

            (Vector2 Movement, float CameraX) touch = controller != null
                ? _touchStick.Tick(controller, enabled: game.CanWalk, cameraEnabled: game.CanWalk)
                : default;
            bool walked = ReadMovement(game, simulationDelta, touch);
            game.Tick(simulationDelta);
            bool playingMovie = TickMovie(game, deltaTime, readSkipInput: false);
            _music?.Tick(game.CurrentMusic, game.MusicRevision, muted: playingMovie);
            if (playingMovie)
            {
                HideInteractionHint();
                return;
            }
            UpdateWorld(game);
            _worldView?.Tick(simulationDelta);
            _sceneEntities?.Tick(game, simulationDelta);
            // Manual movement uses the run clip; scripts still pick walk or run
            // from the speed they set.
            bool moving = walked || game.IsPlayerMoving;
            // A scripted gesture (J14/J15...) must not override the walk/run
            // animation while the character is translating, otherwise the
            // actor slides to the target in an idle/gesture pose.
            _playerView?.Tick(simulationDelta, moving,
                walked || game.IsPlayerRunning, moving ? null : game.PlayerAction);
            UpdatePlayerAndCamera(game);
            UpdateDialog(game);
            UpdateInteractionHint(game);
        }
    }

    public string ExecutePal4Command(string command, string argument)
    {
        if (command == "title-action" && _titleMenu != null)
        {
            return HandleStartMenuAction(argument);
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
                X: slot.Position.X, Y: slot.Position.Y, Z: slot.Position.Z);
            TryStartStoryPoint(point);
            return "ok";
        }

        if (_game is not { } game)
        {
            return _titleMenu != null ? "title" : "not-started";
        }

        switch (command.ToLowerInvariant())
        {
            case "status":
                return $"scene={game.Scene}/{game.Block} data={game.DataBlock} fn={game.Vm.CurrentFunctionName} " +
                       $"running={game.Vm.IsRunning} dialogs={game.DialogCount} global0={game.GetSharedGlobal(0)} " +
                       $"faults={game.FaultCount} aborts={game.AbortCount} canWalk={game.CanWalk} location={_player?.ActorLocation} " +
                       $"pal4={game.PlayerPosition} " +
                       $"gobs={_sceneEntities?.PropCount ?? 0} npcs={_sceneEntities?.NpcCount ?? 0} companion={_sceneEntities?.CompanionVisible == true} " +
                       $"movie={game.PendingMovie ?? "-"} voice={game.LastDialogVoice ?? "-"} voicePlaying={game.IsDialogVoicePlaying} " +
                       $"menuOpen={_gameMenu != null} autoDialogue={game.AutoDialogueEnabled} dialogVisible={game.IsDialogVisible} " +
                       $"bgm={game.CurrentMusic ?? "-"} facingYaw={_player?.ActorRotation.Yaw:F1} cameraYaw={_camera?.ActorRotation.Yaw:F1} " +
                       $"cameraShot={game.ScriptCameraShot ?? "-"} cameraMoving={game.IsCameraMoving} cameraEye={_camera?.ActorLocation} " +
                       $"interaction={game.GetInteractionTarget()?.Name ?? "-"}";
            case "item-count":
                return int.TryParse(argument, out int item) ? game.GetItemCount(item).ToString() : "bad-item";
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
                    X: slot.Position.X, Y: slot.Position.Y, Z: slot.Position.Z);
                return game.StartAtStoryPoint(point) ? "ok" : "failed";
            }
            default:
                return "unknown-command";
        }
    }

    private bool TickGameMenu(Pal4GameSession game, bool openFromTouch)
    {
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
            case "pal4_menu_resume" when _gameMenu != null:
                RemoveGameMenu();
                RestoreGameplayInput();
                return "ok";
            default:
                return "unavailable";
        }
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
        if (_gameMenu == null) return;
        URuntimeJsonWidgetLibrary.RemoveJsonWidget(_gameMenu);
        _gameMenu = null;
    }

    /// <summary>
    /// Shows the original loading screen while a script-requested block load
    /// is pending. The block is entered one frame after the screen has had a
    /// chance to render, and the screen is held briefly afterwards so the
    /// world upload happens underneath it.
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
                _sceneLoading ??= Pal4LoadingScreen.TryCreate(ResolveDataRoot());
                if (_sceneLoading == null)
                {
                    // No ui.cpk or loading.xml: do not hold the VM hostage.
                    game.ContinueArenaLoad();
                    return;
                }
            }

            _sceneLoading?.SetProgress(-1);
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
        _sceneLoadingDismiss += deltaTime;
        if (_sceneLoadingDismiss >= 0.5f)
        {
            _sceneLoading.Dispose();
            _sceneLoading = null;
        }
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

        try
        {
            if (!StartSession()) return "waiting";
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
                return OpenSaveMenu();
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
        if (_loadMenu != null) return "open";
        string? dataRoot = ResolveDataRoot();
        if (string.IsNullOrWhiteSpace(dataRoot))
        {
            _titleMenu?.SetElementText("title_error", "找不到游戏数据，无法读取存档。");
            return "no-data";
        }

        if (Pal4SaveFile.Enumerate(dataRoot).Count == 0)
        {
            _titleMenu?.SetElementText("title_error", "没有找到存档（save 目录为空）。");
            return "no-saves";
        }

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
        catch (Exception error) when (error is IOException or InvalidDataException)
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
            if (index >= _storyEntries.Count) return;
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

    private bool StartSessionCore(Pal4StoryPoint? point)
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

        // The title menu is created before a data folder may have been chosen
        // (desktop folder picker / iOS grant), so its player can have no root.
        // Re-root it for this session; otherwise all BGM is silently skipped.
        _music?.Dispose();
        _music = new Pal4MusicPlayback(dataRoot);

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
            WaitForMoviePlayback = true,
            WaitForArenaLoading = true,
        };
        game.Log += message => UnrealSharp.Log.UnrealLogger.Log("Pal4", message);
        bool started = point != null ? game.StartAtStoryPoint(point) : game.StartNewGame();
        if (!started)
        {
            throw new InvalidOperationException(point != null
                ? $"Cannot start story point '{point.Id}'."
                : "Cannot start the PAL4 NewGame script.");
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
        SpawnPlayer(dataRoot);
        _sceneEntities = new Pal4SceneEntitiesView(dataRoot);
        SpawnCamera();
        CreateDialogWidget();
        _game = game;
        _pendingStoryPoint = null;
        return true;
    }

    private void ReleaseSession()
    {
        _sceneLoading?.Dispose();
        _sceneLoading = null;
        _jumpHint?.Dispose();
        _jumpHint = null;
        _jumpSpot = false;
        _jumpHeld = false;
        _jumpCharge = 0f;
        RemoveGameMenu();
        if (_interactionHint != null) URuntimeJsonWidgetLibrary.RemoveJsonWidget(_interactionHint);
        _interactionHint = null;
        StopDialogVoice();
        _voiceDirectory = null;
        _game = null;
        _movies?.Dispose();
        _movies = null;
        _portraits?.Dispose();
        _portraits = null;
        _sceneEntities?.Dispose();
        _sceneEntities = null;
        _sceneData?.Dispose();
        _sceneData = null;
        _library?.Dispose();
        _library = null;

        if (_dialogWidget != null)
        {
            URuntimeJsonWidgetLibrary.RemoveJsonWidget(_dialogWidget);
            _dialogWidget = null;
        }

        if (_camera is { } camera && camera.IsValid())
        {
            camera.DestroyActor();
        }

        _playerView?.Dispose();
        _playerView = null;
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
        _cameraBlock = default;
        _freeCameraYaw = null;
        _shownDialogCount = 0;
    }

    private const string GameId = "pal4";
    private const string StorageKey = "PAL4";
    private const string DataPathEnvironmentVariable = "PAL4_DATA_PATH";
    private const int StoryRowsPerPage = 8;

    /// <summary>The install root; <c>gamedata</c> is appended when resolving.</summary>
    private static string DefaultGameRoot
    {
        get
        {
            string platform = UGameplayStatics.PlatformName;
            if (platform == "Android") return "/sdcard/Download/PAL4";
            if (platform == "IOS")
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PAL4");
            }

            return platform == "Mac"
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Library", "Application Support", "Steam", "steamapps", "common", "Chinese Paladin 4")
                : @"E:\Program Files (x86)\Steam\steamapps\common\Chinese Paladin 4";
        }
    }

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
    /// Environment variable, then the Saved/GameHost/GamePaths.ini entry, then
    /// the platform default; only a folder that actually holds the CPKs counts.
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

        if (UGameplayStatics.PlatformName == "IOS")
        {
            string granted = UProjectStorageLibrary.ResolveAuthorizedFolder(StorageKey);
            if (!string.IsNullOrEmpty(granted))
            {
                string candidate = ToDataRoot(granted);
                if (HasGameData(candidate)) return candidate;
            }
        }

        string fallback = ToDataRoot(DefaultGameRoot);
        return HasGameData(fallback) ? fallback : null;
    }

    /// <summary>PAL3-style desktop fallback when no configured folder holds the data.</summary>
    private static string? PromptForDataRoot()
    {
        if (!UProjectStorageLibrary.SupportsDesktopFolderSelection()) return null;

        string initial = GameHostServices.DataPaths?.Get(GameId)
            ?? Environment.GetEnvironmentVariable(DataPathEnvironmentVariable)
            ?? DefaultGameRoot;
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

    private void SpawnPlayer(string dataRoot)
    {
        _player = UObject.SpawnActor(
            actorType: new TSubclassOf<AActor>(typeof(AActor)),
            spawnTransform: default,
            spawnMethod: ESpawnActorCollisionHandlingMethod.AlwaysSpawn)
            ?? throw new InvalidOperationException("Cannot spawn PAL4 player actor.");

        try
        {
            _playerView = new Pal4PlayerView(_player, Path.Combine(dataRoot, "PALActor.cpk"));
            return;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException)
        {
            UnrealSharp.Log.UnrealLogger.LogError("Pal4", $"[pal4] player model unavailable: {error.Message}");
        }

        UStaticMeshComponent mesh =
            _player.AddComponentByClass<UStaticMeshComponent>(false, new FTransform());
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

    private void UpdatePlayerAndCamera(Pal4GameSession game)
    {
        if (_player == null || _camera == null)
        {
            return;
        }

        var position = game.PlayerPosition;
        FVector foot = Pal4WorldView.ToUnreal(position.X, position.Y, position.Z);
        _player.SetActorLocation(foot);
        _player.SetActorRotation(new FRotator(0, Pal4WorldView.ToUnrealYaw(game.PlayerAngle), 0));
        _player.ActorHiddenInGame = !game.PlayerVisible;

        var block = (game.Scene, game.Block);
        if (_cameraBlock != block || !game.CanWalk)
        {
            _cameraBlock = block;
            _freeCameraYaw = null;
        }

        if (game.ScriptCameraPose is { } scripted)
        {
            ApplyCamera(scripted);
            return;
        }

        Vector2 forward = CameraForward(_freeCameraYaw ?? game.PlayerAngle);
        bool closeFollow = game.CameraMode == 2;
        bool outdoors = _worldView?.HasSky == true;
        float distance = closeFollow ? 110f : outdoors ? 350f : 190f;
        float height = closeFollow ? 110f : outdoors ? 205f : 152f;
        Vector3 focus = position + new Vector3(0, 54f, 0);
        var desiredEye = position + new Vector3(-forward.X * distance, height, -forward.Y * distance);
        Vector3 eye = game.Scene is { } scene && game.Block is { } sceneBlock
            ? _sceneData?.ConstrainCamera(scene, sceneBlock, focus, desiredEye) ?? desiredEye
            : desiredEye;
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
            _jumpSpot = game.CanWalk && game.FindJumpSpot(out _);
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

    private bool ReadMovement(Pal4GameSession game, float deltaTime, (Vector2 Movement, float CameraX) touch)
    {
        if (!game.CanWalk || UGameplayStatics.GetPlayerController(0) is not { } controller)
        {
            return false;
        }

        // Keyboard Q/R and the touch stick have different comfortable
        // speeds: the mouse is 2.0 deg/px (doubled after play-testing), Q/R
        // is deliberately slower so fine keyboard turns do not overshoot,
        // and the analog stick keeps the faster rate. PAL4_MOUSE_SENSITIVITY
        // overrides the mouse value for tuning without a rebuild.
        const float keyboardTurnSpeed = 120f;
        const float touchTurnSpeed = 220f;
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
        // Manual movement uses the original PAL4 run speed; the player view
        // therefore plays C03 instead of the much slower C02 walk cycle.
        const float runSpeed = 150f;
        return magnitude > 1e-4f && game.TryWalkPlayer(direction * (runSpeed * deltaTime));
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

        GobPlacement? target = game.GetInteractionTarget();
        FVector position;
        string prompt;
        if (target != null)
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

    private void UpdateWorld(Pal4GameSession game)
    {
        if (game.Scene is not { } scene || game.Block is not { } block || _shownWorld == (scene, block))
        {
            return;
        }

        _shownWorld = (scene, block);
        _worldView?.Clear();
        try
        {
            using Pal4WorldAssets? world = _sceneData?.OpenWorld(scene, block);
            if (world != null)
            {
                _worldView ??= new Pal4WorldView(this);
                _worldView.Upload(world);
                ApplySceneFog(_worldView.Fog);
            }
        }
        catch (Exception error) when (error is InvalidDataException or IOException)
        {
            UnrealSharp.Log.UnrealLogger.LogError("Pal4", $"Cannot show BSP for {scene}/{block}: {error.Message}");
        }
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
        component.FogDensity = Math.Max(0.00001f, fog.Density);
        component.FogInscatteringColor = new FLinearColor(
            MathF.Pow(fog.R, 2.2f), MathF.Pow(fog.G, 2.2f), MathF.Pow(fog.B, 2.2f), 1f);
        UnrealSharp.Log.UnrealLogger.Log("Pal4",
            $"[pal4] fog rgb=({fog.R:0.00},{fog.G:0.00},{fog.B:0.00}) " +
            $"start={fog.Start:0} end={fog.End:0} density={fog.Density:0.#####}");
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
                    game.LastDialogText ?? string.Empty);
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

            _dialogVoiceHandle = UPal3AudioHelper.PlayAudio(File.ReadAllBytes(path), MpegAudioType, 1f, 1);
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
