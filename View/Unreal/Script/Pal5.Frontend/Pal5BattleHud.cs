using PalUiFramework;
using Pal5.UI.Frontend;
using System.Numerics;
using Pal5.Runtime;
using PalUnreal.UI;
using UnrealSharp.UMG;

namespace ManagedPalUnreal;

internal sealed class Pal5BattleHud : IDisposable
{
    private readonly UiPage _widget;
    private readonly BattleHudPresenter _presenter;

    public Pal5BattleHud()
    {
        _widget = BattleHudPresenter.Open(new UnrealPalUi());
        _presenter = new BattleHudPresenter(_widget.Document, PalTouchStick.IsSupported, 370);
    }

    public BattleAction Poll(out string? menu) => _presenter.Poll(_widget.PollInput(), out menu);

    public void Draw(Pal5Battle battle, bool paused, Vector2? target, Vector2? damagePoint)
    {
        float dpi = (float)Math.Max(.001, UWidgetLayoutLibrary.ViewportScale);
        _presenter.Draw(battle, paused, battle.FieldMonster != null, target / dpi, damagePoint / dpi);
    }

    public void ShowFailure() => _presenter.ShowFailure();
    public void Dispose() => _widget.Dispose();
}
