using PalUiFramework;
using Pal.UI;
using Pal.UI.Frontend;
using Pal4.Core.Game;
using Pal4.Core.UI;

namespace Pal4.UI.Frontend;

/// <summary>The UE driver and the standalone menu use the same selection,
/// confirmation, damaged-slot and scrolling behaviour.</summary>
public sealed class Pal4SavePage
{
    private readonly UiDocument _page;
    private readonly Pal4SaveMenuController _controller;
    private readonly SaveListPresenter _rows;
    private readonly Func<bool> _canSave;
    private readonly Func<int,bool> _exists;
    public int RowWrites => _rows.RowWrites;

    public Pal4SavePage(UiDocument page, Pal4SaveMenuController controller, Func<bool> canSave, Func<int,bool> exists)
    {
        _page = page;
        _controller = controller;
        _canSave = canSave;
        _exists = exists;
        _rows = new(page, Pal4SaveMenuController.ManualSlots, slot => controller.GetSlotInfo(slot,canSave()));
        page.SetVisible("saves_original",controller.ShowOriginalSaves);
        Refresh();
    }

    public void Refresh(int? written = null) => _rows.Refresh(_controller.Selected, written, _controller.Confirming);

    public SaveAction Dispatch(string id, out string status)
    {
        string token = id.ToLowerInvariant() switch
        {
            "saves_prev" => "save_scroll_up", "saves_next" => "save_scroll_down", _ => id
        };
        var action = _controller.Dispatch(token, _canSave());
        status = "ok";
        int slot = _controller.Selected;
        switch (action)
        {
            case SaveAction.ScrollUp:
            case SaveAction.ScrollDown: _rows.Scroll(action == SaveAction.ScrollUp); break;
            case SaveAction.Load:
            case SaveAction.Selected:
                Refresh();
                _page.SetText("menu_status", "");
                break;
            case SaveAction.Empty:
                Refresh();
                _page.SetText("menu_status", _exists(slot) ? "存档损坏或不兼容。" : "该槽位没有存档。");
                status = "empty";
                break;
            case SaveAction.ReadOnly:
                _page.SetText("menu_status", "当前状态不能存档。");
                status = "read-only";
                break;
            case SaveAction.Confirm:
                Refresh();
                _page.SetText("menu_status", $"再次点击确认覆盖槽位 {slot}。");
                status = "confirm";
                break;
            case SaveAction.OtherSource when !_controller.ShowOriginalSaves:
                status = "unavailable";
                return SaveAction.Unknown;
            case SaveAction.Unknown: status = "unknown"; break;
        }
        return action;
    }
}

public sealed class Pal4StoryPage
{
    private readonly UiDocument _page;
    private readonly StoryMenuController _pages = new();
    private readonly List<(string Label, Pal4StoryPoint? Point, Pal4MazeExit? Exit)> _options = new();

    public Pal4StoryPage(UiDocument page, Pal4GameSession? maze = null)
    {
        _page = page;
        if (maze != null)
            foreach (var exit in maze.FindMazeExits())
                _options.Add(($"迷宫出口 · {exit.Scene}/{exit.Block}", null, exit));
        var points = Pal4StoryPoints.All.Count > 0 ? Pal4StoryPoints.All : Pal4StoryPoints.Candidates;
        foreach (var point in points) _options.Add((point.Label, point, null));
        page.SetText("story_title", maze == null ? "选择剧情点" : "迷宫出口与剧情点");
        page.SetText("story_error","从所选阶段开始，未保存的进度将丢失。");
        Refresh();
    }

    private void Refresh() => MenuPresenter.Story(_page, _pages.Current(_options.Count), row =>
    {
        int index = _pages.Index(row, _options.Count);
        return index < 0 ? null : _options[index].Label;
    });

    public StoryAction Dispatch(string id, out Pal4StoryPoint? point, out Pal4MazeExit? exit)
    {
        var action = _pages.Dispatch(id, _options.Count, out int index);
        if (action == StoryAction.Page) Refresh();
        point = index >= 0 ? _options[index].Point : null;
        exit = index >= 0 ? _options[index].Exit : null;
        return action;
    }
}
