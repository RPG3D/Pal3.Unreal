using Pal.UI.Frontend;
using Pal.UI;
using ManagedSharpDemo;
using UnrealSharp.RuntimeWidgetLayout;
using PalUnreal.UI;
using UnrealSharp.PalUnreal;
using UnrealSharp.UMG;

namespace ManagedPalUnreal;

public static class MenuLayouts
{
    public const string LayoutFolder = "Script/Shared/Layouts/";

    public static void ShowAbout(PalWidget widget, string gameTitle) =>
        widget.SetElementText("title_error", $"{gameTitle} · UnrealSharp");

    private static (double Width, double Height) Viewport()
    {
        var size = UWidgetLayoutLibrary.ViewportSize;
        double dpi = Math.Max(.001, UWidgetLayoutLibrary.ViewportScale);
        return (size.X / dpi, size.Y / dpi);
    }

    public static PalWidget CreatePause(int zOrder = 100, bool includePerfStats = true)
    {
        var (w,h) = Viewport();
        return PalWidget.Mount(Pal.UI.Frontend.MenuLayouts.GamePause(w,h,includePerfStats),zOrder,PalUiFramework.UiInteraction.Modal);
    }

    public static PalWidget CreateSave(int manualSlots, int zOrder)
    {
        var (w,h) = Viewport();
        return PalWidget.Mount(SharedLayouts.BuildSaveMenu(w,h,manualSlots),zOrder,PalUiFramework.UiInteraction.Modal);
    }

    public static PalWidget CreateStory(int zOrder) =>
        PalWidget.Mount(Pal.UI.Frontend.MenuLayouts.Story(), zOrder, PalUiFramework.UiInteraction.Modal);

    public static void SetPerfStats(PalWidget widget) =>
        widget.SetElementText("perf_stats", "性能统计 · " + PerformanceProfileHost.ModeLabel);

    public static void SetLabel(PalWidget widget, string id, string key, string text)
    {
        using var label = URuntimeJsonWidgetLibrary.GetLocalizedText(key, text);
        widget.SetElementTextValue(id, label);
    }

    public static void SetAutoDialogue(PalWidget widget, bool enabled) =>
        SetLabel(widget, "pal4_menu_auto", enabled ? "pal4.menu.auto_on" : "pal4.menu.auto_off",
            enabled ? "自动对话 · 开" : "自动对话 · 关");

    public static void SetDiagnostics(PalWidget widget, bool enabled) =>
        SetLabel(widget, "pal4_menu_diagnostics", enabled ? "menu.diagnostics_on" : "menu.diagnostics_off",
            enabled ? "诊断面板 · 开" : "诊断面板 · 关");

    public static PalWidget Create(string folder, string xmlFile, string themeFile, int zOrder = 100)
    {
        string directory = Path.Combine(UProjectFileLibrary.ProjectDirectory, folder);
        if (!UProjectFileLibrary.ReadText(Path.Combine(directory, xmlFile), out string xml) ||
            !UProjectFileLibrary.ReadText(Path.Combine(directory, themeFile), out string theme))
        {
            throw new FileNotFoundException($"Cannot read layout '{xmlFile}' and theme '{themeFile}'.");
        }

        var (w,h) = Viewport();
        return PalWidget.Mount(CeguiLayoutTranslator.Translate(xml,theme,w,h),zOrder,PalUiFramework.UiInteraction.Modal);
    }
}
