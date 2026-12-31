using System.Numerics;
using System.Text.Json;

namespace PalUiFramework;

/// <summary>Color is the foreground on a button, or the fill/tint on a border or image.</summary>
public readonly record struct UiPalette
{
    public Vector4 Color { get; }
    public Vector4 Normal { get; }
    public Vector4 Hovered { get; }
    public Vector4 Pressed { get; }
    public Vector4 Disabled { get; }

    internal UiPalette(Vector4 color, Vector4 normal, Vector4 hovered, Vector4 pressed, Vector4 disabled) =>
        (Color, Normal, Hovered, Pressed, Disabled) = (color, normal, hovered, pressed, disabled);

    internal static UiPalette From(JsonElement props)
    {
        var normal = UiJson.Color(props, "normalColor", new Vector4(.16f, .22f, .34f, 1));
        Vector4 Shade(float k) => Vector4.Min(Vector4.One, normal * new Vector4(k, k, k, 1));
        return new UiPalette(UiJson.Color(props, "color", Vector4.One), normal,
            UiJson.Color(props, "hoverColor", Shade(1.4f)), UiJson.Color(props, "pressedColor", Shade(.7f)),
            UiJson.Color(props, "disabledColor", Shade(.5f)));
    }
}

public interface IUiThemeBackend
{
    void ApplyPalette(string id, in UiPalette palette);
}

/// <summary>Immutable role overrides. Unspecified fields retain the lower layer.</summary>
public sealed class UiTheme
{
    private sealed class Entry
    {
        public Vector4? Color, Normal, Hovered, Pressed, Disabled;
        public UiPalette Overlay(UiPalette current) => new(Color ?? current.Color, Normal ?? current.Normal,
            Hovered ?? current.Hovered, Pressed ?? current.Pressed, Disabled ?? current.Disabled);
    }

    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private UiTheme() { }

    public static UiTheme Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var theme = new UiTheme();
        if (document.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException("Expected theme roles");
        foreach (var role in document.RootElement.EnumerateObject())
        {
            var entry = new Entry();
            if (role.Value.ValueKind != JsonValueKind.Object || !theme._entries.TryAdd(role.Name, entry))
                throw new JsonException($"Invalid or duplicate theme role '{role.Name}'");
            foreach (var item in role.Value.EnumerateObject())
            {
                var data = item.Value;
                if (data.ValueKind != JsonValueKind.Array || data.GetArrayLength() is not (3 or 4) ||
                    data.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.Number ||
                        !x.TryGetSingle(out var f) || !(f >= 0 && f <= 1)))
                    throw new JsonException($"Expected RGB or RGBA for '{role.Name}.{item.Name}'");
                var value = UiJson.Color(role.Value, item.Name, Vector4.One);
                switch (item.Name)
                {
                    case "color": entry.Color = value; break;
                    case "normalColor": entry.Normal = value; break;
                    case "hoverColor": entry.Hovered = value; break;
                    case "pressedColor": entry.Pressed = value; break;
                    case "disabledColor": entry.Disabled = value; break;
                    default: throw new JsonException($"Unknown theme field '{item.Name}'");
                }
            }
        }
        return theme;
    }

    internal UiPalette Resolve(string role, UiPalette current) =>
        _entries.TryGetValue(role, out var entry) ? entry.Overlay(current) : current;
}

/// <summary>Owned by a viewport or a related group of pages. No global mutable theme.</summary>
public sealed class UiThemeScope
{
    private readonly HashSet<UiDocument> _pages = new();
    public UiTheme? Current { get; private set; }
    public int Count => _pages.Count;

    public void SetTheme(UiTheme? theme)
    {
        Current = theme;
        foreach (var page in _pages.ToArray()) page.RefreshTheme();
    }

    internal void Add(UiDocument document) => _pages.Add(document);
    internal void Remove(UiDocument document) => _pages.Remove(document);
}

public sealed partial class UiDocument
{
    private UiThemeScope? _scope;
    private UiTheme? _local;
    private Dictionary<string, UiPalette>? _colors;
    private string? _selectedElement;

    // The selected button retains its hover/press states across theme changes.
    public void SetSelectedElement(string? id)
    {
        if (_disposed || _selectedElement == id) return;
        _selectedElement = id;
        RefreshTheme();
    }

    public void BindTheme(UiThemeScope? scope)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(UiDocument));
        _scope?.Remove(this);
        _scope = scope;
        _scope?.Add(this);
        RefreshTheme();
    }

    public void SetLocalTheme(UiTheme? theme)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(UiDocument));
        _local = theme;
        RefreshTheme();
    }

    internal void RefreshTheme()
    {
        if (_disposed || _backend is not IUiThemeBackend target) return;
        foreach (var node in Layout.Elements.Values)
        {
            if (node.Kind is not (UiKind.Text or UiKind.Button or UiKind.Border or UiKind.Image)) continue;
            string role = UiJson.GetString(node.Properties, "themeRole", "");
            if (role.Length == 0) continue;
            var original = UiPalette.From(node.Properties);
            var next = _scope?.Current?.Resolve(role, original) ?? original;
            next = _local?.Resolve(role, next) ?? next;
            if (node.Id == _selectedElement && UiJson.GetString(node.Properties, "selectionRole", "") is { Length: > 0 } selected)
            {
                next = new UiPalette(UiJson.Color(node.Properties, "selectedColor", next.Color),
                    next.Normal, next.Hovered, next.Pressed, next.Disabled);
                next = _scope?.Current?.Resolve(selected, next) ?? next;
                next = _local?.Resolve(selected, next) ?? next;
            }
            var previous = _colors != null && _colors.TryGetValue(node.Id, out var applied) ? applied : original;
            if (next == previous) continue;
            target.ApplyPalette(node.Id, next);
            if (_disposed) return;
            (_colors ??= new(StringComparer.Ordinal))[node.Id] = next;
            Invalidate(node.Id, UiChannel.Color);
        }
    }
}
