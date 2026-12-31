using PalUiFramework;

namespace Pal.UI.Frontend;

/// <summary>Read metadata on demand. The current selection is independent
/// of which controls are displaying the scrollable window.</summary>
public sealed class SaveListPresenter
{
    private readonly UiVirtualList<SaveSlotInfo> _rows;
    private readonly UiBinding<(SaveSlotInfo Slot, bool Confirm)> _details;
    private readonly Func<int, SaveSlotInfo> _getSlot;
    private int _shown = -1;
    private bool _confirming;
    public int RowWrites => _rows.RowWrites;

    public SaveListPresenter(UiDocument page, int manualSlots, Func<int, SaveSlotInfo> getSlot)
    {
        _getSlot = getSlot;
        _rows = page.BindList("save_slots", manualSlots + 1, getSlot,
            item => $"slot_{item.Index}", (row, item) => page.SetText(row, item.RowText));
        _details = page.Bind<(SaveSlotInfo Slot, bool Confirm)>()
            .Text("selected_slot_title", state => state.Slot.Title)
            .Text("selected_slot_status", state => state.Slot.Details)
            .Visible("load_selected", state => state.Slot.CanLoad)
            .Visible("save_selected", state => state.Slot.CanSave)
            .Visible("save_hint", state => !state.Slot.CanSave)
            .Text("save_hint", state => state.Slot.Hint)
            .Text("save_selected", state => state.Confirm ? "确认覆盖存档" : "写入存档");
    }

    public void Refresh(int selected, int? written = null, bool confirming = false)
    {
        if (selected == _shown && written == null && confirming == _confirming) return;
        if (selected != _shown)
        {
            if (_shown >= 0)
            {
                _rows.Refresh(_shown);
                _rows.Refresh(selected);
            }
            _rows.EnsureVisible(selected);
        }
        if (written is int index && (selected == _shown || index != selected && index != _shown))
            _rows.Refresh(index);
        _details.Update((_getSlot(selected), confirming));
        _shown = selected;
        _confirming = confirming;
    }

    public void Scroll(bool up) => _rows.Page(up);
}
