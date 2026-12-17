using Pal.UI;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.UMG;

namespace ManagedSharpDemo;

/// <summary>Passive notifications. Never take focus or advance the dialogue clock.</summary>
internal sealed class HudTips : IDisposable
{
    private readonly TipQueue _queue = new();
    private URuntimeJsonWidget? _widget;
    public bool Visible { get; private set; }

    public void Enqueue(string markup) => _queue.Enqueue(markup);

    public void Tick(float deltaTime, bool hidden = false)
    {
        bool changed = !hidden && _queue.Tick(deltaTime);
        if (hidden || _queue.Current == null)
        {
            Hide();
            return;
        }

        _widget ??= URuntimeJsonWidgetLibrary.CreateJsonWidgetFromFile(MenuLayouts.LayoutFolder + "HudTip.json", 108, false);
        if (_widget == null) { Clear(); return; }
        if (changed) _widget.SetElementText("tip", _queue.Current);
        if (!Visible) _widget.Visibility = ESlateVisibility.HitTestInvisible;
        Visible = true;
        if (changed || _queue.Opacity < 1f) _widget.SetElementRenderOpacity("tip", _queue.Opacity);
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
        if (_widget != null) URuntimeJsonWidgetLibrary.RemoveJsonWidget(_widget);
        _widget = null;
    }
}
