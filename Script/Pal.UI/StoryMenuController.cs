namespace Pal.UI;

public readonly record struct StoryPageInfo(int Index, int Count)
{
    public bool HasPrevious => Index > 0;
    public bool HasNext => Index + 1 < Count;
    public string Label => $"{Index + 1}/{Count}";
}

public enum StoryAction { Unknown, Back, Page, Select }

/// <summary>Page navigation and selection use the same checked row-to-entry mapping.</summary>
public sealed class StoryMenuController
{
    public const int Rows = 8;
    public int Page { get; private set; }
    public static int PageCount(int total) => Math.Max(1, (total + Rows - 1) / Rows);
    public StoryPageInfo Current(int total) => new(Page, PageCount(total));
    public void Reset() => Page = 0;

    public int Index(int row, int total)
    {
        if (row is < 0 or >= Rows) return -1;
        int index = Page * Rows + row;
        return index < total ? index : -1;
    }

    public StoryAction Dispatch(string id, int total, out int index)
    {
        index = -1;
        string action = id.ToLowerInvariant();
        if (action is "back" or "story_close") return StoryAction.Back;
        if (action is "story_prev" or "story_next")
        {
            Page = Math.Clamp(Page + (action == "story_prev" ? -1 : 1), 0, PageCount(total) - 1);
            return StoryAction.Page;
        }
        if (action.StartsWith("story_", StringComparison.Ordinal) && int.TryParse(action.AsSpan(6), out int row))
            index = Index(row, total);
        return index < 0 ? StoryAction.Unknown : StoryAction.Select;
    }
}
