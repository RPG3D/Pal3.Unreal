using PalUiFramework;

namespace Pal.UI.Frontend;

/// <summary>Texture decoding and viewport hit testing stay with the host.</summary>
public sealed class DialogPresenter
{
    private static readonly string[] Scrollers = { "inline_scroll", "inline_wide_scroll", "body_scroll", "body_wide_scroll" };
    private readonly UiDocument _view;
    private readonly UiText _speaker;
    private readonly UiButton _advance;
    public string? PortraitId { get; private set; }

    public DialogPresenter(UiDocument view)
    {
        _view = view;
        _speaker = view.Get<UiText>("speaker");
        _advance = view.Get<UiButton>("dialog_advance_area");
        foreach (var id in Scrollers) view.SetVisible(id, false);
        view.SetVisible("speaker", false);
        view.SetVisible("dialog_advance_area", false);
        ClearPortrait();
    }

    public void Show(string text, string? speaker, bool inline, bool hasPortrait, bool right, bool advance)
    {
        var id = (inline ? "inline" : "body") + (hasPortrait ? "" : "_wide");
        var scroll = id + "_scroll";
        foreach (var item in Scrollers) _view.SetVisible(item, item == scroll);
        _view.SetText(id, text);
        _speaker.Visible = speaker != null;
        if (speaker != null) _speaker.Text = speaker;
        PortraitId = !hasPortrait ? null : right ? "portrait_right" : "portrait_left";
        _view.SetVisible("portrait_left", PortraitId == "portrait_left");
        _view.SetVisible("portrait_right", PortraitId == "portrait_right");
        _view.Set("lines", UiChannel.Translation, new UiValue(hasPortrait && !right ? 320f : 0f));
        _advance.Visible = advance;
        _view.FlushChanges();
    }

    public void ClearPortrait()
    {
        _view.SetVisible("portrait_left", false);
        _view.SetVisible("portrait_right", false);
        PortraitId = null;
    }
}

public static class MenuPresenter
{
    public static void Story(UiDocument view, StoryPageInfo page, Func<int, string?> labelAt)
    {
        view.SetText("story_page", page.Label);
        view.SetVisible("story_prev", page.HasPrevious);
        view.SetVisible("story_next", page.HasNext);
        for (int row = 0; row < StoryMenuController.Rows; row++)
        {
            string id = $"story_{row}";
            string? label = labelAt(row);
            view.SetVisible(id, label != null);
            if (label != null) view.SetText(id, label);
        }
    }
}

public sealed class TipPresenter
{
    private readonly TipQueue _queue = new();
    public void Enqueue(string message) => _queue.Enqueue(message);
    public void Clear() => _queue.Clear();

    public bool Advance(float deltaTime, bool hidden)
    {
        if (hidden) return false;
        _queue.Tick(deltaTime);
        return _queue.Current != null;
    }

    public void Render(UiDocument view)
    {
        if (_queue.Current == null) return;
        view.SetText("tip", _queue.Current);
        view.SetOpacity("tip", _queue.Opacity);
    }
}
