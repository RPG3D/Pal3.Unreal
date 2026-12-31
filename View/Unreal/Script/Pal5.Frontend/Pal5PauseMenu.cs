using Pal.UI;
using Pal5.Runtime;
using Pal5.UI.Frontend;
using PalUnreal.UI;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.UMG;

namespace ManagedPalUnreal;

internal sealed class Pal5PauseMenu(Pal5StoryController story, bool fromTitle)
    : Pal5PausePresenter(story, fromTitle,
        (json, layer, input) => PalWidget.Mount(json, layer, input), Viewport,
        () => PerformanceProfileHost.ModeLabel, () => PerformanceProfileHost.Cycle(), text: Translate)
{
    private PresentationMenu? _presentation;

    private static (double Width, double Height) Viewport()
    {
        var size = UWidgetLayoutLibrary.ViewportSize;
        double dpi = Math.Max(.001, UWidgetLayoutLibrary.ViewportScale);
        return (size.X / dpi, size.Y / dpi);
    }

    private static string Translate(string key, string fallback)
    {
        using var text = URuntimeJsonWidgetLibrary.GetLocalizedText(key, fallback);
        return text.ToString();
    }

    public void Settings(AudioLevels audio, Action changed, PalTouchStick stick)
    {
        var menu = PresentationMenu.TryCreate(audio, changed, stick)
            ?? throw new InvalidOperationException("无法打开表现设置。");
        DisposePage();
        _presentation = menu;
        Page = "settings";
    }

    public string? Click()
    {
        if (_presentation != null) return _presentation.TryConsumeAction(out string action) ? action : null;
        return ConsumeClicked(out var id) ? id : null;
    }

    public string PresentationAction(string action) => _presentation!.HandleAction(action) ?? "unknown";

    public override void DisposePage()
    {
        _presentation?.Dispose();
        _presentation = null;
        base.DisposePage();
    }
}
