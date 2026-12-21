using System.Text.Json.Nodes;

namespace Pal.UI;

/// <summary>Reflow complete settings groups in UMG layout units. Keep the footer outside the scroll area.</summary>
public static class PresentationLayout
{
    public static string Arrange(string json, double width, double height, bool mobile, bool supportsStick)
    {
        var layout = JsonNode.Parse(json)!;
        var panel = layout["root"]!["children"]!.AsArray().Single(e => (string?)e?["id"] == "presentation_panel")!;
        var elements = panel["child"]!["children"]!.AsArray().ToDictionary(e => (string)e!["id"]!, e => e!);
        var scroll = elements["presentation_options"];
        var rows = scroll["child"]!["children"]!.AsArray();
        int wide = (int)panel["size"]![0]!;
        int column = (int)rows[1]!["position"]![0]!;
        bool single = width < wide + 40;
        int panelWidth = single ? wide - column : wide;
        int stride = (int)rows[2]!["position"]![1]!;
        int originalRows = rows.Count / 2;
        if (!mobile)
        {
            // Keep the resolution read-out in the header without empty mobile-only rows.
            var scale = rows.Single(e => (string?)e?["id"] == "pal4_presentation_scale_row")!;
            var resolution = scale["children"]!.AsArray().Single(e => (string?)e?["id"] == "pal4_presentation_scale_value")!.DeepClone();
            resolution["position"] = new JsonArray(panelWidth - 218, 24);
            resolution["size"] = new JsonArray(185, 42);
            panel["child"]!["children"]!.AsArray().Add(resolution);
            rows.Remove(scale);
            rows.Remove(rows.Single(e => (string?)e?["id"] == "pal4_presentation_inset_row"));
        }
        if (!supportsStick) rows.Remove(rows.Single(e => (string?)e?["id"] == "pal4_presentation_stick_row"));
        int columns = single ? 1 : 2;
        int rowCount = (rows.Count + columns - 1) / columns;
        int natural = (int)panel["size"]![1]! + (rowCount - originalRows) * stride;
        int panelHeight = Math.Min(natural, Math.Max(340, (int)height - 40));
        int dy = panelHeight - (int)panel["size"]![1]!;
        int dx = wide - panelWidth;
        panel["size"] = new JsonArray(panelWidth, panelHeight);
        for (int i = 0; i < rows.Count; i++)
            rows[i]!["position"] = new JsonArray(i % columns * column, i / columns * stride);
        Offset(scroll, "size", -dx, dy);
        Offset(elements["presentation_title"], "size", -dx, 0);
        Offset(elements["pal4_presentation_status"], "size", -dx, 0);
        Offset(elements["pal4_presentation_status"], "position", 0, dy);
        Offset(elements["pal4_audio_close"], "position", -dx / 2, dy);
        Offset(elements["pal4_presentation_resume"], "position", -dx / 2, dy);
        Fit(panel, width, height);
        return layout.ToJsonString();
    }

    public static string FitPause(string translated, double width, double height)
    {
        var layout = JsonNode.Parse(translated)!;
        var panel = layout["root"]!["children"]![0]!["children"]!.AsArray().Single(e => (string?)e?["id"] == "pal4_menu_panel")!;
        var controls = panel["child"]!["children"]!.AsArray();
        var buttons = controls.Where(e => (string?)e?["type"] == "button").ToArray();
        int wide = (int)panel["size"]![0]!;
        if (width < wide + 40 && height >= width)
        {
            // Stack pairs on portrait displays. Keep the original touch area and row spacing.
            int gap = (int)buttons[1]!["position"]![0]! - (int)buttons[0]!["position"]![0]!;
            int step = (int)buttons[2]!["position"]![1]! - (int)buttons[0]!["position"]![1]!;
            Offset(panel, "size", -gap, buttons.Length / 2 * step);
            Offset(controls.Single(e => (string?)e?["id"] == "pal4_menu_heading")!, "size", -gap, 0);
            for (int i = 0; i < buttons.Length; i++)
            {
                Offset(buttons[i]!, "position", -(i % 2) * gap, (i + 1) / 2 * step);
                if ((int)buttons[i]!["size"]![0]! > wide-gap)
                    Offset(buttons[i]!, "size", -gap, 0);
            }
        }
        Fit(panel, width, height);
        return layout.ToJsonString();
    }

    // Fit small windows in layout units so text is rasterized at its final size.
    private static void Fit(JsonNode panel, double width, double height)
    {
        double factor = Math.Clamp(Math.Min((width - 32) / (int)panel["size"]![0]!,
            (height - 16) / (int)panel["size"]![1]!), 0.1, 1);
        if (factor >= 1) return;
        void Scale(JsonNode node)
        {
            foreach (string key in new[] { "size", "position" })
                if (node[key] is JsonArray pair)
                    for (int i = 0; i < 2; i++) pair[i] = (int)Math.Round((int)pair[i]! * factor);
            if (node["fontSize"] is { } font)
                node["fontSize"] = Math.Max(12, (int)Math.Round((int)font * factor));
            if (node["child"] is { } child) Scale(child);
            if (node["children"] is JsonArray children)
                foreach (var item in children) Scale(item!);
        }
        Scale(panel);
    }

    private static void Offset(JsonNode item, string field, int x, int y)
    {
        var pair = item[field]!;
        item[field] = new JsonArray((int)pair[0]! + x, (int)pair[1]! + y);
    }
}
