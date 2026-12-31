using Engine.Core.Implementation;
using Pal3.Game;
using Pal3.Game.GamePlay;
using UnrealSharp.Engine;
using PalUnreal.UI;
using UnrealSharp.UMG;

namespace ManagedPalUnreal;

internal sealed class Pal3InteractionHint : IDisposable
{
    private PalWidget? _widget;
    private PlayerGamePlayManager.InteractionTarget? _target;
    private Vector3? _crossing;
    private float _untilRefresh;
    private bool _layoutFailed;

    public void Tick(APlayerController pc, float deltaTime, bool inputBlocked)
    {
        if (inputBlocked || !Pal3Boot.HasPlayerControl())
        {
            _target = null;
            _crossing = null;
            _untilRefresh = 0;
            SetVisible(false);
            return;
        }

        _untilRefresh -= deltaTime;
        if (_untilRefresh <= 0)
        {
            _untilRefresh = .1f;
            var gameplay = Pal3Boot.Game.PlayerControl;
            _crossing = gameplay.GetRiverCrossingHint();
            _target = _crossing.HasValue ? null : gameplay.GetInteractionTarget();
        }

        if (_layoutFailed || (_crossing ?? _target?.HintPosition) is not { } hintPosition ||
            !UWidgetLayoutLibrary.ProjectWorldLocationToWidgetPosition(pc,
                SceneCoordinates.ToUePosition(hintPosition), out var position, false))
        {
            SetVisible(false);
            return;
        }

        if (_widget == null)
        {
            _widget = PalWidget.CreateJsonWidgetFromFile(
                MenuLayouts.LayoutFolder + "InteractionHint.json", 55, false);
            if (_widget == null)
            {
                _layoutFailed = true;
                return;
            }
        }
        bool touch = PalTouchStick.IsSupported;
        string prompt = _crossing.HasValue ? (touch ? "过河" : "E  过河") : (touch ? "交互" : "E  交互");
        if (_prompt != prompt)
        {
            _widget.SetElementText("prompt", prompt);
            _prompt = prompt;
        }
        _widget.SetElementRenderTranslation("target", position);
        SetVisible(true);
    }

    private string? _prompt;

    private void SetVisible(bool visible)
    {
        var visibility = visible ? ESlateVisibility.HitTestInvisible : ESlateVisibility.Collapsed;
        if (_widget != null && _widget.Visibility != visibility) _widget.Visibility = visibility;
    }

    public void Dispose()
    {
        if (_widget != null) PalWidget.RemoveJsonWidget(_widget);
        _widget = null;
    }
}
