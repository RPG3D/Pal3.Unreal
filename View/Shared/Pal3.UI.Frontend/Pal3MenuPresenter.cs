using PalUiFramework;
using Pal.UI;
using Pal.UI.Frontend;
using Pal3.Core.Command;
using Pal3.Runtime;

namespace Pal3.UI.Frontend;

/// <summary>The two PAL3 editions use different archive paths but the same area/room navigation.</summary>
public sealed class ScenePicker
{
    private readonly (string City,string Scene)[] _entries;
    private readonly Dictionary<string,string> _names = new(StringComparer.OrdinalIgnoreCase);
    public string? Area { get; private set; }

    public ScenePicker((string City,string Scene)[] entries, IEnumerable<(string cpkName,string sceneName)> names)
    {
        _entries = entries;
        foreach (var (file,title) in names)
            if (!string.IsNullOrWhiteSpace(title)) _names[Path.GetFileNameWithoutExtension(file)] = title;
    }

    public void Reset() => Area = null;

    public bool EnterArea(string id)
    {
        if (Area != null || !id.StartsWith("area_",StringComparison.OrdinalIgnoreCase)) return false;
        string city = id[5..].ToLowerInvariant();
        if (!_entries.Any(e => e.City == city)) return false;
        Area = city;
        return true;
    }

    public bool TryGetRoom(string id, out (string City,string Scene) room)
    {
        room = default;
        if (Area == null || !id.StartsWith("scene_",StringComparison.OrdinalIgnoreCase)) return false;
        room = (Area, id[6..].ToLowerInvariant());
        return _entries.Contains(room);
    }

    public string Build()
    {
        string Label(string city) => _names.TryGetValue(city,out var name) ? name : city.ToUpperInvariant();
        string title = Area == null ? "切换场景" : "切换场景 · " + Label(Area);
        var choices = Area == null
            ? _entries.Select(e => e.City).Distinct().OrderBy(c => c.StartsWith("q",StringComparison.Ordinal) ? 0 : 1)
                .ThenBy(c => c,StringComparer.Ordinal).Select(city => ("area_" + city, Label(city))).ToArray()
            : _entries.Where(e => e.City == Area).Select(e => ("scene_" + e.Scene,e.Scene.ToUpperInvariant())).ToArray();
        return MenuLayouts.Travel(title, choices, "scene_back", "返回", "没有可切换的场景",
            new System.Text.Json.Nodes.JsonObject { ["Tab"]="menu_tab", ["Escape"]="menu_escape" });
    }
}

/// <summary>Title and pause subpages share one input queue. A failed save or
/// invalid destination leaves the original page and its selection available.</summary>
public class Pal3MenuPresenter : IDisposable
{
    private readonly Func<string,IUiMenuPage> _mount;
    private readonly Func<(double Width,double Height)> _viewport;
    private readonly Func<ScenePicker> _scenes;
    // The launcher and all PAL3 pages use the simplified titles supported
    // by the bundled UI face. Leave the original profile metadata intact.
    public static string GameTitle(bool sideStory) => sideStory ? "仙剑奇侠传三外传 · 问情篇" : "仙剑奇侠传三";

    private readonly string _title;
    private readonly string[] _stories;
    private readonly bool _fromTitle;
    private readonly SaveMenuController _saves;
    private readonly StoryMenuController _pages = new();
    private readonly Pal3Session _session;
    private readonly Pal3SaveSlots _slots;
    private readonly Func<IEnumerable<ICommand>> _capture;
    private readonly Func<string> _stats;
    private readonly Action _cycle;
    private IUiMenuPage? _host;
    private SaveListPresenter? _rows;
    private ScenePicker? _picker;
    private bool _disposed;
    public string Page { get; private set; } = "";
    public UiDocument? Current => _host?.Document;

    public event Action? Closed, ResumeRequested, SettingsRequested, TitleRequested, ExitHostRequested, QuitRequested;
    public event Action<string>? CheckpointRequested, LoadRequested;
    public event Action<string,string>? SceneRequested;

    public Pal3MenuPresenter(Func<string,IUiMenuPage> mount, Func<(double Width,double Height)> viewport,
        Pal3Session session, Pal3SaveSlots slots, Func<ScenePicker> scenes, bool fromTitle,
        Func<IEnumerable<ICommand>> capture, Func<string> stats, Action cycle)
    {
        _mount = mount;
        _viewport = viewport;
        _session = session;
        _title = GameTitle(session.Profile.IsPal3A);
        _stories = session.Stories.Labels;
        _scenes = scenes;
        _fromTitle = fromTitle;
        _slots = slots;
        _saves = new(Pal3SaveSlots.ManualCount);
        _capture = capture;
        _stats = stats;
        _cycle = cycle;
    }

    private UiDocument Show(string page, string json)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(Pal3MenuPresenter));
        var host = _mount(json);
        _host?.Dispose();
        _host = host;
        _rows = null;
        Page = page;
        return host.Document;
    }

    public void SetVisible(bool visible) => _host?.SetRootVisible(visible);
    public void Message(string text) => Current?.SetText(Page == "story" ? "story_error" : "menu_status", text);

    public void OpenMain()
    {
        var (w,h) = _viewport();
        Show("main",MenuLayouts.Pause(_title,AutoDialogue,_fromTitle,"性能统计 · " + _stats(),true,w,h));
    }

    public void OpenStory()
    {
        _pages.Reset();
        Show("story", MenuLayouts.Story());
        RefreshStory();
    }

    private void RefreshStory() => MenuPresenter.Story(Current!, _pages.Current(_stories.Length), row =>
    {
        int index = _pages.Index(row, _stories.Length);
        return index < 0 ? null : _stories[index].Replace("\n\n"," · ").Replace('\n',' ');
    });

    public void OpenSaves()
    {
        var (w,h) = _viewport();
        var page = Show("saves",MenuLayouts.Pal3Saves(_saves.ManualSlots,w,h));
        _saves.Select(_saves.Selected);
        _rows = new(page, _saves.ManualSlots, Slot);
        _rows.Refresh(_saves.Selected);
    }

    private bool AutoDialogue
    {
        get => _session.Story?.Dialogue.AutoAdvance == true;
        set { if (_session.Story != null) _session.Story.Dialogue.AutoAdvance = value; }
    }

    private bool CanWrite => !_fromTitle && _session.Story?.CanSave == true;

    private SaveSlotInfo Slot(int index)
    {
        DateTime? time = _slots.Exists(index) ? _slots.LastWriteTime(index) : null;
        return new SaveSlotInfo(index, index == 0 ? "自动存档" : $"存档 {index:00}",
            time?.ToString("yyyy.MM.dd HH:mm") ?? "空", index == _saves.Selected, time != null,
            _saves.CanWrite(index,CanWrite), index == 0 ? "自动存档不可手动覆盖" :
            _fromTitle ? "进入游戏后可存档" : "角色可操作时可存档",
            DetailText: time.HasValue ? $"最后写入 {time:yyyy.MM.dd HH:mm}" : "空存档");
    }

    public void OpenScenes()
    {
        _picker ??= _scenes();
        _picker.Reset();
        Show("scenes", _picker.Build());
    }

    public void Tick()
    {
        if (Current?.TryConsumeClick(out string id) == true) HandleAction(id);
    }

    public string HandleAction(string action)
    {
        if (_disposed) return "closed";
        string id = action.Trim().ToLowerInvariant();
        if (id is "menu_tab" or "tab" or "resume")
        {
            if (_fromTitle) Closed?.Invoke(); else ResumeRequested?.Invoke();
            return "ok";
        }
        if (id is "back" or "escape" or "menu_escape" or "saves_back" or "save_close" or "story_close" or "story_back" or "scene_back")
        {
            if (Page == "scenes" && _picker?.Area != null) OpenScenes();
            else if (_fromTitle) Closed?.Invoke();
            else if (Page == "main") ResumeRequested?.Invoke();
            else OpenMain();
            return "ok";
        }

        try
        {
            switch (Page)
            {
                case "saves": return HandleSave(id);
                case "scenes":
                    if (_picker!.EnterArea(id)) Show("scenes",_picker.Build());
                    else if (_picker.TryGetRoom(id,out var room)) SceneRequested?.Invoke(room.City,room.Scene);
                    else return "unknown";
                    break;
                case "story":
                    var result = _pages.Dispatch(id,_stories.Length,out int index);
                    if (result == StoryAction.Page) RefreshStory();
                    else if (result == StoryAction.Select) CheckpointRequested?.Invoke(_stories[index]);
                    else return "unknown";
                    break;
                case "main":
                    switch (id)
                    {
                        case "auto": AutoDialogue = !AutoDialogue; Current!.SetText("auto",AutoDialogue ? "自动对话 · 开" : "自动对话 · 关"); break;
                        case "stats": _cycle(); Current!.SetText("stats","性能统计 · " + _stats()); break;
                        case "saves": OpenSaves(); break;
                        case "story": OpenStory(); break;
                        case "scene" or "scenes": OpenScenes(); break;
                        case "presentation": SettingsRequested?.Invoke(); break;
                        case "mainmenu": TitleRequested?.Invoke(); break;
                        case "exit_host": ExitHostRequested?.Invoke(); break;
                        case "quit": QuitRequested?.Invoke(); break;
                        default: return "unknown";
                    }
                    break;
                default: return "closed";
            }
            return "ok";
        }
        catch (Exception e) when (e is not OutOfMemoryException && !_disposed)
        {
            Message("操作失败：" + e.GetBaseException().Message);
            return "failed";
        }
    }

    private string HandleSave(string id)
    {
        if (id is "saves_prev" or "saves_next") id = id == "saves_prev" ? "save_scroll_up" : "save_scroll_down";
        int slot = _saves.Selected;
        var action = _saves.Dispatch(id, CanWrite, id == "load_selected" && _slots.Exists(slot),
            _slots.Exists);
        switch (action)
        {
            case SaveAction.Selected:
                _rows!.Refresh(_saves.Selected);
                Message("");
                break;
            case SaveAction.ScrollUp: _rows!.Scroll(true); break;
            case SaveAction.ScrollDown: _rows!.Scroll(false); break;
            case SaveAction.Empty: Message("该槽位没有存档。"); return "empty";
            case SaveAction.Load:
                var text = _slots.Read(slot);
                if (string.IsNullOrWhiteSpace(text)) throw new InvalidDataException("存档内容为空。");
                LoadRequested?.Invoke(text);
                break;
            case SaveAction.ReadOnly: Message("当前槽位不可写入。"); return "read-only";
            case SaveAction.Confirm:
                _rows!.Refresh(slot,confirming:true);
                Message($"再次点击确认覆盖存档 {slot:00}。");
                return "confirm";
            case SaveAction.Save:
                try { _slots.Write(slot, _capture() ?? throw new InvalidOperationException("当前状态不能存档。")); }
                finally { _rows!.Refresh(slot,slot); }
                Message($"已保存到槽位 {slot:00}。");
                break;
            default: return "unknown";
        }
        return "ok";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _host?.Dispose();
        _host = null;
        _rows = null;
    }
}
