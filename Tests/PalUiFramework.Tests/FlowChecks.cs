using System.Numerics;
using System.Text.Json;
using PalUiFramework;
using PalUiFramework.Null;

internal static class FlowChecks
{
    private sealed class Recorder : IUiBackend, IUiLayoutBackend
    {
        public readonly List<string> Writes = new();
        public string? Fail;
        public bool TryRead(string id, string channel, out UiValue value) { value = default; return false; }
        public bool Apply(string id, string channel, UiValue value) => true;
        public void ApplyLayout(in UiPlacement previous, in UiPlacement next)
        {
            if (next.Id == Fail) throw new InvalidOperationException("test surface interrupted");
            Writes.Add(next.Id);
        }
    }

    private static void CheckReflow(UiLayout layout, Action<bool, string> check)
    {
        var backend = new Recorder();
        using var first = new UiDocument(layout, backend);
        using var sibling = new UiDocument(layout, new Recorder());
        var handle = first.Get<UiButton>("b");
        first.SetText("b", "dynamic label");
        first.Click("a");
        check(first.FlushLayout() == 0 && first.TryGetPlacement("a", out var initial) &&
            initial.Size.X == 40, "initial placement without a second submission");

        first.RequestLayout(new Vector2(400, 300));
        first.RequestLayout(new Vector2(240, 120));
        check(first.FlushLayout() == 0, "resize back before flush cancels pending work");
        first.RequestLayout(new Vector2(10, 20));
        first.RequestLayout(new Vector2(480, 120));
        first.RequestLayout(Vector2.Zero);
        first.RequestLayout(new Vector2(float.NaN, 1));
        check(first.FlushLayout() == 4 && !backend.Writes.Contains("a") && first.Viewport == new Vector2(480, 120),
            "coalesce resize, ignore invalid samples and skip the stationary button");
        check(first.TryGetPlacement("panel", out var current) && current.Size.X == 460 &&
            sibling.TryGetPlacement("panel", out var original) && original.Size.X == 220,
            "documents sharing a parsed layout retain separate geometry");
        check(ReferenceEquals(handle, first.Get<UiButton>("b")) && first.TryConsumeClick(out var action) &&
            action == "a" && first.FlushLayout() == 0, "reflow retains handles, queued input and idle state");
        backend.Writes.Clear();
        backend.Fail = "b";
        first.RequestLayout(new Vector2(120,60));
        try { first.FlushLayout(); throw new Exception("failure not observed"); }
        catch (InvalidOperationException) { }
        backend.Fail = null;
        check(first.FlushLayout() == 4 && backend.Writes.SequenceEqual(["a", "b", "c", "panel", "label"]) &&
            first.TryGetPlacement("b", out var small) && small.FontSize == 11,
            "retry skips completed slots and uses the original font size");
        first.RequestLayout(new Vector2(240,120));
        first.Dispose();
        check(first.FlushLayout() == 0 && !first.TryGetPlacement("b", out _), "disposed page ignores pending layout");
    }

    public static void Run(Action<bool, string> check)
    {
        const string json = """
            {
              "designSize":[240,120], "maxScale":1,
              "styles":{
                "base":{"fontSize":18,"color":[1,1,1,1],"minSize":[30,20]},
                "accent":{"extends":"base","fontSize":20,"grow":1},
                "wide":{"extends":"accent","grow":3}
              },
              "root":{"type":"column","padding":[10,8,10,12],"gap":10,"children":[
                {"type":"row","gap":5,"children":[
                  {"type":"button","id":"a","style":"accent","maxSize":[40,20]},
                  {"type":"button","id":"b","style":"wide","fontSize":22},
                  {"type":"button","id":"c","style":"accent"}
                ]},
                {"type":"stack","grow":1,"children":[
                  {"type":"border","id":"panel","minSize":[70,30]},
                  {"type":"text","id":"label","maxSize":[30,14],"fontSize":12}
                ]}
              ]}
            }
            """;
        var doc = UiLayout.Parse(json);
        CheckReflow(doc, check);
        UiSlot Slot(string id) => doc.Elements[id].Slot;
        check(doc.MinimumSize == new Vector2(120,80), "flow combines row sum, stack maximum, padding and gaps");
        check(doc.Root.Kind == UiKind.Canvas && doc.Root.Children.Count == 5 &&
            doc.Root.Children.Select(n => n.Id).SequenceEqual(["a","b","c","panel","label"]),
            "flow emits only native leaves in paint order");
        check(Slot("a").Position == new Vector2(10,8) && Slot("a").Size.X == 40 &&
            Slot("b").Size.X == 112.5f && Slot("c").Size.X == 57.5f &&
            Slot("c").Position.X + Slot("c").Size.X == 230, "redistribute capped growth with original weights");
        check(Slot("panel").Position == new Vector2(10,38) && Slot("panel").Size == new Vector2(220,70) &&
            Slot("label").Position == new Vector2(105,66), "column allocates remainder and centers capped overlay");
        check(doc.Elements["b"].Properties.GetProperty("fontSize").GetInt32() == 22 &&
            doc.Elements["a"].Properties.GetProperty("fontSize").GetInt32() == 20 &&
            doc.Elements["b"].Properties.GetProperty("color")[0].GetSingle() == 1, "style ancestor, derived and local precedence");

        using var host = new NullUi { Viewport = new Vector2(120,60) };
        using var half = host.Mount(json);
        var small = half.Document.Layout;
        check(small.Elements["a"].Slot.Size == new Vector2(20,10) &&
            small.Elements["b"].Properties.GetProperty("fontSize").GetInt32() == 11, "half-size viewport scales fonts and slots once");
        var replay = UiLayout.Parse(small.Source.GetRawText(), new Vector2(600,300));
        check(replay.Elements["c"].Slot.Position == small.Elements["c"].Slot.Position &&
            replay.Elements["b"].Properties.GetProperty("fontSize").GetInt32() == 11, "resolved native JSON does not scale twice");
        host.Viewport = new Vector2(480,120);
        using var wide = host.Mount(json);
        check(wide.Document.Layout.Elements["panel"].Slot.Size.X == 460 &&
            small.Elements["panel"].Slot.Size.X == 110, "independent viewport layouts");

        var belowMinimum = UiLayout.Parse(json.Replace("[240,120]", "[50,40]"), new Vector2(60,40));
        check(belowMinimum.Elements["panel"].Slot.Size == new Vector2(50,15), "minimum constraints survive undersized design");
        var legacy = UiLayout.Parse("""{"type":"button","id":"old","position":[2,3],"size":[40,20]}""", Vector2.One);
        check(legacy.MinimumSize == null && legacy.Root.Slot.Position == new Vector2(2,3) &&
            legacy.Root.Slot.Size == new Vector2(40,20), "fixed layouts retain original coordinates");

        foreach (var viewport in new[] { new Vector2(640,360), new Vector2(1024,720), new Vector2(2560,1080) })
        {
            using var storyHost = new NullUi { Viewport = viewport };
            using var page = storyHost.Mount(Pal.UI.Frontend.MenuLayouts.Story());
            var menu = new Pal4.UI.Frontend.Pal4StoryPage(page.Document);
            var layout = page.Document.Layout;
            check(layout.MinimumSize == new Vector2(985, 673) && layout.Root.Children.All(c =>
                c.Slot.Position.X >= 0 && c.Slot.Position.Y >= 0 &&
                c.Slot.Position.X + c.Slot.Size.X <= viewport.X + .001f &&
                c.Slot.Position.Y + c.Slot.Size.Y <= viewport.Y + .001f), "story menu fits viewport");
            var first = layout.Elements["story_0"];
            var last = layout.Elements["story_7"];
            check(first.Kind == UiKind.Button && first.Slot.Position.Y + 7 * first.Slot.Size.Y < last.Slot.Position.Y &&
                last.Slot.Position.Y + last.Slot.Size.Y < layout.Elements["story_error"].Slot.Position.Y,
                "eight story rows above the message");
            var button = page.Document.Get<UiButton>("story_next");
            string number = page.Text("story_page");
            check(!page.Press("story_prev") && page.Press("story_next") &&
                page.Document.TryConsumeClick(out var click) &&
                menu.Dispatch(click, out _, out _) == Pal.UI.StoryAction.Page &&
                page.Text("story_page") != number && page.Press("story_prev"), "story pagination keeps button IDs");
            string selected = page.Text("story_page");
            storyHost.Viewport = new Vector2(800, 450);
            check(storyHost.FlushLayout() > 0 && page.Document.TryGetPlacement("story_close", out var close) &&
                close.Position.Y + close.Size.Y <= 450 && ReferenceEquals(button, page.Document.Get<UiButton>("story_next")) &&
                selected == page.Text("story_page") && page.Document.TryConsumeClick(out var back) && back == "story_prev",
                "story resize retains page, bindings and queued action");
            check(storyHost.FlushLayout() == 0, "stationary story frame sends no layout writes");
        }

        void Reject(string bad)
        {
            try { UiLayout.Parse(bad); }
            catch (JsonException) { check(true, "invalid flow rejected"); return; }
            throw new Exception("Invalid flow accepted: " + bad);
        }
        Reject(json.Replace("\"gap\":5", "\"gap\":-1"));
        Reject(json.Replace("[40,20]", "[22,20]"));
        Reject(json.Replace("[10,8,10,12]", "[8,8]"));
        Reject(json.Replace("\"grow\":3", "\"grow\":-1"));
        Reject(json.Replace("\"extends\":\"base\"", "\"extends\":\"wide\""));
        Reject(json.Replace("\"extends\":\"base\"", "\"extends\":\"missing\""));
    }
}
