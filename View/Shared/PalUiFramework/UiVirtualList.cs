using System.ComponentModel;
using System.Collections.Specialized;

namespace PalUiFramework;

internal interface IUiList : IDisposable
{
    void OnScroll(float offset);
    void ScrollTo(float offset);
    float Offset { get; }
}

/// <summary>A fixed row pool. Absolute index modulo capacity keeps every
/// overlapping row mounted in the same control when the window moves.</summary>
public sealed class UiVirtualList<T> : IUiList
{
    private readonly UiDocument _page;
    private readonly IUiListBackend _backend;
    private readonly UiListLayout _layout;
    private readonly Func<int, T> _read;
    private readonly Func<T, string> _action;
    private readonly Action<string, T> _render;
    private readonly int[] _indices;
    private INotifyPropertyChanged?[]? _observed;
    private PropertyChangedEventHandler[]? _handlers;
    private IReadOnlyList<T>? _source;
    private int _first = -1;
    private bool _disposed, _updating;

    public int Count { get; private set; }
    public int Capacity => _indices.Length;
    public int RowWrites { get; private set; }
    public float Offset { get; private set; }
    public float Extent => Count == 0 ? 0 : (Count - 1) * _layout.Stride + _layout.RowHeight;
    public float MaxOffset => Math.Max(0, Extent - _layout.Height);

    internal UiVirtualList(UiDocument page, IUiListBackend backend, UiListLayout layout,
        Func<int,T> read, Func<T,string> action, Action<string,T> render)
    {
        _page = page;
        _backend = backend;
        _layout = layout;
        _read = read;
        _action = action;
        _render = render;
        _indices = new int[layout.Rows.Count];
        Array.Fill(_indices, -1);
    }

    internal void Observe(IReadOnlyList<T> source)
    {
        _source = source;
        if (source is INotifyCollectionChanged events) events.CollectionChanged += Changed;
    }

    private void Changed(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_disposed || _source == null) return;
        if (e.Action == NotifyCollectionChangedAction.Replace && e.NewStartingIndex >= 0 &&
            _source.Count == Count && e.NewItems != null)
        {
            for (int i = 0; i < e.NewItems.Count; ++i) Refresh(e.NewStartingIndex + i);
            return;
        }
        // An append beyond the window changes the extent, not the current rows.
        int dirtyFrom = e.Action switch
        {
            NotifyCollectionChangedAction.Add => e.NewStartingIndex,
            NotifyCollectionChangedAction.Remove => e.OldStartingIndex,
            NotifyCollectionChangedAction.Move => Math.Min(e.OldStartingIndex, e.NewStartingIndex),
            _ => 0
        };
        SyncCount(_source.Count, Math.Max(0, dirtyFrom));
    }

    /// <summary>Refresh the current window after a count, order or source change.</summary>
    public void Reset(int count) => SyncCount(count, 0);

    private void SyncCount(int count, int dirtyFrom)
    {
        if (_disposed) return;
        if (count < 0 || !float.IsFinite(count * _layout.Stride)) throw new ArgumentOutOfRangeException(nameof(count));
        Count = count;
        _updating = true;
        try
        {
            _backend.SetListExtent(_layout, count, Extent);
            Offset = Math.Min(Offset, MaxOffset);
            _backend.SetListOffset(_layout, Offset);
            UpdateWindow(dirtyFrom);
        }
        finally { _updating = false; }
    }

    private void UpdateWindow(int dirtyFrom = int.MaxValue)
    {
        int start = Math.Clamp((int)Math.Floor(Offset / _layout.Stride) - _layout.Overscan,
            0, Math.Max(0, Count - Capacity));
        if (dirtyFrom == int.MaxValue && start == _first) return;
        for (int i = 0; i < Capacity; ++i)
        {
            int index = start + i;
            if (index < Count)
            {
                int slot = index % Capacity;
                if (index >= dirtyFrom || _indices[slot] != index) Bind(slot, index);
            }
            else if (_indices[i] >= 0)
            {
                ObserveRow(i, null);
                _indices[i] = -1;
                _page.SetRowAction(_layout, i, -1, "");
            }
        }
        _first = start;
    }

    private void ObserveRow(int slot, INotifyPropertyChanged? source)
    {
        if (ReferenceEquals(_observed?[slot], source)) return;
        _observed ??= new INotifyPropertyChanged?[Capacity];
        _handlers ??= new PropertyChangedEventHandler[Capacity];
        if (_observed[slot] is { } previous) previous.PropertyChanged -= _handlers[slot];
        _observed[slot] = source;
        if (source == null) return;
        _handlers[slot] ??= (_, _) => Refresh(_indices[slot]);
        source.PropertyChanged += _handlers[slot];
    }

    private void Bind(int slot, int index)
    {
        T data = _read(index);
        string action = _action(data);
        if (string.IsNullOrEmpty(action)) throw new InvalidOperationException("A list row needs a stable action");
        _render(_layout.Rows[slot], data);
        if (_indices[slot] != index || !_page.HasRowAction(_layout.Rows[slot], action))
            _page.SetRowAction(_layout, slot, index, action);
        ObserveRow(slot, data as INotifyPropertyChanged);
        _indices[slot] = index;
        RowWrites++;
    }

    public bool Refresh(int index)
    {
        if (_disposed || (uint)index >= (uint)Count || _indices[index % Capacity] != index) return false;
        Bind(index % Capacity, index);
        return true;
    }

    public void EnsureVisible(int index)
    {
        if (_disposed || (uint)index >= (uint)Count) return;
        float top = index * _layout.Stride;
        if (top < Offset) ScrollTo(top);
        else if (top + _layout.RowHeight > Offset + _layout.Height)
            ScrollTo(top + _layout.RowHeight - _layout.Height);
    }

    public void Page(bool up) => ScrollTo(Offset + _layout.Height * (up ? -.75f : .75f));

    public void ScrollTo(float offset)
    {
        if (_disposed || !float.IsFinite(offset)) return;
        OnScroll(offset);
        _backend.SetListOffset(_layout, Offset);
    }

    public void OnScroll(float offset)
    {
        if (_disposed || _updating || !float.IsFinite(offset)) return;
        Offset = Math.Clamp(offset, 0, MaxOffset);
        UpdateWindow();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_source is INotifyCollectionChanged events) events.CollectionChanged -= Changed;
        if (_observed != null)
            for (int i = 0; i < Capacity; ++i) ObserveRow(i, null);
        _source = null;
        _page.ReleaseList(_layout, this);
    }
}

public sealed partial class UiDocument
{
    private Dictionary<string, IUiList>? _lists;
    private Dictionary<string, string>? _rowActions;

    public UiVirtualList<T> BindList<T>(string id, IReadOnlyList<T> source,
        Func<T, string> action, Action<string, T> render)
    {
        var result = BindList(id, source.Count, i => source[i], action, render);
        result.Observe(source);
        return result;
    }

    public UiVirtualList<T> BindList<T>(string id, int count, Func<int,T> read,
        Func<T,string> action, Action<string,T> render)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(UiDocument));
        if (_backend is not IUiListBackend backend) throw new NotSupportedException("Backend lacks list support");
        var layout = Layout.Lists[id];
        var list = new UiVirtualList<T>(this, backend, layout, read, action, render);
        (_lists ??= new(StringComparer.Ordinal)).Add(id, list);
        _rowActions ??= new(StringComparer.Ordinal);
        foreach (string row in layout.Rows) _rowActions[row] = "";
        try { list.Reset(count); return list; }
        catch { list.Dispose(); throw; }
    }

    internal void ReleaseList(UiListLayout layout, IUiList list)
    {
        if (_lists == null || !_lists.TryGetValue(layout.Id, out var bound) || bound != list) return;
        _lists.Remove(layout.Id);
        if (!_disposed)
            for (int i = 0; i < layout.Rows.Count; i++) SetRowAction(layout, i, -1, "");
    }

    public void ListScrolled(string id, float offset)
    {
        if (!_disposed && _lists != null && _lists.TryGetValue(id, out var list)) list.OnScroll(offset);
    }

    internal bool HasRowAction(string row, string action) =>
        _rowActions != null && _rowActions.TryGetValue(row, out var current) && current == action;

    internal void SetRowAction(UiListLayout layout, int slot, int index, string action)
    {
        string id = layout.Rows[slot];
        float top = index < 0 ? 0 : index * layout.Stride;
        ((IUiListBackend)_backend).BindListRow(layout, id, index, top, action);
        _rowActions![id] = action;
        SetVisible(id, index >= 0);
    }

    public string? RowForAction(string listId, string action)
    {
        if (!_disposed && _rowActions != null && action.Length != 0)
            foreach (var id in Layout.Lists[listId].Rows)
                if (_rowActions.TryGetValue(id, out var bound) && bound == action) return id;
        return null;
    }
}
