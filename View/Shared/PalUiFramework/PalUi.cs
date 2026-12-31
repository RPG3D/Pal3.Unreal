namespace PalUiFramework;

// Semantic layers have different numeric orders in each engine.
public enum UiLayer { SceneLabel, SceneEffect, Hud, Menu, Transition }
public enum UiInteraction { Passive, Overlay, Modal }
public enum UiKey
{
    Escape, Enter, Space, Tab, Backspace, Delete, Home, End, PageUp, PageDown, Left, Right, Up, Down,
    A, B, C, D, E, F, G, H, I, J, K, L, M, N, O, P, Q, R, S, T, U, V, W, X, Y, Z
}

public readonly struct UiShortcut
{
    public UiKey Key { get; }
    public string Action { get; }
    public bool Held { get; }
    public UiShortcut(UiKey key, string action, bool held = false) => (Key, Action, Held) = (key, action, held);
}

/// <summary>A mount request contains no controls, file paths or GPU objects.</summary>
public sealed class UiPageSpec
{
    public string Name { get; }
    public string Json { get; }
    public UiLayer Layer { get; }
    public UiInteraction Interaction { get; }
    public IReadOnlyList<UiShortcut> Shortcuts { get; }
    public IReadOnlyDictionary<string, UiImageSource>? Images { get; }
    public string? InitialClip { get; }

    public UiPageSpec(string name, string json, UiLayer layer, UiInteraction interaction,
        IReadOnlyList<UiShortcut>? shortcuts = null, IReadOnlyDictionary<string, UiImageSource>? images = null,
        string? initialClip = null)
    {
        Name = name;
        Json = json;
        Layer = layer;
        Interaction = interaction;
        Shortcuts = shortcuts ?? Array.Empty<UiShortcut>();
        Images = images;
        InitialClip = initialClip;
        if (interaction == UiInteraction.Passive && Shortcuts.Count != 0)
            throw new ArgumentException("A passive page cannot own shortcuts.");
    }
}

/// <summary>Injected per viewport. Shared presenters never look up an engine singleton.</summary>
public interface IPalUi
{
    string LoadLayout(string group, string name);
    UiPage Open(UiPageSpec spec);
}

/// <summary>Imperative operations on containers use the native scroll and switcher implementation.</summary>
public interface IUiContainers
{
    bool SetSwitcherPage(string id, string page);
    void ScrollScrollBoxBy(string id, float delta);
    void ResetScrollBox(string id);
}

/// <summary>Pull-based hosts drain native clicks in PumpInput.</summary>
public interface IUiSurface : IUiBackend, IUiContainers, IUiPage
{
    void PumpInput();
    bool ReadKey(UiKey key, bool held);
}

/// <summary>Event and polling backends feed the same action set. Repeated presses within a poll coalesce.</summary>
public sealed class UiActions
{
    private readonly IReadOnlyList<UiShortcut> _bindings;
    private readonly HashSet<string> _pending = new(StringComparer.Ordinal);
    private readonly HashSet<string> _active = new(StringComparer.Ordinal);
    private bool _closed;
    internal UiActions(IReadOnlyList<UiShortcut> bindings) => _bindings = bindings;

    public bool Press(UiKey key)
    {
        if (_closed) return false;
        bool handled = false;
        for (int i = 0; i < _bindings.Count; i++)
        {
            var binding = _bindings[i];
            if (binding.Key != key || binding.Held) continue;
            _pending.Add(binding.Action);
            handled = true;
        }
        return handled;
    }

    internal void Poll(IUiSurface surface)
    {
        _active.Clear();
        for (int i = 0; i < _bindings.Count; i++)
        {
            var binding = _bindings[i];
            if (_pending.Contains(binding.Action) || surface.ReadKey(binding.Key, binding.Held))
                _active.Add(binding.Action);
        }
        _pending.Clear();
    }

    public bool IsActive(string action) => _active.Contains(action);
    public void Clear() { _pending.Clear(); _active.Clear(); }
    internal void Close() { _closed = true; Clear(); }
}

/// <summary>The page owns its native tree. The caller advances its clock exactly once.</summary>
public sealed class UiPage : IDisposable
{
    private readonly IUiSurface _surface;
    private readonly bool _interactive;
    private bool _closed;
    public UiDocument Document => _surface.Document;
    public UiActions Actions { get; }

    internal UiPage(IUiSurface surface, UiPageSpec spec)
    {
        _surface = surface;
        _interactive = spec.Interaction != UiInteraction.Passive;
        Actions = new UiActions(spec.Shortcuts);
    }

    public UiActions PollInput()
    {
        if (!_closed && _interactive)
        {
            _surface.PumpInput();
            if (!_closed) Actions.Poll(_surface);
        }
        return Actions;
    }

    public void Tick(double delta)
    {
        if (_closed) return;
        Document.Animations.Tick(delta);
        if (!_closed) Document.FlushChanges();
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        Actions.Close();
        _surface.Dispose();
    }
}

/// <summary>Publish a page only after its images, input and frame zero are ready.</summary>
public abstract class PalUiHost<TSurface> : IPalUi where TSurface : class, IUiSurface
{
    public abstract string LoadLayout(string group, string name);
    protected abstract TSurface Create(UiPageSpec spec);
    protected abstract void BindImages(TSurface surface, IReadOnlyDictionary<string, UiImageSource> images);
    protected virtual void BindInput(TSurface surface, UiActions actions) { }

    public UiPage Open(UiPageSpec spec)
    {
        var surface = Create(spec);
        var page = new UiPage(surface, spec);
        try
        {
            if (spec.Images is { Count: > 0 } images) BindImages(surface, images);
            if (spec.Shortcuts.Count != 0) BindInput(surface, page.Actions);
            if (spec.InitialClip is { } clip && !page.Document.Animations.Play(clip))
                throw new InvalidOperationException($"Cannot bind animation '{clip}' on '{spec.Name}'.");
            return page;
        }
        catch { page.Dispose(); throw; }
    }
}
