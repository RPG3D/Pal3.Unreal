using Pal.UI.Frontend;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using PalUnreal.UI;
using UnrealSharp.UMG;

namespace ManagedPalUnreal;

// Textures belong to the game that decoded the portrait or atlas.
public readonly record struct DialogPortrait(UTexture2D Texture, bool Right, float U0, float V0, float U1, float V1);

public sealed class DialogView : IDisposable
{
    private readonly PalWidget _widget;
    private readonly DialogPresenter _presenter;
    private bool _visible;

    private DialogView(PalWidget widget)
    {
        _widget = widget;
        _widget.Visibility = ESlateVisibility.Collapsed;
        _presenter = new DialogPresenter(widget.Document);
    }

    public static DialogView? Create(int zOrder)
    {
        var widget = PalWidget.CreateJsonWidgetFromFile(
            MenuLayouts.LayoutFolder + "Dialog.json", zOrder, false);
        return widget == null ? null : new DialogView(widget);
    }

    public PalWidget Widget => _widget;
    public bool Visible => _visible;

    // An inline line already contains its speaker and rich text runs. A
    // separate speaker (including an empty name) uses the two-row layout.
    public void Show(string text, DialogPortrait? portrait, string? speaker = null, bool advance = true)
    {
        string? previous = _presenter.PortraitId;
        _presenter.Show(text, speaker, speaker == null, portrait.HasValue, portrait?.Right == true, advance);
        if (previous != null && previous != _presenter.PortraitId) _widget.SetElementImage(previous, null);
        if (portrait is { } p)
            _widget.SetElementImage(_presenter.PortraitId!, p.Texture, p.U0, p.V0, p.U1, p.V1);
        SetVisible(true);
    }

    public void Clear()
    {
        if (_presenter.PortraitId is { } id) _widget.SetElementImage(id, null);
        _presenter.ClearPortrait();
        SetVisible(false);
    }

    public void SetVisible(bool visible)
    {
        if (_visible == visible) return;
        _visible = visible;
        _widget.Visibility = visible ? ESlateVisibility.SelfHitTestInvisible : ESlateVisibility.Collapsed;
    }

    public void Dispose() => PalWidget.RemoveJsonWidget(_widget);
}
