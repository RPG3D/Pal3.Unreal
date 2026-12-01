using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.UMG;

namespace ManagedSharpDemo;

/// <summary>
/// PAL4 touch menu button plus the context-sensitive action button
/// (interact / continue dialogue / skip movie).
/// </summary>
internal sealed class Pal4TouchButtons : IDisposable
{
    public const string Menu = "touch_menu";
    public const string Interact = "touch_interact";
    public const string Continue = "touch_continue";

    private const string ActionButton = "touch_action";
    private const string LayoutPath = "Script/Pal4.Frontend/Layouts/Pal4TouchButtons.json";

    private URuntimeJsonWidget? _widget;
    private (bool Menu, bool Interact, bool Continue, bool Skip) _visible;

    public static bool IsSupported => Pal4TouchStick.IsSupported;

    public string ConsumeClick()
    {
        if (_widget == null) return "";
        if (!_widget.ConsumeClickedButton(out var clicked)) return "";

        return clicked.ToString().ToLowerInvariant() switch
        {
            Menu when _visible.Menu => Menu,
            ActionButton when _visible.Interact => Interact,
            ActionButton when _visible.Continue || _visible.Skip => Continue,
            _ => "",
        };
    }

    public void Tick(bool inputBlocked, bool canWalk, bool dialogVisible, bool movie)
    {
        if (!IsSupported) return;

        var visible = (
            Menu: !inputBlocked && !movie,
            Interact: !inputBlocked && canWalk && !dialogVisible,
            Continue: !inputBlocked && dialogVisible,
            Skip: movie);
        if (_widget == null)
        {
            if (!visible.Menu && !visible.Interact && !visible.Continue && !visible.Skip) return;
            _widget = URuntimeJsonWidgetLibrary.CreateJsonWidgetFromFile(LayoutPath, 130, false);
            if (_widget == null) return;
        }

        if (_visible == visible) return;
        _visible = visible;

        _widget.SetElementVisible(Menu, visible.Menu);
        _widget.SetElementVisible(ActionButton, visible.Interact || visible.Continue || visible.Skip);
        _widget.SetElementText(ActionButton, visible.Skip ? "跳过" : visible.Continue ? "继续" : "交互");
        _widget.Visibility = visible.Menu || visible.Skip
            ? ESlateVisibility.SelfHitTestInvisible
            : ESlateVisibility.Collapsed;
    }

    public void Dispose()
    {
        if (_widget != null) URuntimeJsonWidgetLibrary.RemoveJsonWidget(_widget);
        _widget = null;
    }
}
