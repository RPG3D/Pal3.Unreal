using PalUiFramework;

namespace Pal.UI.Frontend;

public enum LauncherPlatform { Desktop, Android, IOS }

/// <summary>Catalog and file access belong to each host. Commands, captions and the help modal are shared.</summary>
public sealed class LauncherPresenter : IDisposable
{
    private readonly UiDocument _page;
    private readonly Func<string, IUiPage> _mount;
    private readonly Action<string> _copy;
    private readonly LauncherPlatform _platform;
    private readonly string _app, _bundle;
    private readonly bool _canImport, _supportsGujianIOS;
    private bool _ios;
    private string _prompt = "";
    private readonly UiThemeScope _theme = new();
    internal UiDocument Page => _page;
    public QuyuanSky? Sky { get; }
    private string? _selection;
    private string _selectedGame = "";
    private float _reveal;
    public bool IsNight => _theme.Current != null;
    public bool English { get; private set; }
    public IUiPage? Help { get; private set; }

    public LauncherPresenter(UiDocument page, Func<string, IUiPage> mount, Action<string> copy,
        LauncherPlatform platform, string app, string bundle, bool canImport = false, int? seed = null, bool supportsGujianIOS = true)
    {
        _page = page;
        if (page.Layout.Elements.ContainsKey("host_atmosphere"))
        {
            Sky = new QuyuanSky(seed ?? Guid.NewGuid().GetHashCode());
            if (Sky.Dark) _theme.SetTheme(InkLauncher.NightTheme);
        }
        _page.BindTheme(_theme);
        _mount = mount;
        _copy = copy;
        _platform = platform;
        _app = app;
        _bundle = bundle;
        _canImport = canImport;
        _supportsGujianIOS = supportsGujianIOS;
    }

    private string T(string zh, string en) => English ? en : zh;

    private void UpdateThemeLabel()
    {
        _page.SetText("host_theme", IsNight ? T("日间", "Day") : T("夜色", "Night"));
        if (Sky == null) return;
        var season = Sky.Blend > .5f ? Sky.Next : Sky.Current;
        _page.SetText("host_season", season switch
        {
            Season.Spring => T("春景", "Spring"), Season.Summer => T("夏景", "Summer"),
            Season.Autumn => T("秋景", "Autumn"), _ => T("冬景", "Winter")
        });
        _page.SetText("host_weather", Sky.Wet ? T("放晴", "Clear") :
            season == Season.Winter ? T("赏雪", "Snow") : T("听雨", "Rain"));
    }

    public void Tick(float seconds)
    {
        if (Sky == null || Help != null || !_page.IsValid) return;
        bool wet = Sky.Wet;
        var season = Sky.Blend > .5f ? Sky.Next : Sky.Current;
        Sky.Advance(seconds);
        bool toggle = Sky.Dark != IsNight;
        if (toggle) _theme.SetTheme(Sky.Dark ? InkLauncher.NightTheme : null);
        if (toggle || wet != Sky.Wet || season != (Sky.Blend > .5f ? Sky.Next : Sky.Current))
            UpdateThemeLabel();

        if (_reveal <= 0 || _selection == null) return;
        _reveal = Math.Max(0, _reveal - seconds);
        float remaining = QuyuanSky.Ease(_reveal / .35f);
        _page.SetOpacity(_selection, 1 - .52f * remaining);
        _page.Set(_selection, UiChannel.Translation, new UiValue(0, remaining * 5));
    }

    private void Select(string id)
    {
        if (_selection == id) return;
        if (_selection != null)
        {
            _page.SetOpacity(_selection, 1);
            _page.Set(_selection, UiChannel.Translation, new UiValue(0,0));
            _reveal = .35f;
        }
        _selection = id;
        _page.SetSelectedElement(id);
    }

    public bool HandleSharedAction(string action)
    {
        if (action == "host_help") { OpenHelp(); return true; }
        if (Sky != null)
        {
            switch (action)
            {
                case "host_season": Sky.NextSeason(); return true;
                case "host_weather": Sky.ChangeWeather(); UpdateThemeLabel(); return true;
                case "host_theme": Sky.ChangeLight(); return true;
                default: return false;
            }
        }
        if (action != "host_theme") return false;
        _theme.SetTheme(IsNight ? null : InkLauncher.NightTheme);
        UpdateThemeLabel();
        return true;
    }

    public void Refresh(string selected, string? error, bool english, string? folder = null)
    {
        _selectedGame = selected;
        English = english;
        UpdateThemeLabel();
        if (Sky == null) _page.SetText("host_title", T("选择游戏", "Choose a game"));
        _page.SetText("host_language", T("English", "中文"));
        _page.SetText("host_help", T("安装帮助", "Install Help"));
        _page.SetText("host_start", T("开始游戏", "Start Game"));
        _page.SetText("host_data", T("数据文件夹", "Data Folder"));
        bool compact = Sky != null;
        if (compact) Select(LauncherLayout.GameButtonPrefix + selected);
        string current = "";
        foreach (var node in _page.Layout.Elements.Values)
        {
            if (!node.Id.StartsWith(LauncherLayout.GameButtonPrefix, StringComparison.Ordinal)) continue;
            string id = node.Id.Substring(LauncherLayout.GameButtonPrefix.Length);
            string title = UiJson.GetString(node.Properties, "text", id);
            if (english) title = id switch
            {
                "pal3" => "Chinese Paladin 3", "pal3a" => "PAL3 Gaiden",
                "pal4" => "Chinese Paladin 4", "pal5" => "Chinese Paladin 5",
                "pal5q" => "PAL5 Prequel", "gujian3" => "Gujian 3", _ => title
            };
            if (id == selected) current = title;
            if (id == selected)
                title = compact && !english ? "「" + title + "」" : T("已选 · ", "> ") + title;
            _page.SetText(node.Id, title);
        }
        if (!compact) _page.SetText("host_selected", T("当前选择：", "Selected: ") + current);
        string hint = compact ? "" : T("点选上方游戏，再点击开始", "Select a game, then press Start");
        if (_platform == LauncherPlatform.IOS)
            hint = T("数据文件夹：", "Data folder: ") + (string.IsNullOrEmpty(folder) ? T("未选择", "Not selected") : folder);
        _page.SetText("host_error", string.IsNullOrEmpty(error) ? hint : error);
    }

    public void OpenHelp()
    {
        if (Help != null) return;
        Help = _mount(InkLauncher.Help());
        try
        {
            var page = Help.Document;
            page.BindTheme(_theme);
            page.Clicked += HandleHelp;
            page.SetText("host_help_close", T("关闭", "Close"));
            page.SetText("host_help_hint", T("可手动复制文件，也可将提示词交给电脑上的 AI 助手", "Copy the files yourself or send the prompt to your desktop AI assistant."));
            page.SetVisible("host_help_switch", _platform == LauncherPlatform.Desktop);
            ShowPrompt(_platform == LauncherPlatform.IOS);
        }
        catch { CloseHelp(); throw; }
    }

    private void ShowPrompt(bool ios)
    {
        _ios = ios;
        var page = Help!.Document;
        string target = ios ? "iOS" : "Android";
        page.SetText("host_help_title", T("安装帮助", "Install Help") + "  /  " + target);
        page.SetText("host_help_switch", ios ? T("切换到 Android", "View Android") : T("切换到 iOS", "View iOS"));
        page.SetText("host_help_copy", T("复制提示词", "Copy prompt"));
        _prompt = BuildPrompt(ios);
        page.ResetScrollBox("host_help_scroll");
        page.SetText("host_help_text", _prompt);
    }

    private string BuildPrompt(bool ios)
    {
        // The checklist and clipboard share one source. Put the current game first
        // and only list titles the target build can run.
        string intro = T($"{_app} 不含原版游戏数据。只需从电脑复制你已购买、准备游玩的游戏。",
            $"{_app} requires the original game data. Copy only the games you own and want to play.");
        bool gujian = _page.Layout.Elements.ContainsKey(LauncherLayout.GameButtonPrefix + "gujian3")
            && (!ios || _supportsGujianIOS);
        string? folder = _selectedGame switch
        {
            "pal3" => "PAL3", "pal3a" => "PAL3A", "pal4" => "PAL4",
            "pal5" => "PAL5", "pal5q" => "PAL5Q", "gujian3" when gujian => "GUJIAN3",
            _ => null
        };
        string parent = ios ? "Documents" : "/sdcard/Download";
        string example = folder == null ? parent + "/" : $"{parent}/{folder}/";
        string target = ios
            ? T($"1　存放位置\n请在 {_app} 的 Documents 中为每款游戏创建单独的目录。",
                $"1   Destination\nCreate a folder for each game in the Documents folder of {_app}.")
            : T("1　存放位置\n请在手机内部存储的 Download 下为每款游戏创建单独的目录。不同版本的应用可以共用这些数据。",
                "1   Destination\nCreate a folder for each game under Download in internal storage. All three apps can share these files.");
        target += "\n" + example;
        if (_selectedGame == "gujian3" && !gujian)
            target += T("\n此版本的 iOS 游戏列表不含古剑奇谭三。", "\nGujian 3 is unavailable in this iOS build.");

        var folders = new List<string>();
        void Game(string id, string zh, string en)
        {
            if (!_page.Layout.Elements.ContainsKey(LauncherLayout.GameButtonPrefix + id)) return;
            string entry = T(zh, en);
            if (id == _selectedGame) folders.Insert(0, entry);
            else folders.Add(entry);
        }

        Game("pal3", "仙剑三　PAL3\n复制 basedata、scene、music、movie、snd。检查 basedata/basedata.cpk。",
            "Chinese Paladin 3   PAL3\nCopy basedata, scene, music, movie and snd. Check basedata/basedata.cpk.");
        Game("pal3a", "问情篇　PAL3A\n复制 basedata、scene、music、movie、snd。检查 basedata/basedata.cpk 和 scene/SCN.CPK。",
            "PAL3 Gaiden   PAL3A\nCopy basedata, scene, music, movie and snd. Check basedata/basedata.cpk and scene/SCN.CPK.");
        Game("pal4", "仙剑四　PAL4\n复制整个 gamedata 目录，确认 PAL4/gamedata 下有 script.cpk 和 scenedata.cpk。",
            "Chinese Paladin 4   PAL4\nCopy the entire gamedata folder into PAL4. Check for script.cpk and scenedata.cpk in PAL4/gamedata.");

        void Pal5(bool prequel)
        {
            string video = prequel && ios ? "movie" : "Movie";
            string files = $"Config, Map, Model, Texture, Sound, Music, {video}, script, UI, Mouse, flash";
            string subfolder = prequel ? "PAL5Q" : "PAL5";
            Game(prequel ? "pal5q" : "pal5",
                $"{(prequel ? "仙剑五前传" : "仙剑五")}　{subfolder}\n复制 {files.Replace(", ", "、")}。检查 Config/Data/MapInfo.ini。",
                $"{(prequel ? "PAL5 Prequel" : "Chinese Paladin 5")}   {subfolder}\nCopy {files}. Check Config/Data/MapInfo.ini.");
        }
        Pal5(false);
        Pal5(true);
        if (gujian)
            Game("gujian3", "古剑奇谭三　GUJIAN3\n复制整个 data 目录，检查 data/_index/303.idx 和 data/data000。将已有的本地资源表放在 GUJIAN3/archive-keys.json，与 data 目录同级。若缺少资源表，请报告缺失，勿上传或显示文件内容。",
                "Gujian 3   GUJIAN3\nCopy the entire data folder. Check data/_index/303.idx and data/data000. Place your existing local resource table at GUJIAN3/archive-keys.json, alongside data. Report a missing table. Never upload or print its contents.");
        string games = T("2　游戏目录与必需文件", "2   Game folders and required files") + "\n" + string.Join("\n\n", folders);

        string finish = !ios
            ? T($"3　启动游戏\n若系统提示，请在设置中允许 {_app} 访问所有文件。回到应用选择游戏，点击“开始游戏”。若提示找不到数据，检查权限、文件名大小写和目录是否多套了一层。",
                $"3   Launch\nIf prompted, grant {_app} All files access in Settings. Return to the app, select a game and tap Start Game. If data is missing, check permissions, filename case and extra nested folders.")
            : _canImport
                ? T("3　导入数据\n在“数据文件夹”中选择应用外的共享目录，再点“导入 App 内数据”。卸载前请确认数据已导入并做好备份。",
                    "3   Import data\nOpen Data Folder, choose a shared folder outside the app and tap Import App Data. Verify the import and back up your files before uninstalling.")
                : T("3　选择数据文件夹\n在“文件”中把游戏目录移到应用外的共享目录。回到启动器点“数据文件夹”，选择包含各游戏目录的上一级文件夹。卸载前请备份应用内数据。",
                    "3   Choose a data folder\nIn Files, move the game folders to a shared folder outside the app. Tap Data Folder in the launcher and select the parent folder containing the games. Back up app data before uninstalling.");

        string transfer = ios
            ? T($"提示我解锁设备并信任电脑。用 pymobiledevice3 按 UDID 连接，通过 HouseArrest 的 documents_only 模式访问 {_bundle} 的 Documents。",
                $"Guide me through unlocking the device and trusting the computer. Use pymobiledevice3 with the selected UDID and HouseArrest (documents_only=True) to access Documents in {_bundle}.")
            : T("使用 ADB 时，提示我开启 USB 调试并授权电脑。用 adb devices 确认设备，再用 adb -s 指定序列号。",
                "For ADB transfers, help me enable USB debugging and authorize the computer. Check adb devices and use adb -s with the chosen serial number.");
        string sync = T("电脑端助手操作说明\n请先确认我要传的游戏和目标设备。在各 Steam 库的 steamapps/common 中查找原版数据，找不到再问我。传输前检查剩余空间。",
            "Instructions for a desktop assistant\nConfirm the games and destination device with me. Check steamapps/common in each Steam library before asking for a path. Check free space first.");
        string verify = T("保留路径和大小写，只补缺失或大小不同的文件。不要删除文件或覆盖存档。核对大小并报告复制、跳过和失败数。",
            "Preserve paths and case. Skip files of the same size. Never delete files or overwrite saves. Verify sizes and report copied, skipped and failed counts.");
        return string.Join("\n\n", intro, target, games, finish, sync + " " + transfer + " " + verify);
    }

    public void HandleHelp(string id)
    {
        if (Help == null) return;
        switch (id)
        {
            case "host_help_copy":
                _copy(_prompt);
                Help.Document.SetText(id, T("已复制", "Copied"));
                break;
            case "host_help_switch" when _platform == LauncherPlatform.Desktop:
                ShowPrompt(!_ios);
                break;
            case "host_help_close":
                CloseHelp();
                break;
        }
    }

    public bool CloseHelp()
    {
        if (Help is not { } help) return false;
        Help = null;
        help.Document.Clicked -= HandleHelp;
        help.Dispose();
        return true;
    }

    public void Dispose() => CloseHelp();
}
