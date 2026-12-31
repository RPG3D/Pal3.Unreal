using System.Numerics;
using Pal.UI.Frontend;
using Pal5.Runtime;
using Pal5.UI.Frontend;
using PalUiFramework;

internal static class PalUiChecks
{
    // Model all three native parameter conventions without needing a GPU or game files.
    private sealed class Surface : IUiSurface
    {
        public UiDocument Document { get; }
        public readonly Recorder Backend = new();
        public readonly HashSet<UiKey> Down = new();
        public readonly Queue<string> Clicks = new();
        public string Selected = "";
        public float Scroll;
        public int Reads, Closes;
        public Surface(string json) => Document = new UiDocument(UiLayout.Parse(json), this);
        public bool Apply(string id, string property, UiValue value) => Backend.Apply(id, property, value);
        public bool TryRead(string id, string property, out UiValue value) => Backend.TryRead(id, property, out value);
        public void PumpInput()
        {
            Reads++;
            while (Clicks.Count > 0) Document.Click(Clicks.Dequeue());
        }
        public bool ReadKey(UiKey key, bool held) => held && Down.Contains(key);
        public void ScrollScrollBoxBy(string id, float delta) => Scroll += delta;
        public void ResetScrollBox(string id) => Scroll = 0;
        public bool SetSwitcherPage(string id, string page)
        {
            if (!Document.Layout.Elements[id].Children.Any(child => child.Id == page)) return false;
            if (page != Selected) Document.ClearClicks();
            Selected = page;
            return true;
        }
        public void Dispose() { Closes++; Document.Dispose(); }
    }

    private sealed class Materials(string engine) : UiMaterialBindings<string, Dictionary<string, object>>(engine, id => "tex" + id)
    {
        public int Writes, Releases;
        public readonly Dictionary<string, Dictionary<string, object>> Bound = new();
        protected override Dictionary<string, object> Create(string asset) => new() { ["asset"] = asset };
        protected override void Release(Dictionary<string, object> m) => Releases++;
        protected override void SetTexture(Dictionary<string, object> m, string k, string v) { m[k] = v; Writes++; }
        protected override void SetFloat(Dictionary<string, object> m, string k, float v) { m[k] = v; Writes++; }
        protected override void SetVector(Dictionary<string, object> m, string k, Vector4 v) { m[k] = v; Writes++; }
    }

    private sealed class Host(string engine, Func<string, string> read) : PalUiHost<Surface>
    {
        public Surface Last = null!;
        public Materials Gpu = null!;
        public override string LoadLayout(string group, string name) => read($"{group}/{name}.json");
        protected override Surface Create(UiPageSpec spec) => Last = new Surface(spec.Json);
        protected override void BindImages(Surface surface, IReadOnlyDictionary<string, UiImageSource> images)
        {
            var gpu = Gpu = new Materials(engine);
            gpu.Attach(surface.Document, images, (id, _, material) =>
            {
                if (material != null) gpu.Bound[id] = material;
            });
        }
    }

    public static void Run(Func<string, string> read, Action<bool, string> check)
    {
        var host = new Host("Unity", read);
        using (var example = new PortablePage(host))
        {
            example.Page.Document.Click("old-page");
            host.Last.Clicks.Enqueue("apply");
            example.Update(.01);
            check(!example.Page.Document.TryConsumeClick(out _), "switch drops previous page input");
            check(example.Applied == 1 && host.Last.Selected == "summary" && host.Last.Scroll == 24 &&
                host.Last.Backend.At("progress", UiChannel.Progress) == .75f, "shared page via native click");
            example.Page.Document.Click("same-page");
            example.Page.Actions.Press(UiKey.Enter);
            example.Update(.01);
            example.Update(.01);
            check(example.Applied == 2, "shared page via shortcut");
            check(example.Page.Document.TryConsumeClick(out var action) && action == "same-page", "same page preserves input");
        }
        using (var closed = new PortablePage(host))
        {
            closed.Page.Document.Get<UiButton>("apply").Clicked += closed.Dispose;
            closed.Page.Actions.Press(UiKey.Enter);
            host.Last.Clicks.Enqueue("apply");
            var actions = closed.Page.PollInput();
            closed.Page.Tick(.01);
            check(host.Last.Closes == 1 && !actions.IsActive("apply") && !actions.Press(UiKey.Enter),
                "synchronous close stops this poll and disarms shortcuts");
        }
        using (var hud = BattleHudPresenter.Open(host))
        {
            var presenter = new BattleHudPresenter(hud.Document, true, 100);
            host.Last.Down.Add(UiKey.J);
            check(presenter.Poll(hud.PollInput(), out _) == BattleAction.Attack, "held action");
            check(hud.Actions.Press(UiKey.K) && presenter.Poll(hud.PollInput(), out _) == BattleAction.Skill,
                "pressed skill wins over held attack");
            check(presenter.Poll(hud.PollInput(), out _) == BattleAction.Attack, "event consumed exactly once");
            host.Last.Clicks.Enqueue("battle_pause");
            hud.Actions.Press(UiKey.Space);
            check(presenter.Poll(hud.PollInput(), out string? menu) == BattleAction.None && menu == "battle_pause",
                "native menu click wins over pressed dodge");
            host.Last.Down.Clear();
            check(presenter.Poll(hud.PollInput(), out _) == BattleAction.None, "no stale input");
        }

        const string json = """
            {"root":{"type":"canvas","children":[
              {"type":"switcher","id":"pages","children":[{"id":"first"},{"id":"next"}]},
              {"type":"scrollbox","id":"list"},{"type":"text","id":"label"},
              {"type":"button","id":"apply"},{"type":"image","id":"left"},{"type":"image","id":"right"}]},
             "animations":{"Enter":{"duration":1,"tracks":[
               {"target":"left","property":"Material.Threshold","keys":[[0,1],[1,0]]},
               {"target":"left","property":"Material.Tint","keys":[[0,[0,0,0,1]],[1,[1,1,1,1]]]}]},
               "BadScalar":{"duration":1,"tracks":[
               {"target":"left","property":"Material.Threshold","keys":[[0,[1,1,1,1]]]}]},
               "BadVector":{"duration":1,"tracks":[
               {"target":"left","property":"Material.Tint","keys":[[0,1]]}]}}}
            """;
        foreach (var (engine, main, mask, threshold) in new[] {
            ("Unity", "_MainTex", "_MaskTex", "_Threshold"), ("Godot", "sheet", "silhouette", "threshold"),
            ("Unreal", "Sheet", "Silhouette", "Threshold") })
        {
            host = new Host(engine, read);
            var a = new UiMaterial(ScreenEffectLayout.TitleReveal);
            var b = new UiMaterial(ScreenEffectLayout.TitleReveal);
            a.SetFloat("Threshold", .25f);
            b.SetFloat("Threshold", 1);
            a.SetVector("Tint", Vector4.One);
            a.SetTexture("Mask", 2);
            b.SetTexture("Mask", 3);
            var images = new Dictionary<string, UiImageSource> { ["left"] = new(1, a), ["right"] = new(1, b) };
            using (var page = host.Open(new UiPageSpec("Fixture", json, UiLayer.Menu, UiInteraction.Modal,
                       images: images, initialClip: "Enter")))
            {
                var doc = page.Document;
                var left = host.Gpu.Bound["left"];
                var right = host.Gpu.Bound["right"];
                check((string)left[main] == "tex1" && (string)left[mask] == "tex2" && (string)right[mask] == "tex3",
                    engine + " mapped textures");
                check((float)left[threshold] == 1 && doc.Get<UiImage>("left").Material == a, "frame zero");
                var tabs = doc.Get<UiSwitcher>("pages");
                var list = doc.Get<UiScrollBox>("list");
                doc.Get<UiButton>("apply").Clicked += () =>
                {
                    tabs.Show("next");
                    list.ScrollBy(12);
                    doc.Get<UiText>("label").Text = "完成";
                    doc.Get<UiImage>("left").Tint = Vector4.One;
                };
                host.Last.Clicks.Enqueue("apply");
                page.PollInput();
                page.Tick(.5);
                check(host.Last.Selected == "next" && host.Last.Scroll == 12 &&
                    host.Last.Backend.Values[("label", UiChannel.Text)].Text == "完成", engine + " bound controls");
                list.Reset();
                check(host.Last.Scroll == 0 && !tabs.Show("missing"), "container commands");
                check((float)left[threshold] == .5f && (float)right[threshold] == 1 &&
                    (Vector4)left["Tint"] == new Vector4(.5f,.5f,.5f,1), engine + " independent uniforms");
                check(!doc.Animations.Play("BadScalar") && !doc.Animations.Play("BadVector") &&
                    doc.Animations.IsActive("Enter") && (float)left[threshold] == .5f, "wrong shape keeps existing animation");
                check(!doc.Set("left", "Material.Tint", new UiValue(1)) &&
                    !doc.Set("left", "Material.Threshold", new UiValue(Vector4.One)), "typed material writes");
                int writes = host.Gpu.Writes;
                a.SetFloat("Threshold", .1f);
                a.SetFloat("Threshold", .1f);
                doc.Animations.Seek("Enter", .5f);
                check(host.Gpu.Writes == writes + 2 && (float)left[threshold] == .5f, "only changed values uploaded");
                a.SetTexture("Mask", 4);
                check((string)left[mask] == "tex4" && doc.Animations.Stop("Enter", true) &&
                    (float)left[threshold] == .25f, "mask replacement and animation restore");
                check(!doc.Set("left", "Material.Missing", new UiValue(1)), "unknown parameter rejected");
            }
            int before = host.Gpu.Writes;
            a.SetFloat("Threshold", .4f);
            check(host.Gpu.Releases == 2 && host.Last.Closes == 1 && before == host.Gpu.Writes, "release and detach");
            bool rejected = false;
            try { using var bad = host.Open(new UiPageSpec("Broken", json, UiLayer.SceneEffect,
                UiInteraction.Passive, images: images, initialClip: "Missing")); }
            catch (InvalidOperationException) { rejected = true; }
            check(rejected && host.Last.Closes == 1 && host.Gpu.Releases == 2, "failed mount releases resources");
        }
        using var passive = host.Open(new UiPageSpec("Passive", json, UiLayer.SceneLabel, UiInteraction.Passive));
        passive.PollInput();
        check(host.Last.Reads == 0, "passive layer does not poll input");
    }

    public static void CheckTitle(ScreenEffectLayout layout, Action<bool, string> check)
    {
        var host = new Host("Unreal", _ => throw new Exception("Unexpected layout request"));
        using var intro = new ScreenEffectPlayer(host, layout);
        check(intro.Advance(.1) && host.Gpu.Bound.Count > 0, "retail entrance materials");
        host.Last.Clicks.Enqueue("skip");
        check(!intro.Advance(.1) && intro.Done, "retail entrance skip");
    }
}
