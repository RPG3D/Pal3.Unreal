using Pal.UI;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.SharpDemo;
using UnrealSharp.UMG;

namespace ManagedSharpDemo;

internal static class MenuLayouts
{
    public const string LayoutFolder = "Script/Shared/Layouts/";

    public static void ShowAbout(URuntimeJsonWidget widget, string gameTitle) =>
        widget.SetElementText("title_error", $"{gameTitle} · UnrealSharp");

    public static URuntimeJsonWidget CreatePause(int zOrder = 100) =>
        Create(LayoutFolder, "GameMenu.xml", "GameMenuTheme.json", zOrder, fitPause: true);

    public static void SetPerfStats(URuntimeJsonWidget widget)
    {
        string mode = (PerformanceProfileHost.Current?.Mode ?? PerformanceProfileMode.Off).ToString().ToLowerInvariant();
        SetLabel(widget, "perf_stats", "menu.perf_" + mode, "性能统计 · " + PerformanceProfileHost.ModeLabel);
    }

    public static void SetLabel(URuntimeJsonWidget widget, string id, string key, string text)
    {
        using var label = URuntimeJsonWidgetLibrary.GetLocalizedText(key, text);
        widget.SetElementTextValue(id, label);
    }

    public static void SetAutoDialogue(URuntimeJsonWidget widget, bool enabled) =>
        SetLabel(widget, "pal4_menu_auto", enabled ? "pal4.menu.auto_on" : "pal4.menu.auto_off",
            enabled ? "自动对话 · 开" : "自动对话 · 关");

    public static void SetDiagnostics(URuntimeJsonWidget widget, bool enabled) =>
        SetLabel(widget, "pal4_menu_diagnostics", enabled ? "menu.diagnostics_on" : "menu.diagnostics_off",
            enabled ? "诊断面板 · 开" : "诊断面板 · 关");

    public static URuntimeJsonWidget Create(string folder, string xmlFile, string themeFile, int zOrder = 100,
        bool fitPause = false)
    {
        string directory = Path.Combine(UProjectFileLibrary.ProjectDirectory, folder);
        if (!UProjectFileLibrary.ReadText(Path.Combine(directory, xmlFile), out string xml) ||
            !UProjectFileLibrary.ReadText(Path.Combine(directory, themeFile), out string theme))
        {
            throw new FileNotFoundException($"Cannot read layout '{xmlFile}' and theme '{themeFile}'.");
        }

        var viewport = UWidgetLayoutLibrary.ViewportSize;
        double scale = Math.Max(0.001, UWidgetLayoutLibrary.ViewportScale);
        string layout = CeguiLayoutTranslator.Translate(xml, theme, viewport.X / scale, viewport.Y / scale);
        if (fitPause)
            layout = PresentationLayout.FitPause(layout, viewport.X / scale, viewport.Y / scale);
        return URuntimeJsonWidgetLibrary.CreateJsonWidget(layout, zOrder)
            ?? throw new InvalidOperationException($"Cannot open layout '{xmlFile}'.");
    }
}

// The host owns the widget and its lifetime. Each new widget starts with an empty render cache.
internal sealed class SaveMenuView(URuntimeJsonWidget widget, int manualSlots, Func<int, SaveSlotInfo> getSlot)
{
    private int _shown = -1;
    private bool _confirming;
    public int RowWrites { get; private set; }

    public static URuntimeJsonWidget Create(int manualSlots, int zOrder)
    {
        var size = UWidgetLayoutLibrary.ViewportSize;
        double dpi = Math.Max(0.001, UWidgetLayoutLibrary.ViewportScale);
        return URuntimeJsonWidgetLibrary.CreateJsonWidget(
            SaveMenuLayout.Build(size.X / dpi, size.Y / dpi, manualSlots), zOrder)
            ?? throw new InvalidOperationException("无法打开存档列表。");
    }

    public void Scroll(bool up) => widget.ScrollScrollBoxBy("save_slots", up ? -448f : 448f);

    private void ShowRow(SaveSlotInfo info)
    {
        widget.SetElementText($"slot_{info.Index}", info.RowText);
        RowWrites++;
    }

    public void Refresh(int selected, int? written = null, bool confirming = false)
    {
        if (_shown == selected && !written.HasValue && confirming == _confirming) return;
        var current = getSlot(selected);
        if (_shown < 0)
        {
            for (int i = 0; i <= manualSlots; i++)
                ShowRow(i == selected ? current : getSlot(i));
            widget.ResetScrollBox("save_slots");
        }
        else if (_shown != selected)
        {
            ShowRow(getSlot(_shown));
            ShowRow(current);
        }
        else if (written is int slot)
        {
            // Automation can write a different slot without moving the selection.
            ShowRow(slot == selected ? current : getSlot(slot));
        }

        widget.SetElementText("selected_slot_title", current.Title);
        widget.SetElementText("selected_slot_status", current.Details);
        widget.SetElementVisible("load_selected", current.CanLoad);
        widget.SetElementVisible("save_selected", current.CanSave);
        widget.SetElementVisible("save_hint", !current.CanSave);
        widget.SetElementText("save_hint", current.Hint);
        if (_confirming != confirming)
            widget.SetElementText("save_selected", confirming ? "确认覆盖存档" : "写入存档");
        _shown = selected;
        _confirming = confirming;
    }
}

internal sealed class StoryMenuView(URuntimeJsonWidget widget)
{
    private StoryPageInfo? _shown;

    public static URuntimeJsonWidget Create(int zOrder)
    {
        var menu = URuntimeJsonWidgetLibrary.CreateJsonWidgetFromFile(
            MenuLayouts.LayoutFolder + "StoryMenu.json", zOrder, true)
            ?? throw new InvalidOperationException("无法打开剧情点列表。");
        menu.SetElementText("story_title", "选择剧情点");
        return menu;
    }

    public bool Refresh(StoryPageInfo page, Func<int, string?> labelAt)
    {
        if (_shown == page) return false;
        widget.SetElementText("story_page", page.Label);
        widget.SetElementVisible("story_prev", page.HasPrevious);
        widget.SetElementVisible("story_next", page.HasNext);
        for (int row = 0; row < StoryMenuController.Rows; row++)
        {
            string id = $"story_{row}";
            string? label = labelAt(row);
            widget.SetElementVisible(id, label != null);
            if (label != null) widget.SetElementText(id, label);
        }
        _shown = page;
        return true;
    }
}
