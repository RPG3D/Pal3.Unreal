using System.Numerics;
using System.Text.Json;
using PalUiFramework;
using PalUiFramework.Null;

internal static class WidgetChecks
{
    public static void Run(Action<bool, string> check)
    {
        Text(check);
        Components(check);
        Themes(check);
    }

    private static void Text(Action<bool, string> check)
    {
        const string json = """
        {
          "designSize":[320,160], "maxScale":1,
          "root":{"type":"column","gap":4,"children":[
            {"type":"row","gap":8,"children":[
              {"type":"text","id":"caption","fontSize":16,"grow":1,"minSize":[80,24]},
              {"type":"button","id":"action","text":"OK","fontSize":16,
               "fitText":"width","textInset":12,"minSize":[40,24],"maxSize":[125,24]}
            ]},
            {"type":"text","id":"body","text":"short","fontSize":20,"fitText":"height",
             "minSize":[0,24],"maxSize":[600,72],"wrap":true},
            {"type":"border","id":"fill","grow":1,"minSize":[0,20]}
          ]}
        }
        """;
        using var host = new NullUi();
        using var page = host.Mount(json);
        var doc = page.Document;
        UiPlacement At(string id) => doc.TryGetPlacement(id, out var slot) ? slot : throw new Exception(id);
        check(page.TextMeasures == 2 && At("action").Size.X == 40, "only opted-in captions are measured");
        int baseline = page.TextMeasures;
        var button = doc.Get<UiButton>("action");
        button.Text = "Intermediate";
        button.Text = "确认前往下一个场景";
        doc.FlushChanges();
        check(page.TextMeasures == baseline + 1 && At("action").Size.X == 125 &&
            At("caption").Size.X == 187, "one final measurement, capped button and flexible sibling");
        doc.SetText("action", "确认前往下一个场景");
        doc.SetText("caption", "unmeasured");
        check(doc.FlushLayout() == 0 && page.TextMeasures == baseline + 1, "unchanged text and fixed labels stay idle");
        doc.SetText("body", new string('字', 22));
        host.FlushLayout();
        check(At("body").Size.Y == 48 && At("fill").Position.Y == 80, "wrapped height moves following content");
        host.Viewport = new Vector2(512,160);
        host.FlushLayout();
        check(At("body").Size.Y == 24 && At("fill").Position.Y == 56 &&
            page.TextMeasures == baseline + 3, "width changes remeasure only wrapped text");
        doc.SetText("body", new string('字', 128));
        doc.SetText("action", "OK");
        host.FlushLayout();
        check(At("body").Size.Y == 72 && At("action").Size.X == 40, "growth caps and shrinking to minimum");
        int measured = page.TextMeasures;
        doc.InvalidateText("action");
        check(doc.FlushLayout() == 0 && page.TextMeasures == measured + 1, "native font invalidation without redundant writes");
        check(host.FlushLayout() == 0 && page.TextMeasures == measured + 1, "no idle measurements");
    }

    private static void Components(Action<bool, string> check)
    {
        const string json = """
        {
          "designSize":[200,100],
          "components":{
            "name":{"type":"text","id":"label","fontSize":17,"grow":1},
            "item":{"type":"row","minSize":[0,40],"children":[
                {"component":"name"},{"slot":"action"}]}
          },
          "root":{"type":"column","children":[
            {"component":"item","prefix":"a.","slots":{"action":{"type":"button","id":"buy","minSize":[40,32]}}},
            {"component":"item","prefix":"b.","slots":{"action":{"type":"button","id":"sell","minSize":[70,32]}}}
          ]}
        }
        """;
        using var ui = new NullUi();
        using var page = ui.Mount(json);
        var doc = page.Document;
        doc.SetText("a.label", "药品");
        doc.SetText("b.label", "装备");
        check(doc.Layout.Elements.Count == 4 && doc.Layout.Elements["a.label"].Slot.Size.X == 160 &&
            doc.Layout.Elements["b.label"].Slot.Size.X == 130 && page.Text("a.label") == "药品" &&
            page.Text("b.label") == "装备", "nested components expand independently before measurement");
        check(page.Press("b.sell") && doc.TryConsumeClick(out var id) && id == "b.sell", "slot receives scoped ID");
        check(!doc.Layout.Source.TryGetProperty("components", out _) &&
            UiLayout.Parse(doc.Layout.Source.GetRawText()).Elements.Count == 4, "expanded JSON mounts without templates");
        void Reject(string source)
        {
            try { UiLayout.Parse(source); }
            catch (JsonException) { check(true, "invalid component rejected"); return; }
            throw new Exception("Component should have failed");
        }
        Reject(json.Replace("b.", "a."));
        Reject("""{"components":{},"root":{"component":"absent"}}""");
        Reject("""{"components":{"a":{"type":"row","children":[{"slot":"x"}]}},"root":{"component":"a"}}""");
        Reject("""{"components":{"a":{"component":"b"},"b":{"component":"a"}},"root":{"component":"a"}}""");
        Reject("""{"components":{"a":{"type":"button"}},"root":{"component":"a","slots":{"x":{}}}}""");
    }

    private static void Themes(Action<bool, string> check)
    {
        const string json = """
        {"root":{"type":"canvas","children":[
            {"type":"button","themeRole":"entry","id":"buy","color":[1,1,1,1],"normalColor":[0.2,0.3,0.4,1]},
            {"type":"text","id":"plain","text":"原样"}
        ]}}
        """;
        var night = UiTheme.Parse("""{"entry":{"color":[1,0.8,0.5],"normalColor":[0.1,0.2,0.3]}}""");
        var local = UiTheme.Parse("""{"entry":{"color":[0,1,0]}}""");
        using var host = new NullUi();
        using var one = host.Mount(json);
        var scope = new UiThemeScope();
        one.Document.BindTheme(scope);
        var handle = one.Document.Get<UiButton>("buy");
        check(one.Press("buy"), "queued input before recolor");
        scope.SetTheme(night);
        scope.SetTheme(night);
        check(one.PaletteWrites == 1 && one.Palettes["buy"].Color.Y == .8f &&
            one.Text("plain") == "原样" && !one.Palettes.ContainsKey("plain"), "unchanged roles never resubmit");
        using (var two = host.Mount(json))
        {
            two.Document.BindTheme(scope);
            check(two.Palettes["buy"] == one.Palettes["buy"] && scope.Count == 2, "late page inherits theme");
            two.Document.SetLocalTheme(local);
            check(two.Palettes["buy"].Normal == one.Palettes["buy"].Normal &&
                two.Palettes["buy"].Color.X == 0 && one.Palettes["buy"].Color.X == 1, "local override is field-specific");
            scope.SetTheme(null);
            check(two.Palettes["buy"].Color.X == 0 && two.Palettes["buy"].Normal.X == .2f, "local theme survives scope reset");
            two.Document.SetLocalTheme(null);
            check(two.Palettes["buy"].Color == Vector4.One, "reset to authored palette");
        }
        check(scope.Count == 1 && ReferenceEquals(handle, one.Document.Get<UiButton>("buy")) &&
            one.Document.TryConsumeClick(out var id) && id == "buy", "detach disposed pages and retain input");
        try { UiTheme.Parse("""{"entry":{"color":[-0.1,0,0]}}"""); }
        catch (JsonException) { check(true, "invalid theme rejected"); return; }
        throw new Exception("Invalid theme accepted");
    }
}
