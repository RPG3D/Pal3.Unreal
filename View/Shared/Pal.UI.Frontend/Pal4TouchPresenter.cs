using PalUiFramework;

namespace Pal.UI.Frontend;

public enum Pal4TouchAction { None, Menu, WorldMap, Talk, Interact, Jump }

/// <summary>Touch art is passive. Keep the button as the only click target even without an atlas.</summary>
public sealed class Pal4TouchPresenter
{
    private readonly UiDocument _view;
    private readonly bool _menuArt, _actionArt;
    private Pal4TouchAction _shown;
    private bool _menu, _world;

    public Pal4TouchPresenter(UiDocument view, bool menuArt, bool actionArt)
    {
        _view = view;
        _menuArt = menuArt;
        _actionArt = actionArt;
        if (!menuArt) view.SetText("touch_menu", "菜单");
        if (!actionArt) view.SetText("touch_action", "交互");
        view.SetVisible("touch_target", false);
        view.SetVisible("touch_skip", false);
        Update(false, false, Pal4TouchAction.None);
    }

    public string? Prompt => _shown switch
    {
        Pal4TouchAction.Talk => "F  对话",
        Pal4TouchAction.Interact => "F  交互",
        Pal4TouchAction.Jump => "F / 空格  跳跃",
        _ => null
    };

    public Pal4TouchAction Update(bool visible, bool worldMap, Pal4TouchAction primary)
    {
        if (!visible) primary = Pal4TouchAction.None;
        bool world = visible && worldMap;
        bool action = primary is Pal4TouchAction.Interact or Pal4TouchAction.Talk;
        bool jump = primary == Pal4TouchAction.Jump;
        // Clicks belong to the previous frame. Drop stale actions, especially when
        // a jump becomes a conversation. Opening a modal must consume the entire batch.
        var result = Pal4TouchAction.None;
        while (_view.TryConsumeClick(out string id))
        {
            if (id == "touch_menu" && visible && _menu) result = Pal4TouchAction.Menu;
            else if (id == "touch_worldmap" && world && _world && result != Pal4TouchAction.Menu)
                result = Pal4TouchAction.WorldMap;
            else if (result == Pal4TouchAction.None && _shown == primary &&
                ((id == "touch_action" && action) || (id == "touch_jump" && jump))) result = primary;
        }
        _shown = primary;
        _menu = visible;
        _world = world;
        _view.SetVisible("touch_menu", visible);
        _view.SetVisible("touch_menu_art", visible && _menuArt);
        _view.SetVisible("touch_action", action);
        _view.SetVisible("touch_action_art", action && _actionArt);
        _view.SetVisible("touch_worldmap", world);
        _view.SetVisible("touch_jump", jump);
        return result;
    }

    public void AutoSave()
    {
        if (_menuArt) _view.Animations.Play("AutoSave");
    }
}
