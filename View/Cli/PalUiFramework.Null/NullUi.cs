using System.Numerics;

namespace PalUiFramework.Null;

/// <summary>A viewport-local document backend. Input uses logical button IDs.
/// No display server, text metrics, GPU handles or platform input are required.</summary>
public sealed class NullUi : PalUiHost<NullSurface>, IDisposable
{
    private readonly List<NullSurface> _pages = new();
    private readonly Func<string, string, string>? _load;

    public NullUi(Func<string, string, string>? load = null) => _load = load;
    private Vector2? _viewport;
    public Vector2? Viewport
    {
        get => _viewport;
        set
        {
            if (value is { } size)
            {
                if (size.X <= 0 || size.Y <= 0 || !float.IsFinite(size.X) || !float.IsFinite(size.Y)) return;
                foreach (var page in _pages) page.Document.RequestLayout(size);
            }
            _viewport = value;
        }
    }

    public int FlushLayout()
    {
        int writes = 0;
        foreach (var page in _pages) writes += page.Document.FlushLayout();
        return writes;
    }
    public int Count => _pages.Count;
    public NullSurface? Top => _pages.LastOrDefault(p => p.Visible);
    public override string LoadLayout(string group, string name) =>
        _load?.Invoke(group, name) ?? throw new InvalidOperationException("Supply a layout resolver");

    public NullSurface Mount(string json, UiInteraction input = UiInteraction.Modal)
    {
        var surface = new NullSurface(UiLayout.Parse(json, Viewport), input, this);
        surface.Document.FlushLayout();
        _pages.Add(surface);
        return surface;
    }

    protected override NullSurface Create(UiPageSpec spec) => Mount(spec.Json, spec.Interaction);

    protected override void BindImages(NullSurface surface, IReadOnlyDictionary<string, UiImageSource> images)
    {
        foreach (var (id, image) in images)
        {
            if (surface.Document.Layout.Elements[id].Kind != UiKind.Image)
                throw new InvalidDataException($"Invalid image target {id}");
            if (image.Material != null) surface.Document.BindMaterial(id, image.Material);
        }
    }

    internal void Remove(NullSurface page) => _pages.Remove(page);

    internal bool ReceivesInput(NullSurface page)
    {
        for (int i = _pages.Count - 1; i >= 0; --i)
        {
            var current = _pages[i];
            if (!current.Visible || current.Input == UiInteraction.Passive) continue;
            if (current == page) return true;
            if (current.Input == UiInteraction.Modal) return false;
        }
        return false;
    }

    public void Dispose()
    {
        while (_pages.Count > 0) _pages[^1].Dispose();
    }
}

public sealed class NullSurface : IUiSurface, IUiMenuPage, IUiActionFilter, IUiLayoutBackend, IUiTextMetrics, IUiThemeBackend, IUiListBackend
{
    private readonly NullUi _host;
    private readonly Dictionary<(string, string), UiValue> _values = new();
    private readonly Dictionary<string, float> _scroll = new();
    private readonly Dictionary<UiNode, UiNode> _parents = new();
    private readonly Dictionary<UiNode, UiNode> _selected = new();
    public UiDocument Document { get; }
    public bool IsValid => Document.IsValid;
    public bool Visible { get; private set; } = true;
    public UiInteraction Input { get; }
    public int Writes { get; private set; }
    public int LayoutWrites { get; private set; }
    public int TextMeasures { get; private set; }
    public int PaletteWrites { get; private set; }
    public Dictionary<string, UiPalette> Palettes { get; } = new();
    public void ApplyPalette(string id, in UiPalette palette)
    {
        Palettes[id] = palette;
        PaletteWrites++;
    }

    // Deterministic estimates for headless tests only. No platform font is loaded.
    public Vector2 MeasureText(string id, int fontSize, float wrapWidth)
    {
        TextMeasures++;
        string text = Text(id);
        if (text.Length == 0) return default;
        float line = 0, widest = 0;
        int count = 1;
        foreach (var rune in text.EnumerateRunes())
        {
            float advance = rune.IsAscii ? fontSize * .55f : fontSize;
            if (rune.Value == '\n' || (wrapWidth > 0 && line > 0 && line + advance > wrapWidth))
            {
                count++;
                line = 0;
            }
            if (rune.Value != '\n') line += advance;
            widest = Math.Max(widest, line);
        }
        return new Vector2(widest, count * fontSize * 1.2f);
    }
    public void ApplyLayout(in UiPlacement previous, in UiPlacement next) => LayoutWrites++;

    internal NullSurface(UiLayout layout, UiInteraction input, NullUi host)
    {
        _host = host;
        Input = input;
        Document = new UiDocument(layout, this);
        void Index(UiNode node)
        {
            if (node.Kind == UiKind.Switcher && node.Children.Count > 0) _selected[node] = node.Children[0];
            foreach (var child in node.Children) { _parents.Add(child, node); Index(child); }
        }
        Index(layout.Root);
    }

    public bool Apply(string id, string channel, UiValue value)
    {
        if (!IsValid || !Document.Layout.Elements.ContainsKey(id)) return false;
        _values[(id, channel)] = value;
        Writes++;
        return true;
    }

    public bool TryRead(string id, string channel, out UiValue value)
    {
        if (_values.TryGetValue((id, channel), out value)) return true;
        if (!IsValid || !Document.Layout.Elements.TryGetValue(id, out var node)) return false;
        var p = node.Properties;
        value = channel switch
        {
            UiChannel.Text => new UiValue(UiJson.GetString(p, "text", "")),
            UiChannel.Visible => new UiValue(node.Visible ? "Visible" : "Collapsed"),
            UiChannel.Scale => new UiValue(1, 1),
            UiChannel.Enabled => new UiValue(1),
            UiChannel.Opacity => new UiValue(UiJson.GetNumber(p, "renderOpacity", 1)),
            UiChannel.Color => new UiValue(UiJson.Color(p, "color", Vector4.One)),
            _ => new UiValue(0)
        };
        return true;
    }

    public string Text(string id) => TryRead(id, UiChannel.Text, out var text) ? text.Text ?? "" : "";

    public bool IsVisible(string id)
    {
        if (!Visible || !IsValid || !Document.Layout.Elements.TryGetValue(id, out var node)) return false;
        while (true)
        {
            if (node.Id.Length == 0 ? !node.Visible : !TryRead(node.Id, UiChannel.Visible, out var show) || !show.IsShown)
                return false;
            if (!_parents.TryGetValue(node, out var parent)) return true;
            if (_selected.TryGetValue(parent, out var active) && node != active) return false;
            node = parent;
        }
    }

    public bool CanActivate(string action) => _host.ReceivesInput(this) &&
        (!Document.Layout.Elements.ContainsKey(action) || IsVisible(action) &&
            TryRead(action, UiChannel.Enabled, out var enabled) && enabled.Data.X != 0);

    public bool Press(string id)
    {
        if (!Document.Layout.Elements.TryGetValue(id, out var node) || node.Kind != UiKind.Button || !CanActivate(id))
            return false;
        Document.Click(id);
        return true;
    }

    public void SetRootVisible(bool visible) => Visible = visible;
    public void PumpInput() { }
    public bool ReadKey(UiKey key, bool held) => false;
    public bool SetSwitcherPage(string id, string page)
    {
        var items = Document.Layout.Elements;
        if (!items.TryGetValue(id, out var container) || container.Kind != UiKind.Switcher ||
            !items.TryGetValue(page, out var child) || !container.Children.Contains(child)) return false;
        if (!_selected.TryGetValue(container, out var active) || active != child) Document.ClearClicks();
        _selected[container] = child;
        return true;
    }

    private readonly Dictionary<string, float> _extents = new();
    private readonly Dictionary<string, float> _rowTops = new();
    public float RowTop(string row) => _rowTops[row];
    public float ListExtent(string id) => _extents[id];
    public void SetListExtent(UiListLayout list, int count, float height) => _extents[list.Id] = height;
    public void SetListOffset(UiListLayout list, float offset) => _scroll[list.Id] = offset;
    public void BindListRow(UiListLayout list, string row, int index, float top, string action) => _rowTops[row] = top;
    public float ScrollOffset(string id) => _scroll.GetValueOrDefault(id);
    public void ScrollScrollBoxBy(string id, float delta)
    {
        if (Document.Layout.Lists.ContainsKey(id)) Document.ScrollScrollBoxBy(id, delta);
        else _scroll[id] = Math.Max(0, ScrollOffset(id) + delta);
    }
    public void ResetScrollBox(string id) => _scroll[id] = 0;
    public void EnsureScrollElementVisible(string scroll, string element)
    {
        var viewport = Document.Layout.Elements[scroll].Slot;
        var slot = Document.Layout.Elements[element].Slot;
        float height = Document.TryGetPlacement(scroll, out var current) ? current.Size.Y : viewport.Size.Y;
        float top = ScrollOffset(scroll);
        if (slot.Position.Y < top) _scroll[scroll] = slot.Position.Y;
        else if (slot.Position.Y + slot.Size.Y > top + height)
            _scroll[scroll] = slot.Position.Y + slot.Size.Y - height;
    }

    public void Dispose()
    {
        _host.Remove(this);
        Document.Dispose();
    }
}
