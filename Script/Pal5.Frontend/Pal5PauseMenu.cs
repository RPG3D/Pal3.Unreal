namespace ManagedSharpDemo;

using Pal4.Core.Game;
using Pal5.Core.Game;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.SharpDemo;
using UnrealSharp.UMG;

// Reuse PAL4's staged layouts and controls without loading its game module.
internal sealed class Pal5PauseMenu(Pal5SaveStore store, IReadOnlyList<Pal5StoryPoint> points,
    bool fromTitle, bool canSave) : IDisposable
{
    private const string Layouts = "Script/Pal4.Frontend/Layouts/";
    private URuntimeJsonWidget? _widget;
    private Pal4PresentationMenu? _presentation;
    private readonly Dictionary<int, Pal5Save?> _entries = new();
    private const int StoryRows = 8;
    private int _storyPage;
    private int _selected;
    private bool _confirm;
    public string Page { get; private set; } = "";
    public bool FromTitle => fromTitle;

    private void Show(string page, URuntimeJsonWidget? widget)
    {
        if (widget == null) throw new InvalidOperationException("无法打开菜单。");
        Dispose();
        Page = page;
        _widget = widget;
    }

    public void Main(bool autoDialogue, bool autoStory)
    {
        var folder = Path.Combine(UProjectFileLibrary.ProjectDirectory, Layouts);
        if (!UProjectFileLibrary.ReadText(Path.Combine(folder, "Pal4GameMenu.xml"), out string xml) ||
            !UProjectFileLibrary.ReadText(Path.Combine(folder, "Pal4GameMenuTheme.json"), out string theme))
            throw new IOException("游戏菜单布局缺失。");
        var size = UWidgetLayoutLibrary.ViewportSize;
        double dpi = Math.Max(0.001, UWidgetLayoutLibrary.ViewportScale);
        string layout = CeguiLayoutTranslator.Translate(xml, theme, size.X / dpi, size.Y / dpi);
        Show("main", URuntimeJsonWidgetLibrary.CreateJsonWidget(layout, 140));
        RefreshToggles(autoDialogue, autoStory);
        _widget!.SetElementText("pal4_menu_maze", "返回游戏列表");
    }

    public void RefreshToggles(bool dialogue, bool story)
    {
        _widget!.SetElementText("pal4_menu_auto", dialogue ? "自动对话 · 开" : "自动对话 · 关");
        _widget.SetElementText("pal4_menu_diagnostics", story ? "自动剧情（调试） · 开" : "自动剧情（调试） · 关");
    }

    public void Settings(Pal4AudioSettings audio, Action changed, Pal4TouchStick stick)
    {
        var menu = Pal4PresentationMenu.TryCreate(audio, changed, stick)
            ?? throw new InvalidOperationException("无法打开表现设置。");
        Dispose();
        _presentation = menu;
        Page = "settings";
    }

    public void Stories()
    {
        Show("story", URuntimeJsonWidgetLibrary.CreateJsonWidgetFromFile(Layouts + "Pal4StoryMenu.json", 220, true));
        _widget!.SetElementText("story_title", "选择剧情点");
        ShowStoryPage(0);
    }

    public Pal5StoryPoint? StoryAction(string action)
    {
        if (action == "story_prev") ShowStoryPage(_storyPage - 1);
        else if (action == "story_next") ShowStoryPage(_storyPage + 1);
        else if (action.StartsWith("story_", StringComparison.Ordinal) &&
                 int.TryParse(action.AsSpan(6), out int row) && row is >= 0 and < StoryRows)
        {
            int index = _storyPage * StoryRows + row;
            if (index < points.Count) return points[index];
        }
        return null;
    }

    private void ShowStoryPage(int page)
    {
        int pages = Math.Max(1, (points.Count + StoryRows - 1) / StoryRows);
        _storyPage = Math.Clamp(page, 0, pages - 1);
        _widget!.SetElementText("story_page", $"{_storyPage + 1}/{pages}");
        _widget.SetElementVisible("story_prev", _storyPage > 0);
        _widget.SetElementVisible("story_next", _storyPage + 1 < pages);
        for (int i = 0; i < StoryRows; i++)
        {
            int index = _storyPage * StoryRows + i;
            _widget.SetElementVisible($"story_{i}", index < points.Count);
            if (index < points.Count) _widget.SetElementText($"story_{i}", points[index].Label);
        }
        Message("从所选阶段开始，未保存的进度将丢失。");
    }

    public void Saves()
    {
        var size = UWidgetLayoutLibrary.ViewportSize;
        double dpi = Math.Max(0.001, UWidgetLayoutLibrary.ViewportScale);
        Show("saves", URuntimeJsonWidgetLibrary.CreateJsonWidget(
            Pal4SaveMenuLayout.Build(size.X / dpi, size.Y / dpi, Pal5SaveStore.ManualSlots), 220));
        _entries.Clear();
        for (int slot = 0; slot <= Pal5SaveStore.ManualSlots; slot++)
        {
            if (!store.Exists(slot)) continue;
            try { _entries[slot] = store.Read(slot); }
            catch (Exception) { _entries[slot] = null; }
        }
        _widget!.SetElementText("saves_original", "剧情点");
        _widget.ResetScrollBox("save_slots");
        Select(0);
    }

    private void Select(int slot)
    {
        _selected = slot;
        _confirm = false;
        var menu = _widget!;
        string Label(int i) => i == 0 ? "自动存档" : $"存档 {i:00}";
        for (int i = 0; i <= Pal5SaveStore.ManualSlots; i++)
        {
            string detail = !_entries.TryGetValue(i, out var entry) ? "空" :
                entry == null ? "损坏或不兼容" : store.Describe(entry);
            menu.SetElementText($"slot_{i}", (i == slot ? "> " : "") + Label(i) + " · " + detail);
        }
        var current = _entries.GetValueOrDefault(slot);
        bool writable = canSave && slot > 0;
        menu.SetElementText("selected_slot_title", Label(slot));
        menu.SetElementText("selected_slot_status", current != null
            ? store.Describe(current).Replace(" · ", "\n")
            : _entries.ContainsKey(slot) ? "损坏或不兼容" : "空存档");
        menu.SetElementVisible("load_selected", current != null);
        menu.SetElementVisible("save_selected", writable);
        menu.SetElementVisible("save_hint", !writable);
        menu.SetElementText("save_hint", slot == 0 ? "自动存档只读" : "自由移动时可存档");
        Message("");
    }

    public void Message(string text) =>
        _widget?.SetElementText(Page == "story" ? "story_error" : "menu_status", text);

    public string? Click()
    {
        if (_presentation != null) return _presentation.TryConsumeAction(out string action) ? action : null;
        return _widget != null && _widget.ConsumeClickedButton(out var id) ? id.ToString() : null;
    }

    public string PresentationAction(string action) =>
        _presentation!.HandleAudioAction(action) ? "ok" : _presentation.HandleGraphicsAction(action) ?? "unknown";

    public string SaveAction(string action, Func<Pal5Save> capture, Action<Pal5Save> load)
    {
        if (action.StartsWith("slot_", StringComparison.Ordinal) && int.TryParse(action.AsSpan(5), out int slot)
            && slot is >= 0 and <= Pal5SaveStore.ManualSlots) Select(slot);
        else if (action is "save_scroll_up" or "save_scroll_down")
            _widget!.ScrollScrollBoxBy("save_slots", action == "save_scroll_up" ? -448f : 448f);
        else if (action == "load_selected")
        {
            _confirm = false;
            if (_entries.GetValueOrDefault(_selected) == null) return "empty";
            load(store.Read(_selected));
        }
        else if (action == "save_selected")
        {
            if (!canSave || _selected == 0) return "read-only";
            if (!_confirm && store.Exists(_selected))
            {
                _confirm = true;
                Message("再次点击写入存档，确认覆盖当前槽位。");
                return "confirm";
            }
            _confirm = false;
            var save = capture();
            store.Write(_selected, save);
            _entries[_selected] = save;
            Select(_selected);
            Message("已保存。");
        }
        else return "unknown";
        return "ok";
    }

    public void Dispose()
    {
        _presentation?.Dispose();
        _presentation = null;
        if (_widget != null) URuntimeJsonWidgetLibrary.RemoveJsonWidget(_widget);
        _widget = null;
    }
}
