using PalUiFramework;
using System.Numerics;

namespace Pal.UI.Frontend;

public sealed class OverlayPresenter
{
    private readonly UiDocument _view;
    public bool Covered { get; private set; }

    public OverlayPresenter(UiDocument view) => _view = view;

    public void Curtain(float r, float g, float b, float alpha)
    {
        Covered = alpha > .98f;
        bool visible = alpha > .001f;
        if (visible) _view.Set("curtain", UiChannel.Color, new UiValue(new Vector4(r, g, b, Math.Clamp(alpha, 0, 1))));
        _view.SetVisible("curtain", visible);
    }

    public void Interaction(string? text, bool visible)
    {
        _view.SetVisible("interaction", visible);
        if (visible) _view.SetText("interaction", text ?? "");
    }

    public void Caption(string? text)
    {
        _view.SetText("caption_text", text ?? "");
        _view.SetVisible("caption_text", !string.IsNullOrEmpty(text));
    }

    public static void Loading(UiDocument view, string title, string detail)
    {
        view.SetText("loading_title", title);
        view.SetText("loading_detail", detail);
    }
}
