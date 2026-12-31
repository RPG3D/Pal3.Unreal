using Pal.UI.Frontend;
using System.Text.Json;
using GameHost.Contracts;
using ManagedPalUnreal;
using UnrealSharp;
using UnrealSharp.Attributes;
using UnrealSharp.Core;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.RuntimeAssets;
using PalUnreal.UI;
using UnrealSharp.UMG;
using UnrealSharp.PalUnreal;

namespace GameHost;

[UClass]
public partial class AGameHostDriver : AActor
{
    private const string ShowLauncherOption = "GameHostShowLauncher";

    private GameCatalog? _catalog;
    private IGameSession? _session;
    private string? _runningGame;
    private PalWidget? _launcher;
    private InkBackdrop<UTexture2D>? _landscape;
    private LauncherPresenter? _launcherPresenter;
    private PalWidget? InstallHelp => _launcherPresenter?.Help as PalWidget;
    private LauncherMusic? _launcherMusic;
    private string? _error;
    private bool _awaitingStoragePermission;
    private FileCommandServer? _fileCommands;
    private long _automationLastPoll;
    private PerformanceOverlay? _performance;

    public override void BeginPlay()
    {
        base.BeginPlay();
        TickableWhenPaused = true;
        _performance = new PerformanceOverlay();
        StartAutomation();
        try
        {
            // Re-read the ini for every PIE session so manual edits take effect.
            GameHostServices.DataPaths = new GameDataPaths(
                Path.Combine(UProjectFileLibrary.SavedDirectory, "GameHost/GamePaths.ini"));
            _catalog = new GameCatalog();
            GameHostServices.Catalog = _catalog;
            bool showLauncher = UGameplayStatics.GameMode is { } gameMode &&
                UGameplayStatics.HasOption(gameMode.OptionsString, ShowLauncherOption);
            if (showLauncher || !SystemLibrary.ParseParam(SystemLibrary.CommandLine, "GameHostAutostart"))
            {
                ShowLauncher();
                return;
            }
            // Selection starts a game session; ordinary UnrealSharp startup has
            // already loaded both code variants without opening either data set.
            if (!EnsureSharedStorageAccess()) return;
            StartSelected();
        }
        catch (Exception error)
        {
            _error = error.Message;
            UnrealSharp.Log.UnrealLogger.LogError("GameHost", error.ToString());
            ShowLauncher();
        }
    }

    private void StartSelected()
    {
        if (_session != null) throw new InvalidOperationException("A game session is already running.");
        if (_catalog == null) throw new InvalidOperationException("Game catalog is unavailable.");
        GameDescriptor game = _catalog.Games.Single(game => game.Id == _catalog.SelectedGame);
        IGameModule module = GameModuleLoader.Load(game);
        IGameSession? session = null;
        try { session = module.CreateSession(); session.Start(); }
        catch (Exception error)
        {
            try { session?.Dispose(); }
            catch (Exception cleanup) { UnrealSharp.Log.UnrealLogger.LogError("GameHost", cleanup.ToString()); }
            throw new InvalidOperationException("Game session initialization failed; restart the application before retrying. " + error.Message, error);
        }
        _session = session;
        _runningGame = module.GameId;
        _error = null;
    }

    private void ShowLauncher()
    {
        if (_launcher == null)
        {
            const string path = "Script/GameHost/Resources/GameLauncher.json";
            if (!UProjectFileLibrary.ReadText(Path.Combine(UProjectFileLibrary.ProjectDirectory, path), out string json))
            {
                UnrealSharp.Log.UnrealLogger.LogError("GameHost", "Cannot read game-list layout: " + path);
                return;
            }
            PalWidget Mount(string layout, int layer)
            {
                var page = PalWidget.Mount(layout, layer, PalUiFramework.UiInteraction.Modal);
                if (_landscape != null) page.SetElementImage(InkLauncher.Background, _landscape.Background);
                return page;
            }
            var bound = GameLauncherLayout.BindGames(json, _catalog?.Games ?? Array.Empty<GameDescriptor>(), UsesSharedDataFolder);
            _launcher = Mount(InkLauncher.Compose(bound), 150);
            _launcherPresenter = new LauncherPresenter(_launcher.Document, layout => Mount(layout, 160),
                text => SystemLibrary.ClipboardCopy(text),
                UsesSharedDataFolder ? LauncherPlatform.IOS : UGameplayStatics.PlatformName == "Android"
                    ? LauncherPlatform.Android : LauncherPlatform.Desktop,
                "PalUnreal", "com.github.rpg3d.dotnetpal.PalUnreal", canImport: true);
            UTexture2D? overlay = null;
            _landscape = new InkBackdrop<UTexture2D>(_launcherPresenter,
                (id, texture) => _launcher.SetElementImage(id, texture),
                png => RenderingLibrary.ImportBufferAsTexture2D(png),
                pixels => overlay = URuntimeTextureLibrary.CreateRgbaTexture(QuyuanEffects.Width, QuyuanEffects.Height, pixels, false, false),
                UploadWeather, texture =>
                {
                    if (texture == overlay) URuntimeTextureLibrary.ReleaseTexture(texture);
                }, linearTint: true);
        }
        _launcherMusic ??= new LauncherMusic();
        _launcherPresenter!.Refresh(_catalog?.SelectedGame ?? "", _error,
            URuntimeJsonWidgetLibrary.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase),
            UsesSharedDataFolder ? Path.GetFileName(SharedDataFolder.Root) : null);
    }

    private static unsafe void UploadWeather(UTexture2D texture, byte[] pixels)
    {
        fixed (byte* data = pixels)
            URuntimeTextureLibrary.UpdateRgbaFrame(texture, (long)data, pixels.Length);
    }

    private static string Localized(string key, string nativeText)
    {
        using var text = URuntimeJsonWidgetLibrary.GetLocalizedText(key, nativeText);
        return text.ToString();
    }

    private static string GameTitle(GameDescriptor game) => Localized("host.game." + game.Id, game.Title);

    private string[] DisplayedTexts()
    {
        var texts = new List<string>();
        void Visit(UWidget? widget)
        {
            if (widget is UTextBlock label)
            {
                using var text = label.Text;
                texts.Add(text.ToString());
            }
            if (widget is UPanelWidget panel)
                for (int index = 0; index < panel.ChildrenCount; index++) Visit(panel.GetChildAt(index));
        }
        Visit((_dataFolder ?? InstallHelp ?? _launcher)?.WidgetTree.RootWidget);
        return texts.ToArray();
    }

    private void SelectGame(string id)
    {
        if (_catalog == null) throw new InvalidOperationException("Game catalog is unavailable.");
        _catalog.Select(id);
        _awaitingStoragePermission = false;
        _error = null;
        if (_launcher != null) ShowLauncher();
    }

    public override void Tick(float deltaTime)
    {
        base.Tick(deltaTime);
        PalWidget.UpdateViewport();
        var player = UGameplayStatics.GetPlayerController(0);
        _performance?.Tick(player);
        _launcherMusic?.Tick();
        if (_dataFolder == null) _landscape?.Tick(deltaTime);
        // Diagnostic commands execute here on the game thread, including Android.
        if (_fileCommands != null && System.Diagnostics.Stopwatch.GetElapsedTime(_automationLastPoll).TotalMilliseconds >= 100)
        {
            _automationLastPoll = System.Diagnostics.Stopwatch.GetTimestamp();
            _fileCommands.Poll(ExecuteAutomationRequest);
        }
        if (_session?.ReturnToLauncherRequested == true)
        {
            StopSession();

            // A game session can create actors outside its session actor (PAL3's
            // scene geometry, camera and resource initializer). Reloading the map
            // gives the next launcher a clean world; AScriptGameMode respawns this
            // driver on BeginPlay, which shows the launcher again.
            string level = UGameplayStatics.GetCurrentLevelName();
            if (!string.IsNullOrEmpty(level))
            {
                UGameplayStatics.OpenLevel(new FName(level), true, ShowLauncherOption);
                return;
            }

            ShowLauncher();
            return;
        }

        if (_awaitingStoragePermission && InstallHelp == null && _dataFolder == null) PollStoragePermission();
        // A pick or an import can also be under way with the panel closed (file commands).
        if (_dataFolder != null || _awaitingDataFolderSelection || _dataImport != null) PollDataFolder();
        if (_launcher == null || _catalog == null) return;
        if (!(_dataFolder ?? InstallHelp ?? _launcher).ConsumeClickedButton(out var id)) return;
        try
        {
            HandleLauncherAction(id.ToString());
        }
        catch (Exception error)
        {
            _launcherPresenter?.CloseHelp();
            CloseDataFolder();
            _error = error.Message;
            ShowLauncher();
        }
    }

    private void HandleLauncherAction(string action)
    {
        if (_launcher == null) throw new InvalidOperationException("Game list is not visible.");
        if (_dataFolder != null) HandleDataFolder(action);
        else if (InstallHelp != null) _launcherPresenter!.HandleHelp(action);
        else if (_launcherPresenter!.HandleSharedAction(action)) return;
        else if (action == "host_data") OpenDataFolder();
        else if (action.StartsWith(GameLauncherLayout.GameButtonPrefix, StringComparison.Ordinal))
            SelectGame(action[GameLauncherLayout.GameButtonPrefix.Length..]);
        else if (action == "host_language")
        {
            string language = URuntimeJsonWidgetLibrary.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "zh-CN" : "en";
            if (!URuntimeJsonWidgetLibrary.SetLanguage(language)) throw new InvalidOperationException("Language is unavailable: " + language);
            ShowLauncher();
        }
        else if (action == "host_start")
        {
            EnsureDataFolderReadyForStart();
            if (!EnsureSharedStorageAccess()) return;
            CloseLauncher();
            StartSelected();
        }
        else throw new ArgumentException("Unknown game-list action: " + action);
    }

    /// <summary>A game must not open files that an import is moving or a folder picker is selecting.</summary>
    private void EnsureDataFolderReadyForStart()
    {
        if (_awaitingDataFolderSelection) throw new InvalidOperationException("Finish choosing the data folder first.");
        if (_dataImport != null) throw new InvalidOperationException(Localized("host.data.import_busy", "数据正在导入，请等待完成。"));
    }

    /// <summary>
    /// Android 11+ hides Download behind "All files access". Ask for it from the
    /// launcher before a game module starts; the request opens the system
    /// settings page and the launch resumes automatically once the grant lands.
    /// </summary>
    private bool EnsureSharedStorageAccess()
    {
        if (UGameplayStatics.PlatformName != "Android" ||
            UProjectStorageLibrary.HasSharedStorageAccess())
        {
            _awaitingStoragePermission = false;
            return true;
        }

        _awaitingStoragePermission = true;
        bool requested = UProjectStorageLibrary.RequestSharedStorageAccess();
        _error = requested
            ? Localized("host.storage_permission",
                "读取 Download 游戏数据需要“所有文件访问”权限，授权后会自动开始游戏。")
            : Localized("host.storage_unavailable",
                "无法打开文件访问设置，请在系统设置中授予“所有文件访问”权限。");
        ShowLauncher();
        return false;
    }

    private void PollStoragePermission()
    {
        if (UGameplayStatics.PlatformName == "Android" &&
            !UProjectStorageLibrary.HasSharedStorageAccess())
        {
            return;
        }

        _awaitingStoragePermission = false;
        _error = null;
        try
        {
            CloseLauncher();
            StartSelected();
        }
        catch (Exception error)
        {
            _error = error.Message;
            UnrealSharp.Log.UnrealLogger.LogError("GameHost", error.ToString());
            ShowLauncher();
        }
    }

    [UFunction(FunctionFlags.BlueprintCallable)]
    public string ExecuteGameCommand(string command, string argument)
    {
        if (command == "host-status") return JsonSerializer.Serialize(new { selectedGame = _catalog?.SelectedGame, runningGame = _runningGame, running = _session != null, awaitingStorage = _awaitingStoragePermission, error = _error });
        if (command.StartsWith("host-", StringComparison.Ordinal))
        {
            try
            {
                if (_catalog == null) throw new InvalidOperationException("Game catalog is unavailable.");
                if ((InstallHelp != null || _dataFolder != null) && command is ("host-select" or "host-start"))
                    return JsonSerializer.Serialize(new { ok = false, error = _dataFolder != null
                        ? "Close the data folder panel first." : "Close install help first." });
                switch (command)
                {
                    case "host-games":
                        return JsonSerializer.Serialize(new { ok = true, result = _catalog.Games.Select(game => new { id = game.Id, title = game.Title, available = _catalog.IsAvailable(game.Id) }) });
                    case "host-select":
                        SelectGame(argument);
                        break;
                    case "host-click":
                        HandleLauncherAction(argument);
                        break;
                    case "host-ui":
                        var active = _dataFolder ?? InstallHelp ?? _launcher;
                        object Bounds(string id)
                        {
                            if (active == null || !active.TryGetElementViewportRect(id, out var origin, out var size))
                                return new { visible = false };
                            return new { visible = true, x = origin.X, y = origin.Y, width = size.X, height = size.Y };
                        }
                        return JsonSerializer.Serialize(new { ok = true, result = new {
                            visible = _launcher != null, viewport = Bounds("host_game_viewport"), language = URuntimeJsonWidgetLibrary.Language,
                            displayedTexts = DisplayedTexts(),
                            installHelp = InstallHelp != null, helpButton = Bounds("host_help"),
                            copyButton = Bounds("host_help_copy"), closeButton = Bounds("host_help_close"),
                            languageButton = Bounds("host_language"),
                            dataPanel = _dataFolder != null, dataButton = Bounds("host_data"),
                            dataPick = Bounds("host_data_pick"), dataImport = Bounds("host_data_import"),
                            dataClose = Bounds("host_data_close"), dataStatus = Bounds("host_data_status"),
                            screen = new { width = UWidgetLayoutLibrary.ViewportSize.X, height = UWidgetLayoutLibrary.ViewportSize.Y },
                            games = _catalog.Games.Select(game => new { id = game.Id, title = GameTitle(game),
                                selected = game.Id == _catalog.SelectedGame, bounds = Bounds(GameLauncherLayout.GameButtonPrefix + game.Id) }),
                            nextButton = Bounds("host_next") } });
                    case "host-data":
                        return JsonSerializer.Serialize(new { ok = true, result = DataFolderStatus() });
                    case "host-data-pick":
                    case "host-data-import":
                        if (_session != null) return JsonSerializer.Serialize(new { ok = false, error = "Stop the game before changing the data folder." });
                        if (command == "host-data-pick") BeginDataFolderSelection();
                        else StartDataImport(argument.Length == 0 ? null : argument);
                        return JsonSerializer.Serialize(new { ok = true, result = DataFolderStatus() });
                    case "host-start":
                        if (_awaitingDataFolderSelection) return JsonSerializer.Serialize(new { ok = false, error = "Finish choosing the data folder first." });
                        if (_dataImport != null) return JsonSerializer.Serialize(new { ok = false, error = "Wait for the data import to finish." });
                        if (!EnsureSharedStorageAccess())
                            return JsonSerializer.Serialize(new { ok = false, waiting = "storage" });
                        CloseLauncher();
                        StartSelected();
                        break;
                    default: throw new ArgumentException("Unknown host command: " + command);
                }
                return JsonSerializer.Serialize(new { ok = true });
            }
            catch (Exception error)
            {
                _error = error.Message;
                if (_session == null) ShowLauncher();
                return JsonSerializer.Serialize(new { ok = false, error = _error });
            }
        }
        return _session?.ExecuteCommand(command, argument)
            ?? JsonSerializer.Serialize(new { ok = false, error = _error ?? "No active game session." });
    }

    private void CloseLauncher()
    {
        _landscape?.Dispose();
        _landscape = null;
        _launcherPresenter?.Dispose();
        _launcherPresenter = null;
        CloseDataFolder();
        _launcherMusic?.Dispose();
        _launcherMusic = null;
        if (_launcher == null) return;
        _launcher.Dispose();
        _launcher = null;
        var pc = UGameplayStatics.GetPlayerController(0);
        if (pc != null) WidgetLibrary.SetInputMode_GameOnly(pc, flushInput: true);
    }

    public override void EndPlay(EEndPlayReason endPlayReason)
    {
        try { _fileCommands?.Dispose(); }
        catch (Exception error) { UnrealSharp.Log.UnrealLogger.LogWarning("GameHost", error.Message); }
        _fileCommands = null;
        _performance?.Dispose();
        _performance = null;
        StopSession();
        _landscape?.Dispose();
        _landscape = null;
        _launcherPresenter?.Dispose();
        _launcherPresenter = null;
        CloseDataFolder();
        _launcherMusic?.Dispose();
        _launcherMusic = null;
        if (_launcher != null) _launcher.Dispose();
        _launcher = null;
        base.EndPlay(endPlayReason);
    }

    private void StopSession()
    {
        IGameSession? session = _session;
        _session = null;
        _runningGame = null;
        session?.Dispose();
    }
}
