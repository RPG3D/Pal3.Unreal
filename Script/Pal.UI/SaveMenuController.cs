namespace Pal.UI;

public enum SaveAction
{
    Unknown, Back, OtherSource, ScrollUp, ScrollDown, Selected, Empty, Load, ReadOnly, Confirm, Save
}

public readonly record struct SaveSlotInfo(int Index, string Title, string Description,
    bool Selected, bool CanLoad, bool CanSave, string Hint, string? RowTitle = null, string? DetailText = null)
{
    public string RowText => $"{(Selected ? "> " : "")}{RowTitle ?? Title} · {Description}";
    public string Details => DetailText ?? (CanLoad ? Description.Replace(" · ", "\n") : Description);
}

/// <summary>One save page. The game supplies its own file format, eligibility and persistence.</summary>
public sealed class SaveMenuController(int manualSlots)
{
    public const int AutoSlot = 0;
    public int ManualSlots { get; } = manualSlots;
    public int Selected { get; private set; }
    public bool Confirming { get; private set; }

    public bool CanWrite(int slot, bool allowSave) => slot > AutoSlot && slot <= ManualSlots && allowSave;

    public bool Select(int slot)
    {
        if (slot < AutoSlot || slot > ManualSlots) return false;
        Selected = slot;
        Confirming = false;
        return true;
    }

    public SaveAction Dispatch(string id, bool allowSave, bool canLoad, Func<int, bool> exists)
    {
        // UE's cooked FName may return a different display case for the same ID.
        string action = id.ToLowerInvariant();
        if (action.StartsWith("slot_", StringComparison.Ordinal) &&
            int.TryParse(action.AsSpan(5), out int slot) && Select(slot)) return SaveAction.Selected;

        switch (action)
        {
            case "back" or "save_close" or "saves_back": return SaveAction.Back;
            case "saves_original": return SaveAction.OtherSource;
            case "save_scroll_up": return SaveAction.ScrollUp;
            case "save_scroll_down": return SaveAction.ScrollDown;
            case "load_selected":
                Confirming = false;
                return canLoad ? SaveAction.Load : SaveAction.Empty;
            case "save_selected":
                if (!CanWrite(Selected, allowSave)) return SaveAction.ReadOnly;
                // A damaged save is unreadable, but still needs overwrite confirmation.
                if (!Confirming && exists(Selected))
                {
                    Confirming = true;
                    return SaveAction.Confirm;
                }
                Confirming = false;
                return SaveAction.Save;
            default: return SaveAction.Unknown;
        }
    }
}
