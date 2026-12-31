using Pal.UI;
using Pal5.Core.Game;

namespace Pal5.Runtime;

public enum Pal5MenuAction
{
    None, Main, Close, Settings, Presentation, Title, Launcher, Toggles, Practice,
    Saves, Selection, ScrollUp, ScrollDown, Confirm, Saved, Load, Stories, StoryPage, StartStory
}

public readonly record struct Pal5MenuResult(Pal5MenuAction Action, string Status = "ok",
    Pal5Save? Save = null, Pal5StoryPoint? Point = null);

/// <summary>Pause and title menus use the same actions, regardless of the widget toolkit.</summary>
public sealed class Pal5MenuController(Pal5StoryController story, bool fromTitle)
{
    private static readonly PauseMenuController PauseCommands = new(PauseAction.AutoStory, PauseAction.Launcher);
    private readonly Dictionary<int, Pal5Save?> _entries = new();
    private readonly SaveMenuController _saves = new(Pal5SaveSlots.ManualSlots);
    private readonly StoryMenuController _stories = new();
    private Pal5SaveSlots Slots => story.Saves;
    public IReadOnlyDictionary<int, Pal5Save?> Entries => _entries;
    public IReadOnlyList<Pal5StoryPoint> Points => story.Data.StorySnapshots;
    public const int StoryRows = StoryMenuController.Rows;
    public int StoryPage => _stories.Page;
    public int StoryPages => CurrentPage.Count;
    public int Selected => _saves.Selected;
    public bool Confirming => _saves.Confirming;
    public bool Writable => CanWrite(Selected);

    public SaveSlotInfo GetSlotInfo(int slot)
    {
        if (slot is < 0 or > Pal5SaveSlots.ManualSlots) throw new ArgumentOutOfRangeException(nameof(slot));
        string title = slot == 0 ? "自动存档" : $"存档 {slot:00}";
        string detail = !_entries.TryGetValue(slot, out var save) ? "空" :
            save == null ? "损坏或不兼容" : Slots.Describe(save);
        bool writable = CanWrite(slot);
        string hint = writable ? "" : slot == 0 ? "自动存档只读" : "自由移动时可存档";
        return new(slot, title, detail, slot == Selected, save != null, writable, hint);
    }

    private bool CanWrite(int slot) => _saves.CanWrite(slot, !fromTitle && story.CanSave);

    public StoryPageInfo CurrentPage => _stories.Current(Points.Count);

    public Pal5StoryPoint? GetStoryRow(int row)
    {
        int index = _stories.Index(row, Points.Count);
        return index < 0 ? null : Points[index];
    }

    public void OpenSaves()
    {
        _entries.Clear();
        for (int i = 0; i <= Pal5SaveSlots.ManualSlots; i++)
        {
            if (!Slots.Exists(i)) continue;
            try { _entries[i] = Slots.Read(i); }
            catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException)
            {
                _entries[i] = null;
            }
        }
        _saves.Select(SaveMenuController.AutoSlot);
    }

    // The view supplies the currently displayed page so a failed layout load
    // cannot move the controller ahead of the UI.
    public Pal5MenuResult Dispatch(string page, string id)
    {
        string action = id.ToLowerInvariant();
        var command = PauseCommands.Resolve(action);
        if (command == PauseAction.CloseSettings || action is "back" or "save_close" or "saves_back" or "story_close")
        {
            if (fromTitle && page == "story") return new(Pal5MenuAction.Saves);
            return new(fromTitle || page == "main" ? Pal5MenuAction.Close : Pal5MenuAction.Main);
        }
        if (command == PauseAction.Resume) return new(Pal5MenuAction.Close);
        switch (page)
        {
            case "main":
                if (!fromTitle && action == "battle_practice")
                    return story.Practice() ? new(Pal5MenuAction.Practice) : new(Pal5MenuAction.None, "unavailable");
                switch (command)
                {
                    case PauseAction.ToggleDialogue:
                        story.AutoDialogue = !story.AutoDialogue;
                        return new(Pal5MenuAction.Toggles);
                    case PauseAction.AutoStory:
                        story.SetAutoStory(!story.AutoStory);
                        return new(Pal5MenuAction.Toggles);
                    case PauseAction.Saves: return new(Pal5MenuAction.Saves);
                    case PauseAction.Stories: return OpenStories();
                    case PauseAction.Settings: return new(Pal5MenuAction.Settings);
                    case PauseAction.Launcher: return new(Pal5MenuAction.Launcher);
                    case PauseAction.Title: return new(Pal5MenuAction.Title);
                }
                break;
            case "settings": return new(Pal5MenuAction.Presentation);
            case "saves": return DispatchSave(action);
            case "story":
                switch (_stories.Dispatch(action, Points.Count, out int index))
                {
                    case StoryAction.Page: return new(Pal5MenuAction.StoryPage);
                    case StoryAction.Select: return new(Pal5MenuAction.StartStory, Point: Points[index]);
                }
                break;
        }
        return new(Pal5MenuAction.None, "unknown");
    }

    private Pal5MenuResult OpenStories()
    {
        _stories.Reset();
        return new(Pal5MenuAction.Stories);
    }

    private Pal5MenuResult DispatchSave(string action)
    {
        bool canLoad = _entries.GetValueOrDefault(Selected) != null;
        switch (_saves.Dispatch(action, !fromTitle && story.CanSave, canLoad, Slots.Exists))
        {
            case SaveAction.Selected: return new(Pal5MenuAction.Selection);
            case SaveAction.OtherSource: return OpenStories();
            case SaveAction.ScrollUp: return new(Pal5MenuAction.ScrollUp);
            case SaveAction.ScrollDown: return new(Pal5MenuAction.ScrollDown);
            case SaveAction.Empty: return new(Pal5MenuAction.None, "empty");
            case SaveAction.Load: return new(Pal5MenuAction.Load, Save: Slots.Read(Selected));
            case SaveAction.ReadOnly: return new(Pal5MenuAction.None, "read-only");
            case SaveAction.Confirm: return new(Pal5MenuAction.Confirm, "confirm");
            case SaveAction.Save:
                var save = story.Director.CaptureSave();
                Slots.Write(Selected, save);
                _entries[Selected] = save;
                return new(Pal5MenuAction.Saved);
            default: return new(Pal5MenuAction.None, "unknown");
        }
    }
}
