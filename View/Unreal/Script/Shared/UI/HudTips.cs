using Pal.UI.Frontend;
using PalUnreal.UI;
using UnrealSharp.UMG;

namespace ManagedPalUnreal;

/// <summary>Passive notifications. Never take focus or advance the dialogue clock.</summary>
public sealed class HudTips : IDisposable
{
    private readonly TipPresenter _queue = new();
    private PalWidget? _widget;
    public bool Visible { get; private set; }

    public void Enqueue(string markup) => _queue.Enqueue(markup);

    public void Tick(float deltaTime, bool hidden = false)
    {
        if (!_queue.Advance(deltaTime, hidden)) { Hide(); return; }
        _widget ??= PalWidget.CreateJsonWidgetFromFile(MenuLayouts.LayoutFolder + "HudTip.json", 108, false);
        if (_widget == null) { Clear(); return; }
        _queue.Render(_widget.Document);
        if (!Visible) _widget.Visibility = ESlateVisibility.HitTestInvisible;
        Visible = true;
    }

    private void Hide()
    {
        if (Visible) _widget!.Visibility = ESlateVisibility.Collapsed;
        Visible = false;
    }

    public void Clear()
    {
        Hide();
        _queue.Clear();
    }

    public void Dispose()
    {
        Clear();
        if (_widget != null) PalWidget.RemoveJsonWidget(_widget);
        _widget = null;
    }
}
