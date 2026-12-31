using System.Numerics;

namespace PalUiFramework;

/// <summary>Common value channels. Text includes plain text and discrete names such as Collapsed.</summary>
public readonly struct UiValue : IEquatable<UiValue>
{
    public readonly string? Text;
    public readonly Vector4 Data;
    internal readonly int Width;
    public UiValue(string text) { Text = text; Data = default; Width = 0; }
    public UiValue(float x) : this(new Vector4(x, 0, 0, 0), 1) { }
    public UiValue(float x, float y) : this(new Vector4(x, y, 0, 0), 2) { }
    public UiValue(Vector4 value) : this(value, 4) { }
    internal UiValue(Vector4 value, int width) { Data = value; Text = null; Width = width; }
    public bool Equals(UiValue other) => Width == other.Width && Text == other.Text && Data.Equals(other.Data);
    public bool IsShown => Text != "Hidden" && Text != "Collapsed";
}

public interface IUiBackend
{
    // Returning false must not commit the value to the diff cache.
    bool Apply(string id, string property, UiValue value);
    bool TryRead(string id, string property, out UiValue value);
}

/// <summary>Backends with disabled controls also filter actions delivered by host shortcuts.</summary>
public interface IUiActionFilter
{
    bool CanActivate(string action);
}

public static class UiChannel
{
    public const string Order = "ZOrder", Enabled = "IsEnabled";
    public const string Text = "Text", Visible = "Visibility", Progress = "Percent", Opacity = "RenderOpacity";
    public const string Translation = "RenderTransform.Translation", Scale = "RenderTransform.Scale";
    public const string Angle = "RenderTransform.Angle", Pivot = "RenderTransformPivot", Shear = "RenderTransform.Shear";
    public const string Color = "ColorAndOpacity", Fill = "FillColorAndOpacity";
}

/// <summary>One instance per mounted tree. Layout is reusable, all mutable state is local.</summary>
public sealed partial class UiDocument : IDisposable
{
    private readonly IUiBackend _backend;
    private readonly Dictionary<string, UiElement> _bound = new(StringComparer.Ordinal);
    private readonly Dictionary<(string, string), UiValue> _applied = new();
    private readonly Dictionary<(string, string), UiValue> _pending = new();
    private readonly List<(string, string)> _order = new();
    private readonly Queue<string> _clicks = new();
    private bool _disposed;
    public UiLayout Layout { get; }
    public UiPlayer Animations { get; }
    public event Action<string>? Clicked;
    public event Action? Disposed;
    private Dictionary<string, UiMaterial>? _materials;

    internal IUiContainers Containers => _disposed ? throw new ObjectDisposedException(nameof(UiDocument))
        : _backend as IUiContainers ?? throw new NotSupportedException("Backend lacks container support");

    internal UiMaterial? MaterialFor(string id) =>
        _materials != null && _materials.TryGetValue(id, out var material) ? material : null;

    public bool IsValid => !_disposed;

    private UiPlacement[]? _current, _scratch;
    private Vector2? _pendingViewport;
    private bool _arranging;
    private readonly UiFlow.Measurements? _metrics;
    public event Action? LayoutRequested;

    public void InvalidateText(string id)
    {
        if (!_disposed && _metrics?.Invalidate(id) == true) LayoutRequested?.Invoke();
    }
    public Vector2? Viewport { get; private set; }

    // Keep the template immutable. Resizing one page must not move a sibling
    // mounted from the same UiLayout, or invalidate a typed control handle.
    public bool TryGetPlacement(string id, out UiPlacement placement)
    {
        if (!_disposed && (_current ?? Layout.Flow?.Initial) is { } slots)
            foreach (var item in slots)
                if (item.Id == id) { placement = item; return true; }
        placement = default;
        return false;
    }

    /// <summary>Coalesces resize events. Ignore minimized or uninitialized views.</summary>
    public void RequestLayout(Vector2 viewport)
    {
        if (_disposed || Layout.Flow == null || !float.IsFinite(viewport.X) || !float.IsFinite(viewport.Y)
            || viewport.X <= 0 || viewport.Y <= 0) return;
        _pendingViewport = !_arranging && viewport == Viewport ? null : viewport;
    }

    /// <summary>Apply only changed slots. Called once before rendering, independently of the animation clock.</summary>
    public int FlushLayout()
    {
        if (_disposed || _arranging || Layout.Flow is not { } plan) return 0;
        if (_pendingViewport == null && _metrics?.Dirty != true) return 0;
        var viewport = _pendingViewport ?? Viewport ?? plan.InitialViewport;
        if (_backend is not IUiLayoutBackend target) throw new NotSupportedException("Backend lacks layout updates");
        _arranging = true;
        _pendingViewport = null;
        try
        {
            _current ??= (UiPlacement[])plan.Initial.Clone();
            _scratch ??= new UiPlacement[_current.Length];
            plan.Arrange(viewport, _scratch, _metrics);
            int writes = 0;
            for (int i = 0; i < _current.Length && !_disposed; ++i)
            {
                if (_current[i] == _scratch[i]) continue;
                target.ApplyLayout(_current[i], _scratch[i]);
                _current[i] = _scratch[i];
                writes++;
            }
            Viewport = viewport;
            return writes;
        }
        catch
        {
            // A partially applied frame must be retryable even if the host
            // subsequently returns to the previous viewport.
            Viewport = null;
            _pendingViewport ??= viewport;
            throw;
        }
        finally { _arranging = false; }
    }

    public void ResetScrollBox(string id)
    {
        if (_lists != null && _lists.TryGetValue(id, out var list)) list.ScrollTo(0);
        else Containers.ResetScrollBox(id);
    }
    public void ScrollScrollBoxBy(string id, float delta)
    {
        if (_lists != null && _lists.TryGetValue(id, out var list)) list.ScrollTo(list.Offset + delta);
        else Containers.ScrollScrollBoxBy(id, delta);
    }

    public void EnsureScrollElementVisible(string scroll, string element)
    {
        if (!_disposed && _backend is IUiScrollTarget target) target.EnsureScrollElementVisible(scroll, element);
    }

    public void SetOrder(string id, int order) => Set(id, UiChannel.Order, new UiValue(order));
    // Godot and uGUI use sibling order for hit testing. Count siblings
    // below this item, preserving the original order for equal priorities.
    public int SiblingIndex(string id, int order)
    {
        if (!Layout.Elements.TryGetValue(id, out var node) || node.Parent == null) return 0;
        bool before = true;
        int index = 0;
        foreach (var sibling in node.Parent.Children)
        {
            if (sibling == node) { before = false; continue; }
            var z = _applied.TryGetValue((sibling.Id, UiChannel.Order), out var applied)
                ? (int)applied.Data.X : sibling.Slot.ZOrder;
            if (z < order || (z == order && before)) ++index;
        }
        return index;
    }

    public void SetButtonEnabled(string id, bool enabled) => Set(id, UiChannel.Enabled, new UiValue(enabled ? 1 : 0));

    public void BindMaterial(string id, UiMaterial material)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(UiDocument));
        if (!Layout.Elements.TryGetValue(id, out var node) || node.Kind != UiKind.Image)
            throw new ArgumentException($"No image named '{id}'.", nameof(id));
        _materials ??= new(StringComparer.Ordinal);
        if (_materials.TryGetValue(id, out var bound) && bound != material)
            throw new InvalidOperationException($"Image '{id}' already has a material instance.");
        _materials[id] = material;
    }

    public UiDocument(UiLayout layout, IUiBackend backend)
    {
        Layout = layout;
        Viewport = layout.Flow?.InitialViewport;
        _backend = backend;
        _metrics = layout.Flow?.CreateMeasurements(backend);
        Animations = new UiPlayer(this);
    }

    public T Get<T>(string id) where T : UiElement
    {
        if (_disposed) throw new ObjectDisposedException(nameof(UiDocument));
        if (!_bound.TryGetValue(id, out var handle))
        {
            if (!Layout.Elements.TryGetValue(id, out var node))
                throw new KeyNotFoundException($"No UI element named '{id}'.");
            handle = node.Kind switch
            {
                UiKind.Button => new UiButton(this, node),
                UiKind.EditBox => new UiEditBox(this, node),
                UiKind.Text or UiKind.RichText => new UiText(this, node),
                UiKind.ProgressBar => new UiProgress(this, node),
                UiKind.Image => new UiImage(this, node),
                UiKind.Switcher => new UiSwitcher(this, node),
                UiKind.ScrollBox => new UiScrollBox(this, node),
                _ => new UiElement(this, node)
            };
            _bound.Add(id, handle);
        }
        return handle as T ?? throw new InvalidOperationException($"'{id}' is {handle.Node.Kind}, expected {typeof(T).Name}.");
    }

    public bool SetText(string id, string text) => Set(id, UiChannel.Text, new UiValue(text ?? ""));
    public bool SetVisible(string id, bool visible) => Set(id, UiChannel.Visible, new UiValue(visible ? "Visible" : "Collapsed"));
    public bool SetProgress(string id, float fraction) => Set(id, UiChannel.Progress, new UiValue(Math.Clamp(fraction, 0, 1)));
    public bool SetOpacity(string id, float opacity) => Set(id, UiChannel.Opacity, new UiValue(Math.Clamp(opacity, 0, 1)));

    public bool Set(string id, string property, UiValue value)
    {
        if (_disposed || !Layout.Elements.TryGetValue(id, out var node)) return false;
        var key = (id, property);
        // A later immediate write supersedes a queued value on the same channel.
        if (_pending.ContainsKey(key)) _pending[key] = value;
        if (node.Kind == UiKind.EditBox && property == UiChannel.Text)
            return _backend.Apply(id, property, value) && !_disposed;
        // Material instances may be edited directly or shared by several images.
        // Their own value cache is authoritative across all these writers.
        if (_materials != null && property.StartsWith(UiMaterial.Prefix, StringComparison.Ordinal)
            && _materials.TryGetValue(id, out var material)) return material.TryWrite(property, value);
        if (_applied.TryGetValue(key, out var old) && old.Equals(value)) return true;
        if (!_backend.Apply(id, property, value) || _disposed) return false;
        _applied[key] = value;
        if (property == UiChannel.Text) InvalidateText(id);
        return true;
    }

    // For engine-owned properties (e.g. localized FText or native animation) the next write must win.
    public void Invalidate(string id, string property) => _applied.Remove((id, property));

    internal bool Capture(string id, string property, int width, out UiValue value) =>
        _materials != null && property.StartsWith(UiMaterial.Prefix, StringComparison.Ordinal)
            && _materials.TryGetValue(id, out var material)
            ? material.TryRead(property, out value) && value.Width == width : _backend.TryRead(id, property, out value);

    public void Queue(string id, string property, UiValue value)
    {
        if (_disposed) return;
        var key = (id, property);
        if (!_pending.ContainsKey(key)) _order.Add(key);
        _pending[key] = value;
    }

    public bool FlushChanges()
    {
        bool ok = true;
        for (int i = 0; i < _order.Count; i++)
        {
            var key = _order[i];
            ok &= Set(key.Item1, key.Item2, _pending[key]);
        }
        _order.Clear();
        _pending.Clear();
        FlushLayout();
        return ok;
    }

    // Legacy listeners dispatch immediately. A polling page owns a bounded FIFO instead.
    public bool TryShortcut(string key)
    {
        if (_disposed || !Layout.KeyActions.TryGetValue(key, out var action)) return false;
        Click(action);
        return true;
    }

    public void Click(string action)
    {
        if (_disposed || string.IsNullOrEmpty(action)) return;
        if (_applied.TryGetValue((action, UiChannel.Enabled), out var enabled) && enabled.Data.X == 0) return;
        if (_backend is IUiActionFilter filter && !filter.CanActivate(action)) return;
        if (_rowActions != null && _rowActions.TryGetValue(action, out string? logical))
        {
            if (logical.Length == 0) return;
            action = logical;
        }
        if (_bound.TryGetValue(action, out var element) && element is UiButton button && button.Dispatch()) return;
        if (Clicked != null) { Clicked(action); return; }
        if (_clicks.Count == Layout.ClickQueueSize) _clicks.Dequeue();
        _clicks.Enqueue(action);
    }

    public bool TryConsumeClick(out string action)
    {
        if (_clicks.Count != 0) { action = _clicks.Dequeue(); return true; }
        action = "";
        return false;
    }

    public void ClearClicks() => _clicks.Clear();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_lists != null)
            foreach (var list in _lists.Values.ToArray()) list.Dispose();
        _rowActions?.Clear();
        _scope?.Remove(this);
        _scope = null;
        _local = null;
        _colors?.Clear();
        Clicked = null;
        LayoutRequested = null;
        foreach (var handle in _bound.Values)
            if (handle is UiButton button) button.Detach();
            else if (handle is UiEditBox edit) edit.Detach();
        _bound.Clear();
        Animations.Clear();
        ClearClicks();
        _pending.Clear();
        _applied.Clear();
        _order.Clear();
        _materials?.Clear();
        var disposed = Disposed;
        Disposed = null;
        disposed?.Invoke();
    }
}
