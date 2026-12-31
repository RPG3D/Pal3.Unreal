using Pal3.Game;
using Pal3.Game.Data;
using Pal3.Game.State;
using PalUnreal.UI;
using UnrealSharp.UMG;

namespace ManagedPalUnreal;

internal sealed class Pal3TouchButtons : IDisposable
{
    private PalWidget? _widget;
    public void AdvanceAnimations(float delta) => _widget?.Document.Animations.Tick(delta);
    private bool _hasLogo;
    private Pal3Texture? _cursor;
    private (bool Menu, bool Interact, bool Continue, bool Skip) _visible;

    public const string Menu = "touch_menu";
    public const string Interact = "touch_interact";
    public const string Continue = "touch_continue";
    private const string ActionButton = "touch_action";

    public string ConsumeClick()
    {
        if (_widget == null) return "";
        string id = Pal3UiLayout.ConsumeClick(_widget);
        return id switch
        {
            Menu when _visible.Menu => id,
            ActionButton when _visible.Interact => Interact,
            ActionButton when _visible.Continue || _visible.Skip => Continue,
            _ => ""
        };
    }

    public void Tick(bool inputBlocked)
    {
        GameState? state = !inputBlocked && Pal3Boot.IsGameReady &&
            !Pal3Boot.Game.Scenes.IsLoading
            ? Pal3Boot.Game.Story.State.GetCurrentState() : null;
        if (Pal3Boot.WaitingForMenuStart && state != GameState.VideoPlaying) state = null;
        bool saved = state == GameState.Gameplay && Pal3Boot.Game.Saves.ConsumeAutoSaved();
        if (!PalTouchStick.IsSupported)
        {
            if (saved)
            {
                _widget ??= HudArtwork.CreateSaveLogo();
                if (_widget != null && Pal3StartMenu.BindLogo(_widget, "touch_menu_art"))
                    _widget.PlayJsonAnimation(new("AutoSave"));
            }
            return;
        }
        var visible = (Menu: state is GameState.Gameplay or GameState.Cutscene or GameState.Combat,
            Interact: state == GameState.Gameplay && Pal3Boot.HasPlayerControl(),
            Continue: state == GameState.Cutscene && Pal3Boot.Game.Caption.DisplayTexture != null,
            Skip: state == GameState.VideoPlaying);
        if (_visible == visible && !saved) return;

        if (_widget == null)
        {
            // Keep Skip above the shared loading screen while a video is being prepared.
            _widget = Pal3UiLayout.Create("Pal3TouchButtons", 130);
            if (_widget == null) return;
            _hasLogo = Pal3StartMenu.BindLogo(_widget, "touch_menu_art");
            if (!_hasLogo)
                _widget.SetElementText(Menu, "菜单");
            try
            {
                _cursor = Pal3Boot.Game.Resources.GetCursorTexture() as Pal3Texture;
                if (_cursor?.UeTexture is not { } texture || !_widget.SetElementImage("touch_action_art", texture))
                {
                    _cursor?.Destroy();
                    _cursor = null;
                }
            }
            catch (Exception error)
            {
                _cursor?.Destroy();
                _cursor = null;
                UnrealSharp.Log.UnrealLogger.LogWarning("Pal3", $"Could not load interaction cursor: {error.Message}");
            }
        }

        _visible = visible;
        _widget.SetElementVisible(Menu, visible.Menu);
        _widget.SetElementVisible("touch_menu_art", visible.Menu && _hasLogo);
        if (saved && _hasLogo) _widget.PlayJsonAnimation(new("AutoSave"));
        _widget.SetElementVisible(ActionButton, visible.Interact || visible.Continue || visible.Skip);
        _widget.SetElementVisible("touch_action_art", visible.Interact && _cursor != null);
        _widget.SetElementText(ActionButton, visible.Skip ? "跳过" : visible.Continue ? "继续" : _cursor == null ? "交互" : "");
        _widget.Visibility = visible.Menu || visible.Skip ? ESlateVisibility.SelfHitTestInvisible : ESlateVisibility.Collapsed;
    }

    public void Dispose()
    {
        if (_widget != null) PalWidget.RemoveJsonWidget(_widget);
        _widget = null;
        _cursor?.Destroy();
        _cursor = null;
    }
}
