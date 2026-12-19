using GameHost.Contracts;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.SharpDemo;
using UnrealSharp.UMG;

namespace GameHost;

public partial class AGameHostDriver
{
    private URuntimeJsonWidget? _dataFolder;
    private bool _awaitingDataFolderSelection;
    private Task<(string Id, DataImportResult Result)[]>? _dataImport;
    private readonly DataImportTracker _dataImportProgress = new();
    private string? _dataFolderMessage;

    /// <summary>iOS has no shared Download folder, so the user grants one in Files.</summary>
    private static bool UsesSharedDataFolder => UGameplayStatics.PlatformName == "IOS";

    private void OpenDataFolder()
    {
        _dataFolder = URuntimeJsonWidgetLibrary.CreateJsonWidgetFromFile(
            "Script/GameHost/Resources/DataFolder.json", 160, true)
            ?? throw new InvalidOperationException("Cannot load DataFolder.json.");
        // The launcher also polls pointer geometry in PIE. Hide it while the modal owns input.
        _launcher!.Visibility = ESlateVisibility.Collapsed;
        _dataFolderMessage = null;
        RefreshDataFolder();
    }

    /// <summary>Games whose relay copy in Documents still has to be moved into the shared folder.</summary>
    private string[] RelayCopyGames() => (_catalog?.Games ?? Array.Empty<GameDescriptor>())
        .Select(game => game.Id)
        .Where(id => SharedDataFolder.FindRelayCopy(id) != null && !SharedDataFolder.SharesRelayCopy(id))
        .ToArray();

    private void RefreshDataFolder()
    {
        if (_dataFolder == null) return;
        string? root = SharedDataFolder.Root;
        bool insideApp = root != null && SharedDataFolder.IsInsideAppContainer(root);
        bool writable = root != null && SharedDataFolder.IsWritable(root);
        string[] relay = RelayCopyGames();
        string separator = Localized("host.data.list_separator", "、");

        var lines = new List<string>();
        if (root == null)
        {
            lines.Add(Localized("host.data.unset", """
                尚未选择共享文件夹。
                请在「文件 > 我的 iPad」中新建或选择一个文件夹（例如 Downloads），每款游戏一个子文件夹：PAL3、PAL3A、PAL4、PAL5、PAL5Q。
                这里存放的数据不随 SharpDemo 卸载而删除，也可以授权给其他应用（例如 Godot 版）共用。
                """));
        }
        else
        {
            lines.Add(Localized("host.data.shared", "共享文件夹：{Folder}").Replace("{Folder}", Path.GetFileName(root)));
            string[] found = (_catalog?.Games ?? Array.Empty<GameDescriptor>()).Select(game => game.Id)
                .Where(id => SharedDataFolder.FindGameData(id) != null)
                .Select(SharedDataFolder.FolderName).ToArray();
            lines.Add(found.Length == 0
                ? Localized("host.data.empty", "共享文件夹里还没有游戏数据。")
                : Localized("host.data.found", "已有数据：{Games}").Replace("{Games}", string.Join(separator, found)));
            if (insideApp)
                lines.Add(Localized("host.data.in_app", "所选文件夹在 SharpDemo 内部，卸载应用时数据会被一起删除。请改选「我的 iPad」下的其他文件夹。"));
        }

        if (_dataFolderMessage != null) lines.Add(_dataFolderMessage);
        if (relay.Length > 0)
        {
            lines.Add(Localized("host.data.relay", "App 内待导入：{Games}").Replace("{Games}", string.Join(separator, relay.Select(SharedDataFolder.FolderName))));
            if (root != null && !writable)
                lines.Add(Localized("host.data.read_only", "所选文件夹不可写入，无法导入。可以改由电脑直接向该文件夹复制数据。"));
        }

        bool importing = _dataImport != null;
        _dataFolder.SetElementText("host_data_status", string.Join("\n", lines));
        _dataFolder.SetElementVisible("host_data_import", relay.Length > 0 && writable && !insideApp && !importing);
        _dataFolder.SetElementVisible("host_data_pick", !importing && !_awaitingDataFolderSelection);
        _dataFolder.SetElementVisible("host_data_progress_text", importing);
        _dataFolder.SetElementVisible("host_data_progress", importing);
        if (importing) UpdateDataImportProgress();
    }

    private void BeginDataFolderSelection()
    {
        if (!UsesSharedDataFolder) throw new InvalidOperationException("The shared data folder is only available on iOS.");
        if (_dataImport != null) throw new InvalidOperationException(Localized("host.data.import_busy", "数据正在导入，请等待完成。"));
        _awaitingDataFolderSelection = true;
        UProjectStorageLibrary.RequestFolderSelection(SharedDataFolder.StorageKey, string.Empty);
        RefreshDataFolder();
    }

    /// <summary>Moves every relay copy, or only the named game's, on a worker thread.</summary>
    private void StartDataImport(string? gameId)
    {
        string? root = SharedDataFolder.Root;
        if (root == null)
            throw new InvalidOperationException(Localized("host.data.pick_first", "请先选择共享文件夹。"));
        if (SharedDataFolder.IsInsideAppContainer(root))
            throw new InvalidOperationException(Localized("host.data.in_app_blocked", "所选文件夹在 SharpDemo 内部，请改选「我的 iPad」下的共享文件夹后再导入。"));
        if (_awaitingDataFolderSelection) throw new InvalidOperationException("Finish choosing the data folder first.");
        if (_dataImport != null) throw new InvalidOperationException(Localized("host.data.import_busy", "数据正在导入，请等待完成。"));
        string[] games = RelayCopyGames();
        if (gameId != null)
        {
            games = games.Where(id => id.Equals(gameId, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (games.Length == 0) throw new ArgumentException("No relay copy of that game in Documents: " + gameId);
        }
        else if (games.Length == 0) throw new InvalidOperationException(Localized("host.data.nothing_to_import", "App 内没有待导入的数据。"));

        // Resolve the root here on the game thread; the worker only touches plain files.
        _dataImportProgress.Reset(SharedDataFolder.FolderName(games[0]));
        _dataImport = Task.Run(() => games.Select(id => (Id: id, Result: SharedDataFolder.Import(id, root, _dataImportProgress.Report))).ToArray());
        RefreshDataFolder();
    }

    private void PollDataFolder()
    {
        if (_awaitingDataFolderSelection)
        {
            switch (UProjectStorageLibrary.ConsumePal3FolderSelectionResult())
            {
                case EPal3FolderSelectionResult.Selected:
                    _awaitingDataFolderSelection = false;
                    SharedDataFolder.Reset();
                    _dataFolderMessage = null;
                    break;
                case EPal3FolderSelectionResult.Cancelled:
                    _awaitingDataFolderSelection = false;
                    _dataFolderMessage = Localized("host.data.pick_cancelled", "未选择文件夹。");
                    break;
                case EPal3FolderSelectionResult.Unavailable:
                case EPal3FolderSelectionResult.MissingData:
                    _awaitingDataFolderSelection = false;
                    _dataFolderMessage = Localized("host.data.pick_failed", "无法访问所选文件夹，请重新选择。");
                    break;
                default: return;
            }
            RefreshDataFolder();
        }

        if (_dataImport is not { } import) return;
        if (!import.IsCompleted)
        {
            UpdateDataImportProgress();
            return;
        }

        _dataImport = null;
        try
        {
            var results = import.GetAwaiter().GetResult();
            _dataFolderMessage = Localized("host.data.imported", "已导入：{Games}").Replace("{Games}",
                string.Join(Localized("host.data.list_separator", "、"), results.Select(result => SharedDataFolder.FolderName(result.Id))));
        }
        catch (Exception error)
        {
            _dataFolderMessage = Localized("host.data.import_failed", "导入中断：{Reason}。修复后再次导入会从中断处继续。")
                .Replace("{Reason}", error.GetBaseException().Message);
        }
        RefreshDataFolder();
    }

    private void UpdateDataImportProgress()
    {
        if (_dataFolder == null || _dataImport == null) return;
        (string game, int done, int total) = _dataImportProgress.Snapshot();
        if (total <= 0)
        {
            _dataFolder.SetElementText("host_data_progress_text",
                Localized("host.data.importing_starting", "正在导入 {Game}…").Replace("{Game}", game));
            _dataFolder.SetElementProgress("host_data_progress", 0f);
            return;
        }
        _dataFolder.SetElementText("host_data_progress_text", Localized("host.data.importing", "正在导入 {Game}：{Done} / {Total}")
            .Replace("{Game}", game).Replace("{Done}", done.ToString()).Replace("{Total}", total.ToString()));
        _dataFolder.SetElementProgress("host_data_progress", Math.Clamp((float)done / total, 0f, 1f));
    }

    private void HandleDataFolder(string action)
    {
        switch (action)
        {
            case "host_data_pick": BeginDataFolderSelection(); break;
            case "host_data_import": StartDataImport(null); break;
            case "host_data_close": CloseDataFolder(); break;
        }
    }

    private object DataFolderStatus() => new
    {
        root = SharedDataFolder.Root,
        insideApp = SharedDataFolder.Root is { } root && SharedDataFolder.IsInsideAppContainer(root),
        writable = SharedDataFolder.Root is { } writableRoot && SharedDataFolder.IsWritable(writableRoot),
        games = (_catalog?.Games ?? Array.Empty<GameDescriptor>()).Select(game => new
        {
            id = game.Id,
            folder = SharedDataFolder.FindGameFolder(game.Id),
            ready = SharedDataFolder.FindGameData(game.Id) != null,
            relayCopy = SharedDataFolder.FindRelayCopy(game.Id)
        }),
        relayGames = RelayCopyGames(),
        selecting = _awaitingDataFolderSelection,
        importing = DataImportStatus(),
        message = _dataFolderMessage,
        panel = _dataFolder != null
    };

    /// <summary>Import progress as a JSON object, or null when no import is running.</summary>
    private object? DataImportStatus()
    {
        if (_dataImport == null) return null;
        (string game, int done, int total) = _dataImportProgress.Snapshot();
        return new { game, done, total };
    }

    private void CloseDataFolder()
    {
        _awaitingDataFolderSelection = false;
        if (_dataFolder == null) return;
        URuntimeJsonWidgetLibrary.RemoveJsonWidget(_dataFolder);
        _dataFolder = null;
        _dataFolderMessage = null;
        _launcher!.Visibility = ESlateVisibility.SelfHitTestInvisible;
    }

    /// <summary>Progress written by the import worker and read on the game thread.</summary>
    private sealed class DataImportTracker
    {
        private readonly object _gate = new();
        private string _game = "";
        private int _done;
        private int _total;

        public void Reset(string game)
        {
            lock (_gate)
            {
                _game = game;
                _done = 0;
                _total = 0;
            }
        }

        public void Report(DataImportProgress progress)
        {
            lock (_gate)
            {
                _game = SharedDataFolder.FolderName(progress.GameId);
                _done = progress.Done;
                _total = progress.Total;
            }
        }

        public (string Game, int Done, int Total) Snapshot()
        {
            lock (_gate) return (_game, _done, _total);
        }
    }
}
