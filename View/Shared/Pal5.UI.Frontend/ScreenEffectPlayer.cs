using PalUiFramework;

namespace Pal5.UI.Frontend;

/// <summary>One story-clock playback. The native host supplies only image resources.</summary>
public sealed class ScreenEffectPlayer : IDisposable
{
    private readonly UiPage _page;
    private bool _skipped;
    public float Duration { get; }
    public bool Done => _skipped || !_page.Document.Animations.IsActive("Enter");

    public ScreenEffectPlayer(IPalUi ui, ScreenEffectLayout layout)
    {
        Duration = layout.Duration;
        _page = ui.Open(layout.Page());
        if (layout.Kind == ScreenEffectKind.Title)
            _page.Document.Get<UiButton>("skip").Clicked += Skip;
    }

    public void Skip() => _skipped = true;

    public bool Advance(double seconds)
    {
        if (Done) return false;
        _page.PollInput();
        if (!_skipped) _page.Tick(seconds);
        return !Done;
    }

    public void Dispose() => _page.Dispose();
}
