using PalUiFramework;
using Pal.UI;
using Pal.UI.Frontend;
using Pal4.Core.Game;
using Pal4.Core.UI;

namespace Pal4.UI.Frontend;

/// <summary>Game-specific navigation on the common pause, save and story pages.
/// A host can supply the retail save browser or use the shared text list.</summary>
public class Pal4MenuPresenter : IDisposable
{
    private const int OriginalRows = MenuLayouts.OriginalRows;
    private static readonly PauseMenuController PauseCommands = new(PauseAction.Diagnostics, PauseAction.MazeExits);
    private readonly Func<string, IUiMenuPage> _mount;
    private readonly Func<(double Width, double Height)> _viewport;
    private readonly Func<string> _stats;
    private readonly Action _cycle;
    private readonly Pal4GameSession? _game;
    private readonly Pal4SlotStore _store;
    private readonly string _dataRoot;
    private readonly Action<string> _report;
    private IUiMenuPage? _ui;
    private Pal4SaveMenuController? _saveController;
    private Pal4SavePage? _savePage;
    private Pal4StoryPage? _storyPage;
    private List<Pal4SaveSlot> _originalSlots = new();
    private int _originalPage;
    private string _storyReturn = "close";
    private string _message = "";
    private bool _visible = true, _disposed;
    public string Page { get; private set; } = "";
    public bool FromTitle => _game == null;
    public bool Visible => _visible && _ui?.IsValid == true;
    public event Action? Closed, ResumeRequested, SettingsRequested, TitleRequested, OriginalSaveRequested;
    public event Action<Pal4SaveSnapshot>? LoadRequested;
    public event Action<Pal4StoryPoint>? StoryPointRequested;
    public event Action? ExitUsed;

    protected Pal4MenuPresenter(Func<string,IUiMenuPage> mount, Func<(double Width,double Height)> viewport,
        string dataRoot, Pal4SlotStore store, Pal4GameSession? game, Func<string> stats, Action cycle, Action<string> report)
    {
        _mount = mount;
        _viewport = viewport;
        _store = store;
        _game = game;
        _dataRoot = dataRoot;
        _stats = stats;
        _cycle = cycle;
        _report = report;
    }

    private UiDocument Show(string name, string json)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(Pal4MenuPresenter));
        var next = _mount(json);
        _ui?.Dispose();
        _ui = next;
        _ui.SetRootVisible(_visible);
        _savePage = null;
        _storyPage = null;
        Page = name;
        return next.Document;
    }

    public void SetVisible(bool visible)
    {
        _visible = visible;
        _ui?.SetRootVisible(visible);
    }

    public void OpenMain()
    {
        var (w,h) = _viewport();
        Show("main",MenuLayouts.GamePause(w,h,stats:false));
        RefreshMainToggles();
    }

    private void RefreshMainToggles()
    {
        if (Page != "main" || _ui == null) return;
        _ui.Document.SetText("pal4_menu_auto", _game?.AutoDialogueEnabled == true ? "自动对话 · 开" : "自动对话 · 关");
        _ui.Document.SetText("pal4_menu_diagnostics", "性能统计 · " + _stats());
        _ui.Document.SetText("pal4_menu_maze", "迷宫出口与剧情点");
    }

    public void OpenSaves()
    {
        var (w,h) = _viewport();
        var controller = new Pal4SaveMenuController(_store.List(), _store.Exists, FromTitle);
        var view = Show("saves",SharedLayouts.BuildSaveMenu(w,h,Pal4SaveMenuController.ManualSlots));
        _saveController = controller;
        _savePage = new(view,controller, () => _game?.CanSave == true, _store.Exists);
        Message("");
    }

    public void OpenStories(string returnTo = "close", bool withMazeExits = false)
    {
        _storyReturn = returnTo;
        _storyPage = new(Show("story",MenuLayouts.Story()), withMazeExits ? _game : null);
    }

    public void OpenOriginalSaves()
    {
        Page = "original";
        _originalPage = 0;
        _message = string.Empty;
        try
        {
            _originalSlots = new List<Pal4SaveSlot>(Pal4SaveFile.Enumerate(_dataRoot));
        }
        catch (Exception error)
        {
            _originalSlots = new List<Pal4SaveSlot>();
            _message = "读取原版存档失败：" + error.Message;
        }
        if (_originalSlots.Count == 0 && string.IsNullOrEmpty(_message))
            _message = "没有找到原版存档（save 目录为空）。";
        BuildOriginals();
    }

    private void BuildOriginals()
    {
        int pages = Math.Max(1, (_originalSlots.Count + OriginalRows - 1) / OriginalRows);
        _originalPage = Math.Clamp(_originalPage, 0, pages - 1);
        var rows = new List<string>();
        for (int row = 0; row < OriginalRows; row++)
        {
            int index = _originalPage * OriginalRows + row;
            if (index >= _originalSlots.Count) break;
            Pal4SaveSlot slot = _originalSlots[index];
            string minutes = $"{slot.PlaySeconds / 60}:{slot.PlaySeconds % 60:00}";
            rows.Add($"#{slot.Index + 1}  {slot.Title}  ·  进度 {slot.Progress}  ·  {minutes}  ·  {slot.Scene}/{slot.Block}");
        }
        var layout = MenuLayouts.OriginalSaves(_originalPage, pages, rows, _message);
        Show("original", layout);
    }

    public void Message(string text)
    {
        _message = text;
        _ui?.Document.SetText(Page == "story" ? "story_error" : "menu_status", text);
    }

    public void Tick()
    {
        if (_ui?.Document.TryConsumeClick(out var action) == true) HandleAction(action);
    }

    public string HandleAction(string action)
    {
        string id = action.Trim().ToLowerInvariant();
        try
        {
            switch (Page)
            {
                case "main": return HandleMain(id);
                case "saves": return HandleSaves(id);
                case "story": return HandleStory(id);
                case "original": return HandleOriginal(id);
                default: return "closed";
            }
        }
        catch (Exception error)
        {
            _report($"[DotNetPal] PAL4 menu '{action}' failed: {error}");
            Message(error.Message);
            return "error";
        }
    }

    private string HandleMain(string id)
    {
        if (id is "back" or "escape")
        {
            if (FromTitle) Closed?.Invoke();
            else ResumeRequested?.Invoke();
            return "ok";
        }
        switch (PauseCommands.Resolve(id))
        {
            case PauseAction.Resume:
                ResumeRequested?.Invoke();
                return "ok";
            case PauseAction.ToggleDialogue:
                if (_game != null) _game.AutoDialogueEnabled = !_game.AutoDialogueEnabled;
                RefreshMainToggles();
                return "ok";
            case PauseAction.Saves:
                OpenSaves();
                return "ok";
            case PauseAction.Stories:
                OpenStories("main");
                return "ok";
            case PauseAction.Settings:
                SettingsRequested?.Invoke();
                return "ok";
            case PauseAction.Title:
                TitleRequested?.Invoke();
                return "ok";
            case PauseAction.Diagnostics:
                _cycle();
                RefreshMainToggles();
                return "ok";
            case PauseAction.MazeExits:
                OpenStories("main", withMazeExits: true);
                return "ok";
            default:
                return "unknown";
        }
    }

    private string HandleSaves(string id)
    {
        if (_savePage == null || _saveController == null) return "no-controller";
        var action = _savePage.Dispatch(id,out string status);
        int slot = _saveController.Selected;
        switch (action)
        {
            case SaveAction.Back:
                if (FromTitle) Closed?.Invoke(); else OpenMain();
                break;
            case SaveAction.OtherSource:
                if (OriginalSaveRequested != null) OriginalSaveRequested(); else OpenOriginalSaves();
                break;
            case SaveAction.Load:
                if (_store.Read(slot) is { } save) LoadRequested?.Invoke(save);
                else { Message("读取存档失败。"); return "failed"; }
                break;
            case SaveAction.Save:
                if (_game?.CanSave != true) { Message("当前状态不能存档。"); return "not-controllable"; }
                var snapshot = _game.CaptureSaveSnapshot();
                if (!_store.Write(slot,snapshot))
                {
                    _savePage.Refresh();
                    Message("写入存档失败，请检查可用空间。");
                    return "failed";
                }
                _saveController.Saved(slot,snapshot);
                _savePage.Refresh(slot);
                Message($"已保存到槽位 {slot}。");
                break;
        }
        return status;
    }

    private string HandleStory(string id)
    {
        switch (_storyPage!.Dispatch(id,out var point,out var exit))
        {
            case StoryAction.Back:
                if (_storyReturn == "saves") OpenSaves();
                else if (_storyReturn == "main") OpenMain();
                else Closed?.Invoke();
                break;
            case StoryAction.Page: break;
            case StoryAction.Select:
                if (exit != null)
                {
                    if (_game?.UseMazeExit(exit) != true) { Message("无法使用该出口。"); return "unavailable"; }
                    ExitUsed?.Invoke();
                    ResumeRequested?.Invoke();
                }
                else if (point != null) StoryPointRequested?.Invoke(point);
                break;
            default: return "unknown";
        }
        return "ok";
    }

    private string HandleOriginal(string id)
    {
        if (id is "back" or "escape")
        {
            OpenSaves();
            return "ok";
        }
        if (id is "orig_prev" or "orig_next")
        {
            int pages = Math.Max(1, (_originalSlots.Count + OriginalRows - 1) / OriginalRows);
            int next = Math.Clamp(_originalPage + (id == "orig_next" ? 1 : -1), 0, pages - 1);
            if (next != _originalPage)
            {
                _originalPage = next;
                BuildOriginals();
            }
            return "ok";
        }
        if (id.StartsWith("orig_", StringComparison.Ordinal) &&
            int.TryParse(id.AsSpan(5), out int row) && (uint)row < OriginalRows)
        {
            int index = _originalPage * OriginalRows + row;
            if (index < 0 || index >= _originalSlots.Count) return "empty";
            Pal4SaveSlot slot = _originalSlots[index];
            var point = new Pal4StoryPoint(
                $"save-{slot.Index}", $"{slot.Title} #{slot.Index + 1}",
                slot.Scene, slot.Block, slot.Progress,
                X: slot.Position.X, Y: slot.Position.Y, Z: slot.Position.Z,
                Angle: slot.Angle, DataBlock: slot.DataBlock);
            StoryPointRequested?.Invoke(point);
            return "ok";
        }
        return "unknown";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _ui?.Dispose();
        _ui = null;
    }
}
