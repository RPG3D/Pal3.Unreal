using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;

namespace ManagedSharpDemo;

internal static class CeguiLayoutTranslator
{
    private readonly record struct Dimension(double Scale, double Offset)
    {
        public double Resolve(double extent) => Scale * extent + Offset;
        public static Dimension operator +(Dimension a, Dimension b) => new(a.Scale + b.Scale, a.Offset + b.Offset);
    }

    private readonly record struct Area(Dimension Left, Dimension Top, Dimension Right, Dimension Bottom)
    {
        public static Area Full => new(new(0, 0), new(0, 0), new(1, 0), new(1, 0));
    }

    public static string Translate(string xml, string themeJson, double viewportWidth, double viewportHeight)
    {
        using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
        });
        XElement? layout = XDocument.Load(reader).Root;
        if (layout?.Name != "GUILayout" || layout.Element("Window") is not { } root)
        {
            throw new InvalidDataException("CEGUI layout must contain a GUILayout with a root Window.");
        }
        JsonObject theme = JsonNode.Parse(themeJson)?.AsObject()
            ?? throw new InvalidDataException("Cannot read the UMG theme.");
        return new JsonObject
        {
            ["root"] = new JsonObject
            {
                ["type"] = "canvas",
                ["children"] = new JsonArray(BuildWindow(root, theme["styles"] as JsonObject, viewportWidth, viewportHeight)),
            },
            ["keyActions"] = theme["keyActions"]?.DeepClone(),
        }.ToJsonString();
    }

    private static JsonObject BuildWindow(XElement window, JsonObject? styles, double parentWidth, double parentHeight)
    {
        string name = (string?)window.Attribute("Name") ?? throw new InvalidDataException("CEGUI Window is missing Name.");
        string windowType = (string?)window.Attribute("Type") ?? throw new InvalidDataException($"'{name}' is missing Type.");
        string type = windowType[(windowType.LastIndexOf('/') + 1)..] switch
        {
            "DefaultWindow" => "canvas",
            "StaticText" => "text",
            "StaticImage" => "image",
            "Button" or "PushButton" => "button",
            _ => throw new InvalidDataException($"Unsupported CEGUI window type '{windowType}' in '{name}'."),
        };

        var element = styles?[name]?.DeepClone() as JsonObject ?? new JsonObject();
        type = element["type"]?.GetValue<string>() ?? type;
        element["id"] = name;
        element["type"] = type;
        if (ReadProperty(window, "Text") is { } label) element["text"] = label;

        var (width, height) = ApplySlot(element, ReadArea(window), parentWidth, parentHeight, name);
        var children = new JsonArray();
        foreach (XElement child in window.Elements("Window"))
        {
            children.Add(BuildWindow(child, styles, width, height));
        }

        if (type == "canvas") element["children"] = children;
        else if (type == "border" && children.Count > 0)
        {
            element["child"] = new JsonObject { ["type"] = "canvas", ["children"] = children };
        }
        else if (children.Count > 0)
        {
            throw new InvalidDataException($"CEGUI window '{name}' cannot contain child windows as UMG {type}.");
        }
        return element;
    }

    private static (double Width, double Height) ApplySlot(JsonObject node, Area area, double parentWidth, double parentHeight, string name)
    {
        if (area == Area.Full)
        {
            node["anchor"] = "full";
            return (parentWidth, parentHeight);
        }

        double x = area.Left.Resolve(parentWidth);
        double y = area.Top.Resolve(parentHeight);
        double width = area.Right.Resolve(parentWidth) - x;
        double height = area.Bottom.Resolve(parentHeight) - y;
        if (!double.IsFinite(width) || !double.IsFinite(height) || width < 0 || height < 0)
        {
            throw new InvalidDataException($"Invalid CEGUI area in '{name}'.");
        }

        if (area.Left.Scale == area.Right.Scale && area.Top.Scale == area.Bottom.Scale)
        {
            double ax = area.Left.Scale;
            double ay = area.Top.Scale;
            string? anchor = (ax, ay) switch
            {
                (0, 0) => "top_left", (0.5, 0) => "top_center", (1, 0) => "top_right",
                (0.5, 0.5) => "center",
                (0, 1) => "bottom_left", (0.5, 1) => "bottom_center", (1, 1) => "bottom_right",
                _ => null,
            };
            if (anchor != null)
            {
                node["anchor"] = anchor;
                x = area.Left.Offset + ax * width;
                y = area.Top.Offset + ay * height;
            }
        }
        node["position"] = new JsonArray(x, y);
        node["size"] = new JsonArray(width, height);
        return (width, height);
    }

    private static Area ReadArea(XElement window)
    {
        if (ReadProperty(window, "UnifiedAreaRect") is { } area)
        {
            double[] v = ReadNumbers(area, 8);
            return new(new(v[0], v[1]), new(v[2], v[3]), new(v[4], v[5]), new(v[6], v[7]));
        }

        (Dimension x, Dimension y) = ReadPair(ReadProperty(window, "UnifiedPosition"), new(0, 0));
        (Dimension w, Dimension h) = ReadPair(ReadProperty(window, "UnifiedSize"), new(1, 0));
        return new(x, y, x + w, y + h);
    }

    private static (Dimension X, Dimension Y) ReadPair(string? text, Dimension fallback)
    {
        if (text == null) return (fallback, fallback);
        double[] v = ReadNumbers(text, 4);
        return (new(v[0], v[1]), new(v[2], v[3]));
    }

    private static double[] ReadNumbers(string text, int count)
    {
        string[] parts = text.Split(['{', '}', ',', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != count) throw new InvalidDataException($"Invalid CEGUI dimensions '{text}'.");

        var values = new double[count];
        for (int i = 0; i < count; i++)
        {
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]) || !double.IsFinite(values[i]))
            {
                throw new InvalidDataException($"Invalid CEGUI dimensions '{text}'.");
            }
        }
        return values;
    }

    private static string? ReadProperty(XElement window, string name) =>
        (string?)window.Elements("Property").FirstOrDefault(property => (string?)property.Attribute("Name") == name)?.Attribute("Value");
}
