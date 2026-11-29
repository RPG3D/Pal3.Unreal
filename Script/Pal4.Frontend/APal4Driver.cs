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
    internal const int MpegAudioType = 6;
    private URuntimeJsonWidget? _titleMenu;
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
    private Pal4WorldView? _worldView;
    private Pal4PlayerView? _playerView;
    private Pal4SceneEntitiesView? _sceneEntities;
    private (string Scene, string Block)? _shownWorld;
    private (string? Scene, string? Block) _cameraBlock;
    private float? _freeCameraYaw;
    private int _shownDialogCount;
    private string? _voiceDirectory;
    private int _dialogVoiceHandle;

    internal bool ReturnToLauncherRequested { get; private set; }

    internal void ShowTitleMenu()
    {
        _titleMenu = CreateInteractiveLayout("Pal4TitleMenu.xml", "Pal4TitleTheme.json");
        _music = new Pal4MusicPlayback(ResolveDataRoot());

        string artPath = Path.Combine(UProjectFileLibrary.ProjectDirectory, LayoutFolder, "Pal4TitleArt.jpg");
        if (RenderingLibrary.ImportFileAsTexture2D(artPath) is { } art)
        {
            _titleMenu.SetElementImage("title_art", art);
            _titleMenu.SetElementVisible("title_art", true);
        }
        else _titleMenu.SetElementVisible("title_art", false);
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
        RemoveTitleMenu();
        ReleaseSession();
        base.EndPlay(endPlayReason);
    }

    public override void Tick(float deltaTime)
    {
        base.Tick(deltaTime);
        if (_titleMenu is { } title)
        {
            if (title.ConsumeClickedButton(out var action))
            {
                HandleTitleAction(action.ToString());
            }
            if (_titleMenu != null && !ReturnToLauncherRequested) _music?.Tick("p01-1", 0, muted: false);
            return;
        }

        if (_game is { } game)
        {
            if (TickMovie(game, readSkipInput: true))
            {
                HideInteractionHint();
                _music?.Tick(game.CurrentMusic, game.MusicRevision, muted: true);
                return;
            }
            bool menuHandledInput = TickGameMenu(game);
            TickDialogVoice(game, readInput: !menuHandledInput);
            if (menuHandledInput)
            {
                HideInteractionHint();
                _music?.Tick(game.CurrentMusic, game.MusicRevision, muted: false);
                return;
            }
            if (game.CanWalk && UGameplayStatics.GetPlayerController(0) is { } controller &&
                controller.WasInputKeyJustPressed(Keys.E))
            {
                game.TryInteract();
            }

            bool walked = ReadMovement(game, deltaTime);
            game.Tick(deltaTime);
            bool playingMovie = TickMovie(game, readSkipInput: false);
            _music?.Tick(game.CurrentMusic, game.MusicRevision, muted: playingMovie);
            if (playingMovie)
            {
                HideInteractionHint();
                return;
            }
            UpdateWorld(game);
            _sceneEntities?.Tick(game, deltaTime);
            _playerView?.Tick(deltaTime, walked || game.IsPlayerMoving, game.IsPlayerRunning, game.PlayerAction);
            UpdatePlayerAndCamera(game);
            UpdateDialog(game);
            UpdateInteractionHint(game);
        }
    }

    public string ExecutePal4Command(string command, string argument)
    {
        if (command == "title-action" && _titleMenu != null)
        {
            return HandleTitleAction(argument);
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
            default:
                return "unknown-command";
        }
    }

    private bool TickGameMenu(Pal4GameSession game)
    {
        if (_gameMenu is { } menu)
        {
            if (menu.ConsumeClickedButton(out var action)) HandleGameMenuAction(game, action.ToString());
            return true;
        }
        return game.Block != null && UGameplayStatics.GetPlayerController(0) is { } controller &&
            controller.WasInputKeyJustPressed(Keys.Tab) && HandleGameMenuAction(game, "open") == "ok";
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

    private bool TickMovie(Pal4GameSession game, bool readSkipInput)
    {
        if (game.PendingMovie is not { } movie) return false;

        StopDialogVoice();
        game.IsDialogVoicePlaying = false;
        bool skip = readSkipInput && UGameplayStatics.GetPlayerController(0) is { } controller &&
            (controller.WasInputKeyJustPressed(Keys.SpaceBar) || controller.WasInputKeyJustPressed(Keys.Gamepad_FaceButton_Bottom));
        if (_movies?.Tick(movie, skip) == true) return true;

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
        if (action != "title_new" || ReturnToLauncherRequested)
        {
            return "unknown-action";
        }

        try
        {
            StartSession();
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

    private static void RestoreGameplayInput()
    {
        if (UGameplayStatics.GetPlayerController(0) is { } controller)
        {
            controller.ShowMouseCursor = false;
            WidgetLibrary.SetInputMode_GameOnly(controller, flushInput: true);
        }
    }

    private void RemoveTitleMenu()
    {
        if (_titleMenu == null) return;
        URuntimeJsonWidgetLibrary.RemoveJsonWidget(_titleMenu);
        _titleMenu = null;
    }

    private void StartSession()
    {
        string dataRoot = ResolveDataRoot();
        string scriptCpk = Path.Combine(dataRoot, "script.cpk");
        string sceneCpk = Path.Combine(dataRoot, "scenedata.cpk");
        if (!File.Exists(scriptCpk) || !File.Exists(sceneCpk))
        {
            throw new FileNotFoundException("找不到游戏数据。请检查 PAL4_DATA_PATH 和正版游戏目录。");
        }

        _library = new Pal4ScriptLibrary(scriptCpk);
        _sceneData = new Pal4SceneData(sceneCpk);
        var game = new Pal4GameSession(_library, dialogSeconds: 1.4f)
        {
            SceneData = _sceneData,
            WaitForMoviePlayback = true,
        };
        game.Log += message => UnrealSharp.Log.UnrealLogger.Log("Pal4", message);
        if (!game.StartNewGame())
        {
            throw new InvalidOperationException("Cannot start the PAL4 NewGame script.");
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
    }

    private void ReleaseSession()
    {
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

    private static string ResolveDataRoot()
    {
        string? env = Environment.GetEnvironmentVariable("PAL4_DATA_PATH");
        if (!string.IsNullOrWhiteSpace(env))
        {
            string path = Path.TrimEndingDirectorySeparator(env);
            return string.Equals(Path.GetFileName(path), "gamedata", StringComparison.OrdinalIgnoreCase)
                ? path
                : Path.Combine(path, "gamedata");
        }

        return @"E:\Program Files (x86)\Steam\steamapps\common\Chinese Paladin 4\gamedata";
    }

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
        FPostProcessSettings display = _cameraLens.PostProcessSettings;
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
        _cameraLens.PostProcessSettings = display;
        _cameraLens.PostProcessBlendWeight = 1;
        UGameplayStatics.GetPlayerController(0)?.SetViewTargetWithBlend(_camera, 0f);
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

    private bool ReadMovement(Pal4GameSession game, float deltaTime)
    {
        if (!game.CanWalk || UGameplayStatics.GetPlayerController(0) is not { } controller)
        {
            return false;
        }

        const float cameraTurnSpeed = 100f;
        float turn = (controller.IsInputKeyDown(Keys.Q) ? 1f : 0f) - (controller.IsInputKeyDown(Keys.R) ? 1f : 0f);
        float yaw = MathF.IEEERemainder((_freeCameraYaw ?? game.PlayerAngle) + turn * cameraTurnSpeed * deltaTime, 360f);
        _freeCameraYaw = yaw;

        float lateral = (controller.IsInputKeyDown(Keys.D) ? 1f : 0f) - (controller.IsInputKeyDown(Keys.A) ? 1f : 0f);
        float longitudinal = (controller.IsInputKeyDown(Keys.W) ? 1f : 0f) - (controller.IsInputKeyDown(Keys.S) ? 1f : 0f);
        Vector2 forward = CameraForward(yaw);
        Vector2 right = new(-forward.Y, forward.X);
        Vector2 direction = longitudinal * forward + lateral * right;
        const float walkSpeed = 260f;
        return direction != Vector2.Zero && game.TryWalkPlayer(Vector2.Normalize(direction) * (walkSpeed * deltaTime));
    }

    private static Vector2 CameraForward(float yaw)
    {
        float radians = yaw * MathF.PI / 180f;
        return new Vector2(MathF.Sin(radians), MathF.Cos(radians));
    }

    private void UpdateInteractionHint(Pal4GameSession game)
    {
        if (game.GetInteractionTarget() is not { } target || UGameplayStatics.GetPlayerController(0) is not { } controller)
        {
            HideInteractionHint();
            return;
        }

        FVector position = _sceneEntities != null && _sceneEntities.TryGetPropHintPosition(target.Name, out FVector aboveProp)
            ? aboveProp : Pal4WorldView.ToUnreal(target.Position.X, target.Position.Y + 38f, target.Position.Z);
        if (!UWidgetLayoutLibrary.ProjectWorldLocationToWidgetPosition(controller, position, out var screen, false))
        {
            HideInteractionHint();
            return;
        }

        _interactionHint ??= URuntimeJsonWidgetLibrary.CreateJsonWidgetFromFile(
            "Script/Pal3.Frontend/Layouts/Pal3InteractionHint.json", 55, false);
        if (_interactionHint == null) return;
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
            }
        }
        catch (Exception error) when (error is InvalidDataException or IOException)
        {
            UnrealSharp.Log.UnrealLogger.LogError("Pal4", $"Cannot show BSP for {scene}/{block}: {error.Message}");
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

    private void TickDialogVoice(Pal4GameSession game, bool readInput)
    {
        if (_dialogVoiceHandle != 0 && !UPal3AudioHelper.IsAudioPlaying(_dialogVoiceHandle))
        {
            StopDialogVoice();
            game.IsDialogVoicePlaying = false;
        }

        if (readInput && game.IsDialogVisible && UGameplayStatics.GetPlayerController(0) is { } controller &&
            controller.WasInputKeyJustPressed(Keys.SpaceBar))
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
