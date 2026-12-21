namespace ManagedSharpDemo;

using Pal.UI;
using Pal5.Runtime;
using UnrealSharp.RuntimeWidgetLayout;

internal sealed class Pal5PauseMenu(Pal5StoryController story, bool fromTitle) : IDisposable
{
    public Pal5MenuController Controller { get; } = new(story, fromTitle);
    private URuntimeJsonWidget? _widget;
    private URuntimeJsonWidget? _practice;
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
        Show("main", MenuLayouts.CreatePause(140));
        if (!fromTitle && story.InteractiveBattles)
            _practice = URuntimeJsonWidgetLibrary.CreateJsonWidgetFromFile(
                "Script/Pal5.Frontend/Layouts/Pal5Practice.json", 141, true);
        RefreshToggles();
        MenuLayouts.SetLabel(_widget!, "pal4_menu_maze", "host.back_to_list", "返回游戏列表");
    }

    public void RefreshToggles()
    {
        _practice?.SetElementVisible("battle_practice", story.CanPractice);
        MenuLayouts.SetAutoDialogue(_widget!, story.AutoDialogue);
        MenuLayouts.SetLabel(_widget!, "pal4_menu_diagnostics", story.AutoStory ? "menu.story_auto_on" : "menu.story_auto_off",
            story.AutoStory ? "自动剧情（调试） · 开" : "自动剧情（调试） · 关");
        MenuLayouts.SetPerfStats(_widget!);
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
        if (_practice != null && _practice.ConsumeClickedButton(out var practice)) return practice.ToString();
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
        if (_practice != null) URuntimeJsonWidgetLibrary.RemoveJsonWidget(_practice);
        _practice = null;
        if (_widget != null) URuntimeJsonWidgetLibrary.RemoveJsonWidget(_widget);
        _widget = null;
    }
}
