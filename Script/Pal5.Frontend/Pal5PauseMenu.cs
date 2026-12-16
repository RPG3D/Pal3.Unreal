namespace ManagedSharpDemo;

using Pal.UI;
using Pal5.Runtime;
using UnrealSharp.RuntimeWidgetLayout;

// Reuse PAL4's staged layouts and controls without loading its game module.
internal sealed class Pal5PauseMenu(Pal5StoryController story, bool fromTitle) : IDisposable
{
    public Pal5MenuController Controller { get; } = new(story, fromTitle);
    private URuntimeJsonWidget? _widget;
    private PresentationMenu? _presentation;
    public string Page { get; private set; } = "";
    private SaveMenuView? _saveView;
    private StoryMenuView? _storyView;
    private int _previousWrites;
    private string? _message;
    public int RowWrites => _previousWrites + (_saveView?.RowWrites ?? 0);
    public int PageRefreshes { get; private set; }

    private void Show(string page, URuntimeJsonWidget? widget)
    {
        if (widget == null) throw new InvalidOperationException("无法打开菜单。");
        Dispose();
        Page = page;
        _message = null;
        _widget = widget;
    }

    public void Main()
    {
        Show("main", MenuLayouts.Create("Pal4GameMenu.xml", "Pal4GameMenuTheme.json", 140));
        RefreshToggles();
        _widget!.SetElementText("pal4_menu_maze", "返回游戏列表");
    }

    public void RefreshToggles()
    {
        _widget!.SetElementText("pal4_menu_auto", story.AutoDialogue ? "自动对话 · 开" : "自动对话 · 关");
        _widget.SetElementText("pal4_menu_diagnostics", story.AutoStory ? "自动剧情（调试） · 开" : "自动剧情（调试） · 关");
    }

    public void Settings(AudioLevels audio, Action changed, PalTouchStick stick)
    {
        var menu = PresentationMenu.TryCreate(audio, changed, stick)
            ?? throw new InvalidOperationException("无法打开表现设置。");
        Dispose();
        _presentation = menu;
        Page = "settings";
    }

    public void Stories()
    {
        Show("story", StoryMenuView.Create(220));
        _storyView = new StoryMenuView(_widget!);
        ShowStoryPage();
    }

    public void ShowStoryPage()
    {
        if (!_storyView!.Refresh(Controller.CurrentPage, row => Controller.GetStoryRow(row)?.Label)) return;
        PageRefreshes++;
        Message("从所选阶段开始，未保存的进度将丢失。");
    }

    public void Saves()
    {
        Controller.OpenSaves();
        Show("saves", SaveMenuView.Create(Pal5SaveSlots.ManualSlots, 220));
        _saveView = new SaveMenuView(_widget!, Pal5SaveSlots.ManualSlots, Controller.GetSlotInfo);
        _widget!.SetElementText("saves_original", "剧情点");
        ShowSelection();
    }

    public void ShowSelection(bool saved = false)
    {
        _saveView!.Refresh(Controller.Selected, saved ? Controller.Selected : null);
        Message(saved ? "已保存。" : "");
    }

    public void Message(string text)
    {
        if (_message == text || _widget == null) return;
        _widget.SetElementText(Page == "story" ? "story_error" : "menu_status", text);
        _message = text;
    }

    public string? Click()
    {
        if (_presentation != null) return _presentation.TryConsumeAction(out string action) ? action : null;
        return _widget != null && _widget.ConsumeClickedButton(out var id) ? id.ToString() : null;
    }

    public string PresentationAction(string action) =>
        _presentation!.HandleAction(action) ?? "unknown";

    public void Scroll(bool up) => _saveView!.Scroll(up);

    public void Dispose()
    {
        _previousWrites = RowWrites;
        _saveView = null;
        _storyView = null;
        _presentation?.Dispose();
        _presentation = null;
        if (_widget != null) URuntimeJsonWidgetLibrary.RemoveJsonWidget(_widget);
        _widget = null;
    }
}
