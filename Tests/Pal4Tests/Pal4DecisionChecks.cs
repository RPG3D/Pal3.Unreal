using System.Numerics;
using System.Text.Json.Nodes;
using Pal4.Core.AngelScript;
using Pal4.Core.Archive;
using Pal4.Core.Game;
using Pal4.Core.UI;
using Pal.UI;

internal static class Pal4DecisionChecks
{
    public static void Run(Action<bool, string> check)
    {
        var stick = new TouchStickState();
        check(!stick.Poll(1, new(250, 0), true) && !stick.Poll(1, default, false) && !stick.Active,
            "dragging into a stick zone does not capture a held pointer");
        stick.Poll(2, new(10, 10), true);
        stick.Poll(2, new(370, 10), false);
        stick.Release(1);
        check(stick.Active && stick.Value == Vector2.UnitX, "stick clamps and ignores another finger");
        stick.Cancel();
        stick.Poll(2, default, false);
        check(!stick.Active && stick.Value == default, "no stale movement after menu");
        var levels = AudioLevels.Parse<AudioLevels>("{");
        check(levels.Adjust("pal4_audio_bgm_minus") && levels.BgmVolume == 0.9f &&
              AudioLevels.Parse<AudioLevels>(levels.Serialize()).VoiceVolume == 1 &&
              !levels.Adjust("pal4_audio_close"), "audio actions and fallback settings");
        check(PresentationAction.Parse("pal4_presentation_scale_2", false) == null &&
              PresentationAction.Parse("pal4_presentation_scale_2", true)?.Value == 2 &&
              PresentationAction.Parse("pal4_presentation_fps_90", false)?.Value == 90,
              "presentation capabilities");
        var music = new MusicEnvelope();
        music.Start(0.5f);
        music.Fade(true, 200);
        music.Advance(0.1f);
        check(music.Volume(0.5f) == 0.125f && music.Volume(1, true) == 0, "mix while fading");
        music.Advance(0.1f);
        check(!music.Fading && !music.Stopped && music.Volume(1) == 0.5f, "fade ends once");
        music.Fade(false, 100);
        music.Advance(0.1f);
        check(music.Stopped && music.Volume(0) == 0, "fade-out ends even while muted");
        var ramp = new MusicEnvelope();
        ramp.Start(0.5f);
        ramp.FadeRange(1000, 1f, 0f);
        ramp.Advance(0.1f);
        check(ramp.Fading && Math.Abs(ramp.Volume(1) - 0.45f) < 0.0001f, "fade range steps");
        for (int i = 0; i < 10; i++) ramp.Advance(0.1f);
        check(!ramp.Fading && ramp.Stopped && ramp.Volume(1) == 0, "fade range reaches zero");
        ramp.FadeRange(1000, 0f, 0.5f);
        for (int i = 0; i < 10; i++) ramp.Advance(0.1f);
        check(!ramp.Fading && !ramp.Stopped && Math.Abs(ramp.Volume(1) - 0.25f) < 0.0001f,
            "fade range restores partial target");
        ramp.FadeRange(1000, null, 0f);
        check(ramp.Volume(1) == 0.25f, "implicit fade-out starts at the partial level");
        ramp.Advance(0.1f);
        float interrupted = ramp.Volume(1);
        ramp.FadeRange(500, null, 1f);
        check(Math.Abs(interrupted - 0.225f) < 0.0001f && ramp.Volume(1) == interrupted,
            "reversing a ramp preserves the current level");
        ramp.FadeRange(200, 0f, 1f);
        for (int i = 0; i < 10; i++) ramp.Advance(0.1f, playbackReady: false);
        check(ramp.Fading && ramp.Volume(1) == 0, "async load cannot consume an explicit fade-in");
        ramp.Advance(0.1f, playbackReady: true);
        check(ramp.Volume(1) == 0.25f, "first playback interval starts at silence");
        ramp.Advance(0.1f, playbackReady: true);
        check(!ramp.Fading && ramp.Volume(1) == 0.5f, "full fade runs after the clip is ready");
        ramp.FadeRange(200, 0f, 0f);
        check(!ramp.Fading && ramp.Stopped, "zero-length gain range remains silent");

        string[] choices = ["一", "二", "三", "四", "五"];
        int size = Pal3ChoiceLayout.PageSize(choices.Length, 720, true);
        var page = JsonNode.Parse(Pal3ChoiceLayout.Build(choices, 1, size, true))!;
        var rows = page["root"]!["children"]![0]!["child"]!["children"]!.AsArray();
        check(size == 3 && rows[0]!["id"]!.GetValue<string>() == "3" &&
              rows[^1]!["id"]!.GetValue<string>() == "previous", "PAL3 choices keep global IDs");
        string[] options = [.. choices, "六", "离开"];
        foreach (int count in new[] { 3, 4, 7 })
        {
            var strip = JsonNode.Parse(Pal5ChoiceLayout.Build("请选择", options[..count], 2400, 1080))!;
            var choicePanel = strip["root"]!["children"]![0]!;
            rows = choicePanel["child"]!["children"]!.AsArray();
            check(rows.Count == count + 1 && rows[^1]!["id"]!.GetValue<string>() == $"pal5_dialog_option_{count - 1}" &&
                  rows[^1]!["text"]!.GetValue<string>() == options[count - 1] &&
                  (double)choicePanel["size"]![1]! <= 1080, $"PAL5 fits all {count} choices on a wide phone");
        }

        var dialogs = new Pal4ScriptDialogs();
        dialogs.AddChoice("继续"); dialogs.AddChoice("离开"); dialogs.SetDefaultIndex(1);
        var prompt = dialogs.Begin(Pal4PromptKind.Selection, "请选择", new Vector2(0.5f));
        check(prompt.DefaultIndex == 1 && prompt.Choices.SequenceEqual(new[] { "继续", "离开" }),
            "Selection preserves options and highlights the configured default");
        check(!dialogs.Choose(prompt.Id, -1) && !dialogs.Choose(prompt.Id, 2) && dialogs.Current == prompt,
            "Out-of-range answers leave the decision pending");
        check(!dialogs.AddChoice("late") && dialogs.Current!.Choices.Count == 2,
            "An active decision cannot be mutated by another script");
        check(dialogs.Choose(prompt.Id, 1) && dialogs.TakeSelectionResult() == 1 && dialogs.TakeSelectionResult() == 0,
            "Select-dialog returns zero-based results and consumes each answer once");
        var confirmation = dialogs.Begin(Pal4PromptKind.Confirmation, "确定吗？", new Vector2(0.5f));
        check(confirmation.Choices.SequenceEqual(new[] { "是", "否" }) && !dialogs.Choose(prompt.Id, 0),
            "Confirmation exposes yes/no and rejects an earlier prompt's click");
        dialogs.Choose(confirmation.Id, 1);
        check(dialogs.TakeCommonResult() == 0, "Common confirmation returns the original No=0");
        dialogs.AddChoice("discard me"); dialogs.SetDefaultIndex(100);
        var message = dialogs.Begin(Pal4PromptKind.Message, "消息", Vector2.Zero);
        dialogs.Choose(message.Id, 0);
        var empty = dialogs.Begin(Pal4PromptKind.Selection, "空列表", Vector2.Zero);
        check(empty.Choices.SequenceEqual(new[] { "确定" }) && empty.DefaultIndex == 0,
            "Dialog kinds and consecutive prompts do not leak options or defaults");
        dialogs.Reset();
        var afterReset = dialogs.Begin(Pal4PromptKind.Message, "new scene", Vector2.Zero);
        check(afterReset.Id > empty.Id && !dialogs.Choose(empty.Id, 0),
            "Scene resets do not recycle prompt IDs");

        string project = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(project, "ModelController")) && !File.Exists(Path.Combine(project, "DotNetPal.sln")))
            project = Directory.GetParent(project)?.FullName ?? throw new DirectoryNotFoundException("Repository root");
        var tips = new TipQueue();
        tips.Enqueue("first");
        tips.Enqueue("first");
        tips.Enqueue("second");
        check(tips.Tick(0) && tips.Current == "first" && tips.Opacity == 1, "tip starts opaque");
        check(!tips.Tick(2) && tips.Opacity == 1 && !tips.Tick(.25f) && tips.Opacity == .5f, "tip fades in final half second");
        check(tips.Tick(.25f) && tips.Current == "first" && tips.Opacity == 1, "identical tips remain separate");
        check(tips.Tick(2.5f) && tips.Current == "second", "tips retain arrival order");
        tips.Enqueue("discard");
        tips.Clear();
        check(!tips.Tick(1) && tips.Current == null && tips.Opacity == 0, "reset clears all tips");
        string marked = RichTextMarkup.FromColorTags("<color=#ff990080>物品 &\n<color=#ffffff>材料</color>甲</color><未知>");
        check(marked.Contains("alpha=\"128\">物品 &amp;</>\n") && marked.Contains("材料</>") &&
              marked.EndsWith("甲</>&lt;未知&gt;"), "nested colours, alpha, line breaks and escaped tip text");

        string settings = File.ReadAllText(Path.Combine(project, "ModelController/Pal.UI/Layouts/Shared/PresentationMenu.json"));
        foreach (var (width, height, mobile, touch, columns, count) in new[] {
            (1920, 1080, true, true, 2, 8), (720, 900, true, true, 1, 8), (480, 860, true, true, 1, 8),
            (1280, 720, false, false, 2, 5), (800, 480, false, true, 1, 6) })
        {
            var arranged = JsonNode.Parse(Pal.UI.PresentationLayout.Arrange(settings, width, height, mobile, touch))!;
            var ids = Walk(arranged).OfType<JsonObject>().Where(n => n["id"] != null)
                .ToDictionary(n => n["id"]!.GetValue<string>());
            var groups = ids["presentation_options"]["child"]!["children"]!.AsArray();
            var extent = ids["presentation_panel"]["size"]!;
            check((int)extent[0]! <= width && (int)extent[1]! <= height &&
                  groups.Count == count && groups.Select(g => (int)g!["position"]![0]!).Distinct().Count() == columns &&
                  ids.ContainsKey("pal4_presentation_stick_toggle") == touch &&
                  ids.ContainsKey("pal4_presentation_scale_1") == mobile &&
                  ids.ContainsKey("pal4_presentation_scale_value"),
                  $"Presentation groups fit {width}x{height} with {columns} columns");
        }
        string template = File.ReadAllText(Path.Combine(project, "ModelController/Pal.UI/Layouts/Pal4/Pal4Prompt.json"));
        var document = JsonNode.Parse(Pal4PromptLayout.Fit(template, 640, 360, new Vector2(0, 1)))!;
        var nodes = Walk(document).OfType<JsonObject>().Where(n => n["id"] != null)
            .ToDictionary(n => n["id"]!.GetValue<string>());
        var panel = nodes["prompt_panel"]["size"]!.AsArray();
        check(panel[0]!.GetValue<double>() <= 592 && panel[1]!.GetValue<double>() <= 328.001,
            "Static prompt layout fits small viewports with safe margins");
        check(Enumerable.Range(0, Pal4PromptLayout.RowsPerPage).All(i => nodes.ContainsKey("prompt_choice_" + i)) &&
            nodes.ContainsKey("prompt_message_page") && nodes.ContainsKey("prompt_choice_page"),
            "Prompt JSON rows and switcher IDs match their C# bindings");

        string? root = Environment.GetEnvironmentVariable("PAL4_DATA_PATH");
        if (string.IsNullOrWhiteSpace(root)) return;
        if (Directory.Exists(Path.Combine(root, "gamedata"))) root = Path.Combine(root, "gamedata");
        using var library = new Pal4ScriptLibrary(Path.Combine(root, "script.cpk"));
        using var sceneData = new Pal4SceneData(Path.Combine(root, "scenedata.cpk"));

        foreach (bool common in new[] { false, true })
            foreach (int answer in new[] { 0, 1 })
                CheckBranch(library, check, common, answer);
        CheckPeriodicMessage(library, check);
        CheckObjects(library, sceneData, check);
        CheckOriginalCover(library, sceneData, check);

        // A short shipped selection script: choosing No must return control,
        // not silently execute its first branch through a zero return stub.
        var real = new Pal4GameSession(library) { SceneData = sceneData };
        real.StartAtStoryPoint(Pal4StoryPoints.Find("shouyang-city")!);
        Settle(real);
        check(real.StartFunction("Q03", "func2099"), "Original Q03 choice script starts");
        for (int i = 0; i < 300 && real.Prompts.Current == null; i++) real.Tick(0.05f);
        var original = real.Prompts.Current;
        check(original is { Kind: Pal4PromptKind.Selection } && original.Choices.Count == 2 && original.DefaultIndex == 1,
            "Original Q03 script reaches its real two-choice decision with No highlighted");
        if (original != null)
        {
            real.Run(60, 0.05f);
            check(real.Prompts.Current?.Id == original.Id && !real.CanWalk,
                "Automatic dialogue does not answer the original decision");
            real.Prompts.Choose(original.Id, 1);
            Settle(real);
            check(real.Prompts.Current == null && real.FaultCount == 0 && real.AbortCount == 0,
                "Original Q03 No branch resumes the VM and unlocks the player");
        }
    }

    private static void CheckBranch(Pal4ScriptLibrary library, Action<bool, string> check, bool common, int answer)
    {
        var game = new Pal4GameSession(library);
        var code = new List<(AsOpcode, byte[])>();
        if (!common)
        {
            AddStringCall(code, game, "giSelectDialogAddItem", "first");
            AddStringCall(code, game, "giSelectDialogAddItem", "second");
            code.Add((AsOpcode.Set4, BitConverter.GetBytes(1)));
            Sys(code, game, "giSelectDialogSetDefaultSelect");
        }
        if (common)
        {
            code.Add((AsOpcode.Set4, BitConverter.GetBytes(0.5f)));
            code.Add((AsOpcode.Set4, BitConverter.GetBytes(0.5f)));
        }
        AddStringCall(code, game, common ? "giShowCommonDialogInSelectMode" : "giShowSelectDialog", "question");
        Sys(code, game, common ? "giCommonDialogGetLastSelect" : "giSelectDialogGetLastSelect");
        StoreResult(code);
        StartCode(game, code);
        for (int i = 0; i < 30 && game.Prompts.Current == null; i++) game.Tick(0.05f);
        var prompt = game.Prompts.Current!;
        game.Run(30, 0.05f);
        game.AdvanceDialog(); game.Tick(0.05f);
        check(prompt != null && game.Prompts.Current?.Id == prompt.Id && game.GetSharedGlobal(7) == 999,
            $"{(common ? "Common" : "Select")} VM waits for explicit input, not advance/timers");
        if (prompt == null) return;
        game.Prompts.Choose(prompt.Id, answer);
        check(!game.StartFunction("Q01", "func1001"), "A queued decision result cannot be overwritten by another script");
        for (int i = 0; i < 30 && game.Vm.IsRunning; i++) game.Tick(0.05f);
        int expected = common ? (answer == 0 ? 1 : 0) : answer;
        check(game.GetSharedGlobal(7) == (uint)expected &&
            game.FaultCount == 0 && game.AbortCount == 0 && game.CanWalk,
            $"{(common ? "Common" : "Select")} actual VM branch receives answer {expected}");
    }

    private static void CheckObjects(Pal4ScriptLibrary library, Pal4SceneData data, Action<bool, string> check)
    {
        var game = new Pal4GameSession(library) { SceneData = data };
        game.StartScene("M06", "4");
        var obj = game.Population.Objects.First(o => o.InitiallyVisible);
        check(game.IsObjectVisible(obj.Name.ToLowerInvariant()) && !game.IsObjectVisible("not-an-object"),
            "Object queries read authored visibility case-insensitively and reject missing names");
        foreach (bool visible in new[] { false, true })
        {
            var code = new List<(AsOpcode, byte[])>
            {
                (AsOpcode.Set4, BitConverter.GetBytes(1)),
                (AsOpcode.Set4, BitConverter.GetBytes(0.3f)),
            };
            AddStringCall(code, game, visible ? "giOBJBlendIn" : "giOBJBlendOut", obj.Name);
            AddStringCall(code, game, "giGetVisibleObject", obj.Name);
            StoreResult(code); StartCode(game, code);
            game.Tick(0.05f); game.Tick(0.05f);
            check(game.IsObjectVisible(obj.Name) == visible && game.GetSharedGlobal(7) == 999,
                "Blend updates the query/render state together and honours its sync wait");
            for (int i = 0; i < 40 && game.Vm.IsRunning; i++) game.Tick(0.05f);
            check(game.GetSharedGlobal(7) == (visible ? 1u : 0u) && game.FaultCount == 0,
                "Visible-object result reaches the bytecode after a blend");
        }
    }

    private static void CheckPeriodicMessage(Pal4ScriptLibrary library, Action<bool, string> check)
    {
        var game = new Pal4GameSession(library);
        var main = new List<(AsOpcode, byte[])>
        {
            (AsOpcode.Set4, BitConverter.GetBytes(game.Vm.PushObject("periodic_prompt"))),
            (AsOpcode.Set4, BitConverter.GetBytes(1f)),
        };
        Sys(main, game, "giTimeScript"); main.Add((AsOpcode.Ret, BitConverter.GetBytes((ushort)0)));
        var periodic = new List<(AsOpcode, byte[])>
        {
            (AsOpcode.Set4, BitConverter.GetBytes(0.5f)),
            (AsOpcode.Set4, BitConverter.GetBytes(0.5f)),
        };
        // Both VMs have separate string heaps: use a heap-free empty string
        // fallback in this synthetic host call, the decision ownership matters.
        periodic.Add((AsOpcode.Set4, BitConverter.GetBytes(12345)));
        Sys(periodic, game, "giShowCommonDialog");
        periodic.Add((AsOpcode.Set4, BitConverter.GetBytes(77)));
        periodic.Add((AsOpcode.Movga4, BitConverter.GetBytes(-9)));
        periodic.Add((AsOpcode.Ret, BitConverter.GetBytes((ushort)0)));
        var module = new AsModule();
        module.Functions.Add(new AsFunction { Name = "main", Inst = Bytes(main) });
        module.Functions.Add(new AsFunction { Name = "periodic_prompt", Inst = Bytes(periodic) });
        game.Vm.SetFunction(module, 0);
        for (int i = 0; i < 30 && game.Prompts.Current == null; i++) game.Tick(0.05f);
        var prompt = game.Prompts.Current;
        check(prompt is { Kind: Pal4PromptKind.Message } && !game.Vm.IsRunning && !game.CanWalk,
            "A periodic VM can own a message without allowing player movement");
        game.AdvanceDialog(); game.Tick(0.05f);
        check(game.GetSharedGlobal(8) == 77 && game.Prompts.Current == null && game.FaultCount == 0,
            "Message acknowledgement resumes the periodic owner instead of the foreground VM");
    }

    private static void CheckOriginalCover(Pal4ScriptLibrary library, Pal4SceneData data, Action<bool, string> check)
    {
        var game = new Pal4GameSession(library) { SceneData = data };
        game.StartScene("M06", "1A"); game.SetSharedGlobal(0, 31100);
        check(game.IsObjectVisible("cover02"), "Original Nvluoyan cover starts closed in data block 1A");
        game.StartFunction("M06", "func1007"); Settle(game);
        check(game.Transitions.Count == 0, "Original M06 exit script rejects the still-visible cover");
        var vm = game.Vm;
        vm.PushU32(0); vm.PushU32(BitConverter.SingleToUInt32Bits(0.3f));
        vm.PushU32((uint)vm.PushObject("cover02"));
        vm.Context.Functions.Single(e => e.Name == "giOBJBlendOut").Invoke(vm);
        game.StartFunction("M06", "func1007"); Settle(game);
        check(game.Transitions.Count == 1 && !game.IsObjectVisible("cover02") &&
            game.FaultCount == 0 && game.AbortCount == 0,
            "Original M06 cover query opens its authored scene transition after hiding");
        Console.WriteLine($"M06 cover transition: {string.Join(",", game.Transitions)} data={game.DataBlock}");
    }

    private static void AddStringCall(List<(AsOpcode, byte[])> code, Pal4GameSession game, string host, string text)
    {
        code.Add((AsOpcode.Set4, BitConverter.GetBytes(game.Vm.PushObject(text)))); Sys(code, game, host);
    }
    private static void Sys(List<(AsOpcode, byte[])> code, Pal4GameSession game, string name) =>
        code.Add((AsOpcode.CallSys, BitConverter.GetBytes(-game.Vm.Context.Functions.FindIndex(e => e.Name == name) - 1)));
    private static void StoreResult(List<(AsOpcode, byte[])> code)
    {
        code.Add((AsOpcode.Rret4, [])); code.Add((AsOpcode.Movga4, BitConverter.GetBytes(-8)));
        code.Add((AsOpcode.Ret, BitConverter.GetBytes((ushort)0)));
    }
    private static void StartCode(Pal4GameSession game, List<(AsOpcode, byte[])> code)
    {
        game.Vm.Reset(); game.SetSharedGlobal(7, 999);
        var module = new AsModule(); module.Functions.Add(new AsFunction { Name = "decision_test", Inst = Bytes(code) });
        game.Vm.SetFunction(module, 0);
    }
    private static byte[] Bytes(List<(AsOpcode, byte[])> code)
    {
        var bytes = new List<byte>();
        foreach (var (op, operand) in code) { bytes.Add((byte)op); bytes.AddRange(new byte[3]); bytes.AddRange(operand); }
        return bytes.ToArray();
    }
    private static void Settle(Pal4GameSession game)
    {
        for (int i = 0; i < 3000 && (i == 0 || !game.CanWalk); i++) game.Tick(0.05f);
        if (!game.CanWalk || game.FaultCount != 0 || game.AbortCount != 0)
            throw new Exception("Decision regression did not return control");
    }
    private static IEnumerable<JsonNode> Walk(JsonNode node)
    {
        yield return node;
        IEnumerable<JsonNode?> children = node is JsonObject obj ? obj.Select(p => p.Value)
            : node is JsonArray array ? array : [];
        foreach (var child in children) if (child != null) foreach (var descendant in Walk(child)) yield return descendant;
    }
}
