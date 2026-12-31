using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PalUiFramework;

/// <summary>A resolved canvas slot in logical coordinates. For a scroll box
/// with a text child, FontSize refers to that child. Zero uses the native default.</summary>
public readonly record struct UiPlacement
{
    public string Id { get; }
    public Vector2 Position { get; }
    public Vector2 Size { get; }
    public int FontSize { get; }

    internal UiPlacement(string id, Vector2 position, Vector2 size, int fontSize) =>
        (Id, Position, Size, FontSize) = (id, position, size, fontSize);
}

/// <summary>Implementations update existing controls, leaving document state intact.</summary>
public interface IUiLayoutBackend
{
    void ApplyLayout(in UiPlacement previous, in UiPlacement next);
}

/// <summary>Current native caption, measured in design units. Zero width requests unwrapped text.</summary>
public interface IUiTextMetrics
{
    Vector2 MeasureText(string id, int fontSize, float wrapWidth);
}

/// <summary>Immutable, measured flow tree. Only the initial native mount uses JSON.
/// Every document has its own output buffer for later viewport changes.</summary>
internal sealed class UiFlow
{
    internal static bool IsGroup(string? type) => type is "row" or "column" or "stack";

    private readonly Box _root;
    private readonly int _boxCount;
    private readonly TextItem[] _text;
    private readonly bool _hasWrapping;
    private readonly record struct TextItem
    {
        internal int Index { get; }
        internal string Id { get; }
        internal int Font { get; }
        internal bool Wrap { get; }
        internal float Inset { get; }

        internal TextItem(int index, string id, int font, bool wrap, float inset) =>
            (Index, Id, Font, Wrap, Inset) = (index, id, font, wrap, inset);
    }

    internal Measurements? CreateMeasurements(IUiBackend backend) =>
        _text.Length != 0 && backend is IUiTextMetrics service ? new Measurements(this, service) : null;

    // Caches belong to the document. A new label only invalidates its own
    // entry, while a changed line width invalidates wrapped height.
    internal sealed class Measurements
    {
        private readonly UiFlow _flow;
        private readonly IUiTextMetrics _service;
        private readonly float[] _width;
        internal readonly Vector2[] Content, Preferred;
        internal bool Dirty { get; private set; } = true;

        internal Measurements(UiFlow flow, IUiTextMetrics service)
        {
            _flow = flow;
            _service = service;
            _width = new float[flow._text.Length];
            Array.Fill(_width, -1f);
            Content = new Vector2[flow.Initial.Length];
            Preferred = new Vector2[flow._boxCount];
        }

        internal bool Invalidate(string id)
        {
            for (int i = 0; i < _flow._text.Length; ++i)
            {
                if (_flow._text[i].Id != id) continue;
                _width[i] = -1;
                Dirty = true;
                return true;
            }
            return false;
        }

        internal void Measure(UiPlacement[]? slots, float scale)
        {
            if (slots == null) Dirty = false;
            for (int i = 0; i < _flow._text.Length; ++i)
            {
                var item = _flow._text[i];
                if (item.Wrap != (slots != null)) continue;
                float width = slots == null ? 0 : Math.Max(1, slots[item.Index].Size.X / scale);
                if (Math.Abs(_width[i] - width) < .001f) continue;
                var size = _service.MeasureText(item.Id, item.Font, width);
                if (!float.IsFinite(size.X) || !float.IsFinite(size.Y) || size.X < 0 || size.Y < 0)
                    throw new InvalidOperationException($"Invalid text metrics for {item.Id}");
                Content[item.Index] = item.Wrap ? new Vector2(0, MathF.Ceiling(size.Y) + item.Inset)
                    : new Vector2(MathF.Ceiling(size.X) + item.Inset, 0);
                _width[i] = width;
            }
            _flow._root.Measure(this);
        }
    }

    private readonly Vector2 _basis;
    private readonly float _maxScale;
    internal Vector2 MinimumSize => _root.Min;
    internal Vector2 InitialViewport { get; }
    internal UiPlacement[] Initial { get; }

    internal UiFlow(JsonObject document, Vector2? viewport)
    {
        var leaves = new List<JsonObject>();
        var labels = new List<TextItem>();
        int boxCount = 0;
        _root = new Box(document["root"]!.AsObject(), leaves, labels, ref boxCount);
        _boxCount = boxCount;
        _text = labels.ToArray();
        _hasWrapping = labels.Exists(static t => t.Wrap);
        var design = Pair(document, "designSize", _root.Min);
        if (design.X <= 0 || design.Y <= 0) throw new JsonException("Flow needs a positive designSize or minimum size");
        _basis = Vector2.Max(_root.Min, design);
        _maxScale = Number(document["maxScale"], "maxScale", float.MaxValue);
        if (_maxScale == 0) throw new JsonException("maxScale must be positive");
        InitialViewport = viewport ?? design;
        Initial = new UiPlacement[leaves.Count];
        float scale = Arrange(InitialViewport, Initial);
        var controls = new JsonArray();
        for (int i = 0; i < Initial.Length; i++)
        {
            var slot = Initial[i];
            var leaf = leaves[i].DeepClone().AsObject();
            leaf.Remove("grow");
            leaf.Remove("minSize");
            leaf.Remove("maxSize");
            leaf["id"] = slot.Id;
            leaf["position"] = new JsonArray(slot.Position.X, slot.Position.Y);
            leaf["size"] = new JsonArray(slot.Size.X, slot.Size.Y);
            Box.ScaleFonts(leaf, scale);
            controls.Add(leaf);
        }
        document["root"] = new JsonObject { ["type"] = "canvas", ["children"] = controls };
    }

    internal float Arrange(Vector2 size, UiPlacement[] output, Measurements? metrics = null)
    {
        if (size.X <= 0 || size.Y <= 0 || !float.IsFinite(size.X) || !float.IsFinite(size.Y))
            throw new ArgumentOutOfRangeException(nameof(size));
        float scale = Math.Min(_maxScale, Math.Min(size.X / _basis.X, size.Y / _basis.Y));
        if (scale <= 0 || !float.IsFinite(scale)) throw new JsonException("Invalid flow scale");
        metrics?.Measure(null, scale);
        if (metrics != null && _hasWrapping)
        {
            // Width allocation never depends on text height. One provisional
            // pass gives wrapping its exact available width, without feedback.
            _root.Arrange(Vector2.Zero, size / scale, scale, output, metrics);
            metrics.Measure(output, scale);
        }
        _root.Arrange(Vector2.Zero, size / scale, scale, output, metrics);
        return scale;
    }

    private static float Number(JsonNode? value, string name, float fallback = 0)
    {
        if (value == null) return fallback;
        if (value is JsonValue n && n.TryGetValue<float>(out var f) && float.IsFinite(f) && f >= 0) return f;
        throw new JsonException($"Expected a finite non-negative number in {name}");
    }

    private static Vector2 Pair(JsonObject obj, string name, Vector2 fallback)
    {
        if (obj[name] == null) return fallback;
        if (obj[name] is not JsonArray { Count: 2 } pair || pair[0] == null || pair[1] == null)
            throw new JsonException($"Expected [width,height] in {name}");
        return new Vector2(Number(pair[0], name), Number(pair[1], name));
    }

    private sealed class Box
    {
        private readonly int _index, _box;
        private readonly string _id = "";
        private readonly float? _fontSize;
        private readonly Box[] _children = Array.Empty<Box>();
        private readonly string? _group;
        private readonly Vector2 _inset, _padding;
        private readonly float _gap, _grow;
        private readonly Vector2 _max;
        internal Vector2 Min { get; }

        internal Box(JsonObject source, List<JsonObject> leaves, List<TextItem> labels, ref int count)
        {
            _box = count++;
            _grow = Number(source["grow"], "grow");
            _max = Pair(source, "maxSize", new Vector2(float.MaxValue));
            Min = Pair(source, "minSize", Vector2.Zero);
            string? type = (string?)source["type"];
            if (source.ContainsKey("position") || source.ContainsKey("anchor") || source.ContainsKey("size"))
                throw new JsonException($"Use minSize, maxSize and grow for flow item '{source["id"] ?? type}'");

            if (IsGroup(type))
            {
                _group = type;
                if (source.ContainsKey("id") || source.ContainsKey("child") || source["children"] is not JsonArray children)
                    throw new JsonException($"{type} is an anonymous layout group with a children array");
                _gap = Number(source["gap"], "gap");
                if (source["padding"] is { } padding)
                {
                    if (padding is not JsonArray { Count: 4 } p || p.Any(n => n == null))
                        throw new JsonException("Expected padding [left,top,right,bottom]");
                    _inset = new Vector2(Number(p[0], "padding"), Number(p[1], "padding"));
                    _padding = _inset + new Vector2(Number(p[2], "padding"), Number(p[3], "padding"));
                }
                _children = new Box[children.Count];
                for (int i = 0; i < children.Count; ++i)
                    _children[i] = new Box(children[i] as JsonObject ??
                        throw new JsonException("Expected a flow child object"), leaves, labels, ref count);
                Min = Vector2.Max(Min, GroupSize(null));
            }
            else
            {
                _index = leaves.Count;
                leaves.Add(source);
                // Decorative leaves also need a stable native handle after resize.
                var name = (string?)source["id"];
                _id = string.IsNullOrEmpty(name) ? $"__flow_{_index}" : name;
                var label = type == "scrollbox" && source["child"] is JsonObject content ? content : source;
                if (label["fontSize"] != null) _fontSize = Number(label["fontSize"], "fontSize");
                if (source["fitText"] is { } fit)
                {
                    var axis = (string?)fit;
                    if (axis is not ("width" or "height") || type is not ("text" or "button") ||
                        _fontSize is not > 0 || (axis == "height" && (type != "text" || (bool?)source["wrap"] != true)))
                        throw new JsonException($"Invalid fitText on {_id}. Use width for labels/buttons or height for wrapped labels with fontSize.");
                    labels.Add(new TextItem(_index, _id, ScaledFont(_fontSize.Value, 1), axis == "height",
                        Number(source["textInset"], "textInset")));
                }
            }
            if (Min.X > _max.X || Min.Y > _max.Y)
                throw new JsonException($"Minimum size {Min} exceeds maximum {_max} on {type}");
        }

        private Vector2 GroupSize(Measurements? metrics)
        {
            var result = Vector2.Zero;
            foreach (var child in _children)
            {
                var size = metrics == null ? child.Min : child.Measure(metrics);
                result = _group switch
                {
                    "row" => new Vector2(result.X + size.X, Math.Max(result.Y, size.Y)),
                    "column" => new Vector2(Math.Max(result.X, size.X), result.Y + size.Y),
                    _ => Vector2.Max(result, size)
                };
            }
            float gaps = _gap * Math.Max(0, _children.Length - 1);
            if (_group == "row") result.X += gaps;
            if (_group == "column") result.Y += gaps;
            return result + _padding;
        }

        internal Vector2 Measure(Measurements metrics)
        {
            var preferred = _group == null ? metrics.Content[_index] : GroupSize(metrics);
            return metrics.Preferred[_box] = Vector2.Min(_max, Vector2.Max(Min, preferred));
        }

        internal void Arrange(Vector2 origin, Vector2 available, float scale, UiPlacement[] controls, Measurements? metrics)
        {
            var size = Vector2.Min(available, _max);
            origin += (available - size) * .5f;
            if (_group == null)
            {
                int font = _fontSize.HasValue ? ScaledFont(_fontSize.Value, scale) : 0;
                controls[_index] = new UiPlacement(_id, origin * scale, size * scale, font);
                return;
            }

            origin += _inset;
            size = Vector2.Max(Vector2.Zero, size - _padding);
            if (_group == "stack")
            {
                foreach (var child in _children) child.Arrange(origin, size, scale, controls, metrics);
                return;
            }

            bool row = _group == "row";
            float Main(Vector2 v) => row ? v.X : v.Y;
            Span<float> lengths = _children.Length <= 64
                ? stackalloc float[_children.Length] : new float[_children.Length];
            double spare = Main(size) - Math.Max(0, lengths.Length - 1) * _gap;
            for (int i = 0; i < lengths.Length; i++)
            {
                lengths[i] = Main(_children[i].Min);
                spare -= lengths[i];
            }

            // Reserve declared minima first. Share available slack among
            // measured captions in proportion to their additional needs.
            if (metrics != null && spare > 0)
            {
                double demand = 0;
                for (int i = 0; i < lengths.Length; ++i)
                    demand += Main(metrics.Preferred[_children[i]._box]) - lengths[i];
                if (demand > 0)
                {
                    float fraction = (float)Math.Min(1, spare / demand);
                    for (int i = 0; i < lengths.Length; ++i)
                        lengths[i] += (Main(metrics.Preferred[_children[i]._box]) - lengths[i]) * fraction;
                    spare -= demand;
                }
            }

            // Redistribute space left over by children that hit their cap.
            while (spare > 0)
            {
                double weight = 0;
                for (int i = 0; i < lengths.Length; ++i)
                    if (lengths[i] < Main(_children[i]._max)) weight += _children[i]._grow;
                if (weight == 0) break;
                double extra = 0;
                for (int i = 0; i < lengths.Length; ++i)
                {
                    var child = _children[i];
                    if (lengths[i] >= Main(child._max)) continue;
                    double next = lengths[i] + spare * child._grow / weight;
                    double capped = Math.Min(next, Main(child._max));
                    extra += next - capped;
                    lengths[i] = (float)capped;
                }
                spare = extra;
            }
            for (int i = 0; i < lengths.Length; ++i)
            {
                var rect = row ? new Vector2(lengths[i], size.Y) : new Vector2(size.X, lengths[i]);
                _children[i].Arrange(origin, rect, scale, controls, metrics);
                origin += (row ? Vector2.UnitX : Vector2.UnitY) * (lengths[i] + _gap);
            }
        }

        private static int ScaledFont(float value, float scale) => Math.Max(1, (int)MathF.Round(value * scale));

        internal static void ScaleFonts(JsonObject node, float scale)
        {
            if (node["fontSize"] is { } font)
                node["fontSize"] = ScaledFont(Number(font, "fontSize"), scale);
            if (node["child"] is JsonObject child) ScaleFonts(child, scale);
            if (node["children"] is JsonArray children)
                foreach (var item in children.OfType<JsonObject>()) ScaleFonts(item, scale);
        }
    }
}
