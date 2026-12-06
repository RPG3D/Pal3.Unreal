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
    public const string Jump = "touch_jump";
    public const string WorldMap = "touch_worldmap";

    private const string ActionButton = "touch_action";
    private const string LayoutPath = "Script/Pal4.Frontend/Layouts/Pal4TouchButtons.json";

    private URuntimeJsonWidget? _widget;
    private (bool Menu, bool Interact, bool Continue, bool Skip, bool Jump, bool WorldMap) _visible;

    public static bool IsSupported => Pal4TouchStick.IsSupported;

    public string ConsumeClick()
    {
        if (_widget == null) return "";
        if (!_widget.ConsumeClickedButton(out var clicked)) return "";

        return clicked.ToString().ToLowerInvariant() switch
        {
            Menu when _visible.Menu => Menu,
            Jump when _visible.Jump => Jump,
            WorldMap when _visible.WorldMap => WorldMap,
            ActionButton when _visible.Interact => Interact,
            ActionButton when _visible.Continue || _visible.Skip => Continue,
            _ => "",
        };
    }

    public void Tick(bool inputBlocked, bool canWalk, bool dialogVisible, bool movie, bool jumpAvailable,
        bool interactionAvailable, bool worldMapAvailable = false)
    {
        if (!IsSupported) return;

        var visible = (
            Menu: !inputBlocked && !movie,
            Interact: !inputBlocked && canWalk && !dialogVisible,
            Continue: !inputBlocked && dialogVisible,
            Skip: movie,
            Jump: !inputBlocked && canWalk && !dialogVisible && jumpAvailable,
            WorldMap: !inputBlocked && canWalk && !dialogVisible && !movie && worldMapAvailable);
        if (_widget == null)
        {
            if (!visible.Menu && !visible.Interact && !visible.Continue && !visible.Skip && !visible.Jump &&
                !visible.WorldMap) return;
            _widget = URuntimeJsonWidgetLibrary.CreateJsonWidgetFromFile(LayoutPath, 130, false);
            if (_widget == null) return;
        }

        if (_visible == visible) return;
        _visible = visible;

        _widget.SetElementVisible(Menu, visible.Menu);
        _widget.SetElementVisible(Jump, visible.Jump);
        _widget.SetElementVisible(WorldMap, visible.WorldMap);
        _widget.SetElementVisible(ActionButton, visible.Interact || visible.Continue || visible.Skip);
        _widget.SetElementText(ActionButton, visible.Skip ? "跳过" : visible.Continue ? "继续"
            : interactionAvailable ? "交互" : jumpAvailable ? "跳跃" : "交互");
        _widget.Visibility = visible.Menu || visible.Skip || visible.Jump || visible.WorldMap
            ? ESlateVisibility.SelfHitTestInvisible
            : ESlateVisibility.Collapsed;
    }

    public void Dispose()
    {
        if (_widget != null) URuntimeJsonWidgetLibrary.RemoveJsonWidget(_widget);
        _widget = null;
    }
}
