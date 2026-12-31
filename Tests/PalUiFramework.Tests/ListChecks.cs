using System.Collections.ObjectModel;
using System.ComponentModel;
using Pal.UI;
using PalUiFramework;
using PalUiFramework.Null;

internal static class ListChecks
{
    private sealed class Counter : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        public int Value;
        public void Set(int value)
        {
            Value = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
        }
    }

    public static void Run(Action<bool, string> check)
    {
        using var host = new NullUi();
        const string id = "save_slots";
        using var panel = host.Mount(SharedLayouts.BuildSaveMenu(1920,1080,9999));
        var page = panel.Document;
        var spec = page.Layout.Lists[id];
        int reads = 0;
        using var list = page.BindList(id, 10000, i => { ++reads; return i; }, i => "choose:" + i,
            (row, item) => page.SetText(row, "item" + item));
        check(reads == 8 && list.Capacity == 8 && panel.ListExtent(id) == list.Extent, "10k rows need eight controls");
        check(panel.Press(spec.Rows[0]), "first physical row");
        list.ScrollTo(2.25f * spec.Stride);
        check(reads == 9 && panel.Text(spec.Rows[0]) == "item8", "one entering row rebinds on scroll");
        check(page.TryConsumeClick(out var selected) && selected == "choose:0", "pending action survives recycling");
        list.ScrollTo(2.5f * spec.Stride);
        check(reads == 9, "sub-row scrolling does no data reads");
        list.EnsureVisible(9999);
        check(list.Offset == list.MaxOffset && reads == 17 &&
            page.RowForAction(id, "choose:9999") is { } last &&
            Math.Abs(panel.RowTop(last) + spec.RowHeight - list.Extent) < .25f &&
            panel.Press(last) && page.TryConsumeClick(out selected) && selected == "choose:9999", "large jumps bind only the new window");
        list.Reset(2);
        check(list.Offset == 0 && panel.ScrollOffset(id) == 0 && !panel.Press(spec.Rows[2]) &&
            !list.Refresh(100), "shrinking clears stale controls and clamps offset");
        list.Reset(0);
        check(list.Extent == 0 && !panel.Press(spec.Rows[0]), "empty list has no active rows");
        list.Dispose();
        var source = new ObservableCollection<string> { "herb","tea","rice" };
        var live = page.BindList(id, source, item => "use:" + item, (row,item) => page.SetText(row,item));
        source[1] = "salt";
        check(live.RowWrites == 4 && panel.Press(spec.Rows[1]), "replacement updates one row");
        source.Insert(0,"pear");
        source.Move(0,3);
        source.RemoveAt(0);
        check(live.Count == 3 && panel.Text(spec.Rows[0]) == "salt" &&
            page.TryConsumeClick(out selected) && selected == "use:salt", "collection edits preserve action identity");
        source.Clear();
        check(!panel.Press(spec.Rows[0]) && live.Count == 0, "observable clear");
        live.Dispose();
        var items = new ObservableCollection<Counter>(Enumerable.Range(0, 20).Select(i => new Counter { Value = i }));
        var reactive = page.BindList(id, items, item => "value:" + item.Value, (row,item) => page.SetText(row, item.Value.ToString()));
        items.Add(new Counter());
        check(reactive.RowWrites == 8, "offscreen append does not reread visible data");
        items[0].Set(70);
        check(panel.Text(spec.Rows[0]) == "70" && reactive.RowWrites == 9, "mounted model updates its bound row");
        reactive.EnsureVisible(20);
        int afterScroll = reactive.RowWrites;
        items[0].Set(71);
        check(reactive.RowWrites == afterScroll, "recycled row releases the old model");
        items[20].Set(90);
        check(reactive.RowWrites == afterScroll + 1 && page.RowForAction(id, "value:90") != null,
            "reused row observes the new model");
        var first = new Counter();
        var second = new Counter();
        int updates = 0;
        var label = page.Bind<Counter>().Text("selected_slot_title", c => { updates++; return c.Value.ToString(); })
            .Visible("save_selected", c => c.Value > 0);
        label.Observe(first);
        first.Set(1);
        int before = panel.Writes;
        first.Set(1);
        check(panel.Writes == before && panel.IsVisible("save_selected"), "same values do not reach the backend");
        label.Observe(second);
        first.Set(9);
        check(panel.Text("selected_slot_title") == "0" && !panel.IsVisible("save_selected"), "observe detaches previous source");
        panel.Dispose();
        int saved = updates;
        second.Set(2);
        items.Clear();
        check(updates == saved && reactive.Count == 21, "disposing the document detaches all observers");
    }
}
