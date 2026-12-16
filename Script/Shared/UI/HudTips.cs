using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.UMG;

namespace ManagedSharpDemo;

/// <summary>Passive, session-owned notifications. No focus, dialogue state or voice clock.</summary>
internal sealed class HudTips : IDisposable
{
    private readonly Queue<string> _pending = new();
    private URuntimeJsonWidget? _widget;
    private float _remaining;
    private bool _hidden;

    public bool Visible => !_hidden && _remaining > 0;

    public void Enqueue(string markup)
    {
        if (!string.IsNullOrWhiteSpace(markup)) _pending.Enqueue(markup);
    }

    public void Tick(float deltaTime, bool hidden = false)
    {
        if (_hidden != hidden)
        {
            _hidden = hidden;
            if (_widget != null && _remaining > 0)
                _widget.Visibility = hidden ? ESlateVisibility.Collapsed : ESlateVisibility.HitTestInvisible;
        }
        if (hidden) return;
        if (_remaining > 0)
        {
            _remaining -= deltaTime;
            if (_remaining > 0) return;
            if (_widget != null) _widget.Visibility = ESlateVisibility.Collapsed;
        }
        if (!_pending.TryDequeue(out var text)) return;
        _widget ??= URuntimeJsonWidgetLibrary.CreateJsonWidgetFromFile(MenuLayouts.LayoutFolder + "HudTip.json", 108, false);
        if (_widget == null) return;
        _widget.SetElementText("tip", text);
        _widget.Visibility = ESlateVisibility.HitTestInvisible;
        _remaining = 2.5f;
    }

    public void Clear()
    {
        if (_widget != null) _widget.Visibility = ESlateVisibility.Collapsed;
        _pending.Clear();
        _remaining = 0;
        _hidden = false;
    }

    public void Dispose()
    {
        Clear();
        if (_widget != null) URuntimeJsonWidgetLibrary.RemoveJsonWidget(_widget);
        _widget = null;
    }
}
