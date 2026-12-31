using PalUiFramework;
using Pal.UI;
using Pal.UI.Frontend;
using Pal5.Runtime;

namespace Pal5.UI.Frontend;

/// <summary>PAL5 and PAL5Q share page ownership, input, redraws and transitions.
/// Hosts only mount the page and act on commands that affect the running game.</summary>
public class Pal5PausePresenter : IDisposable
{
    private readonly Pal5StoryController _story;
    private readonly Func<string, int, UiInteraction, IUiSurface> _mount;
    private readonly Func<(double Width, double Height)> _viewport;
    private readonly Func<string> _stats;
    private readonly Action _cycle;
    private readonly Func<string,string,string> _text;
    private readonly int _layer;
    private IUiSurface? _ui, _practice;
    private SaveListPresenter? _slots;
    private StoryPageInfo? _shown;
    private int _writes;
    public int RowWrites => _writes + (_slots?.RowWrites ?? 0);
    public int PageRefreshes { get; private set; }
    public bool FromTitle { get; }
    public Pal5MenuController Controller { get; }
    public string Page { get; protected set; } = "";
    public UiDocument? Current => _ui?.Document;

    protected Pal5PausePresenter(Pal5StoryController story, bool fromTitle,
        Func<string,int,UiInteraction,IUiSurface> mount, Func<(double Width,double Height)> viewport,
        Func<string> stats, Action cycle, int layer = 140, Func<string,string,string>? text = null)
    {
        _story = story;
        FromTitle = fromTitle;
        Controller = new(story, fromTitle);
        _mount = mount;
        _viewport = viewport;
        _stats = stats;
        _cycle = cycle;
        _layer = layer;
        _text = text ?? ((_, fallback) => fallback);
    }

    private UiDocument Show(string name, string json)
    {
        var next = _mount(json, name == "main" ? _layer : _layer + 80, UiInteraction.Modal);
        DisposePage();
        _ui = next;
        Page = name;
        return next.Document;
    }

    public void Main()
    {
        var (width,height) = _viewport();
        var page = Show("main", MenuLayouts.GamePause(width,height));
        if (!FromTitle && _story.InteractiveBattles)
            _practice = _mount(SharedLayouts.Read("Pal5", "Pal5Practice.json"), _layer+1, UiInteraction.Overlay);
        page.SetText("pal4_menu_maze", _text("host.back_to_list","返回游戏列表"));
        RefreshToggles();
    }

    public void RefreshToggles()
    {
        if (Page != "main" || Current is not { } view) return;
        _practice?.Document.SetVisible("battle_practice",_story.CanPractice);
        view.SetText("pal4_menu_auto", _story.AutoDialogue ? _text("pal4.menu.auto_on","自动对话 · 开")
            : _text("pal4.menu.auto_off","自动对话 · 关"));
        view.SetText("pal4_menu_diagnostics", _story.AutoStory ? _text("menu.story_auto_on","自动剧情（调试） · 开")
            : _text("menu.story_auto_off","自动剧情（调试） · 关"));
        view.SetText(MenuLayouts.StatsId, "性能统计 · " + _stats());
    }

    public void Stories()
    {
        Show("story", MenuLayouts.Story());
        ShowStoryPage();
    }

    public void ShowStoryPage()
    {
        if (Page != "story" || Current is not { } view || _shown == Controller.CurrentPage) return;
        MenuPresenter.Story(view, Controller.CurrentPage, row => Controller.GetStoryRow(row)?.Label);
        _shown = Controller.CurrentPage;
        PageRefreshes++;
        Message("从所选阶段开始，未保存的进度将丢失。");
    }

    public void Saves()
    {
        Controller.OpenSaves();
        var (width,height) = _viewport();
        var view = Show("saves", SharedLayouts.BuildSaveMenu(width,height,Pal5SaveSlots.ManualSlots));
        _slots = new SaveListPresenter(view, Pal5SaveSlots.ManualSlots, Controller.GetSlotInfo);
        view.SetText("saves_original", "剧情点");
        ShowSelection();
    }

    public void ShowSelection(bool saved = false)
    {
        _slots?.Refresh(Controller.Selected, saved ? Controller.Selected : null, Controller.Confirming);
        Message(saved ? "已保存。" : "");
    }

    public void Scroll(bool up) => _slots?.Scroll(up);
    public void Message(string text) => Current?.SetText(Page == "story" ? "story_error" : "menu_status", text);
    public bool TryShortcut(string key) => Current?.TryShortcut(key) == true;

    public bool ConsumeClicked(out string action)
    {
        action = "";
        _practice?.PumpInput();
        _ui?.PumpInput();
        return _practice?.Document.TryConsumeClick(out action) == true || Current?.TryConsumeClick(out action) == true;
    }

    public Pal5MenuResult Dispatch(string action)
    {
        action = action.Trim().ToLowerInvariant();
        if (Page == "main" && action is MenuLayouts.StatsId or "godot_menu_stats" or "unity_menu_stats")
        {
            _cycle();
            RefreshToggles();
            return new(Pal5MenuAction.Toggles);
        }
        if (Page == "saves") action = action switch
        {
            "saves_prev" => "save_scroll_up", "saves_next" => "save_scroll_down",
            "pal4_menu_story" => "saves_original", _ => action
        };
        var result = Controller.Dispatch(Page, action);
        switch (result.Action)
        {
            case Pal5MenuAction.Main: Main(); break;
            case Pal5MenuAction.Toggles: RefreshToggles(); break;
            case Pal5MenuAction.Stories: Stories(); break;
            case Pal5MenuAction.StoryPage: ShowStoryPage(); break;
            case Pal5MenuAction.Saves: Saves(); break;
            case Pal5MenuAction.Selection: ShowSelection(); break;
            case Pal5MenuAction.ScrollUp: Scroll(true); break;
            case Pal5MenuAction.ScrollDown: Scroll(false); break;
            case Pal5MenuAction.Confirm:
                ShowSelection();
                Message("再次点击确认覆盖当前槽位。");
                break;
            case Pal5MenuAction.Saved: ShowSelection(true); break;
            case Pal5MenuAction.None:
                Message(result.Status switch
                {
                    "empty" => "存档不存在。", "read-only" => "当前状态不可存档。", _ => "无法执行该操作。"
                });
                break;
        }
        return result;
    }

    public virtual void DisposePage()
    {
        _writes = RowWrites;
        _slots = null;
        _shown = null;
        _practice?.Dispose();
        _practice = null;
        _ui?.Dispose();
        _ui = null;
    }

    public void Dispose() => DisposePage();
}
