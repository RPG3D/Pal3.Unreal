using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.UMG;

namespace ManagedSharpDemo;

// Textures belong to the game that decoded the portrait or atlas.
internal readonly record struct DialogPortrait(UTexture2D Texture, bool Right, float U0, float V0, float U1, float V1);

internal sealed class DialogView : IDisposable
{
    private readonly URuntimeJsonWidget _widget;
    private string? _portraitId;
    private string? _scroll;
    private bool _visible;

    private DialogView(URuntimeJsonWidget widget)
    {
        _widget = widget;
        _widget.Visibility = ESlateVisibility.Collapsed;
        foreach (string id in new[] { "inline_scroll", "inline_wide_scroll", "body_scroll", "body_wide_scroll",
                                      "portrait_left", "portrait_right" })
            _widget.SetElementVisible(id, false);
    }

    public static DialogView? Create(int zOrder)
    {
        var widget = URuntimeJsonWidgetLibrary.CreateJsonWidgetFromFile(
            MenuLayouts.LayoutFolder + "Dialog.json", zOrder, false);
        return widget == null ? null : new DialogView(widget);
    }

    public URuntimeJsonWidget Widget => _widget;
    public bool Visible => _visible;

    // An inline line already contains its speaker and rich text runs. A
    // separate speaker (including an empty name) uses the two-row layout.
    public void Show(string text, DialogPortrait? portrait, string? speaker = null, bool advance = true)
    {
        string? side = portrait switch { { Right: true } => "portrait_right", null => null, _ => "portrait_left" };
        if (_portraitId != side) ClearPortrait();
        if (portrait is { } p)
        {
            _widget.SetElementImage(side!, p.Texture, p.U0, p.V0, p.U1, p.V1);
            _widget.SetElementVisible(side!, true);
        }
        _portraitId = side;
        // The portrait column takes 320 units from the full line.
        _widget.SetElementRenderTranslation("lines", new FVector2D(portrait is { Right: false } ? 320 : 0, 0));
        _widget.SetElementVisible("speaker", speaker != null);
        if (speaker != null) _widget.SetElementText("speaker", speaker);
        string id = (speaker == null ? "inline" : "body") + (portrait == null ? "_wide" : "");
        string scroll = id + "_scroll";
        if (_scroll != scroll)
        {
            if (_scroll != null) _widget.SetElementVisible(_scroll, false);
            _widget.SetElementVisible(scroll, true);
            _scroll = scroll;
        }
        _widget.SetElementText(id, text);
        _widget.SetElementVisible("dialog_advance_area", advance);
        SetVisible(true);
    }

    private void ClearPortrait()
    {
        if (_portraitId == null) return;
        _widget.SetElementVisible(_portraitId, false);
        _widget.SetElementImage(_portraitId, null!);
        _portraitId = null;
    }

    public void Clear()
    {
        ClearPortrait();
        SetVisible(false);
    }

    public void SetVisible(bool visible)
    {
        if (_visible == visible) return;
        _visible = visible;
        _widget.Visibility = visible ? ESlateVisibility.SelfHitTestInvisible : ESlateVisibility.Collapsed;
    }

    public void Dispose() => URuntimeJsonWidgetLibrary.RemoveJsonWidget(_widget);
}
