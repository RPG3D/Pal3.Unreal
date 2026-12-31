using System.Numerics;
using Pal5.Core.Game;
using Pal5.Runtime;

namespace Pal5.Cli;

// Exercise the same controller as UE without touching the player's save directory.
internal static class Pal5RuntimeChecks
{
    private sealed class MemoryFiles : IPal5SaveFiles
    {
        public readonly Dictionary<string, string> Files = new();
        public int Writes;
        public bool Exists(string name) => Files.ContainsKey(name);
        public string Read(string name) => Files[name];
        public void WriteAtomic(string name, string text)
        {
            Files[name] = text;
            Writes++;
        }
    }

    public static int CheckDisposal(string path)
    {
        var weak = new List<(string Name, WeakReference Target)>();
        // Keep the retired entry points alive to simulate Lua retaining a host
        // closure, even on runtimes that collect the suspended thread promptly.
        var retired = RetireSessions(path, weak);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var survivors = weak.Where(x => x.Target.IsAlive).Select(x => x.Name).ToArray();
        GC.KeepAlive(retired);
        if (survivors.Length != 0)
            throw new InvalidDataException("Retained PAL5 state: " + string.Join(", ", survivors));
        Console.WriteLine($"Released {weak.Count} references across title/story/restore checks");
        return 0;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static List<object> RetireSessions(string path, List<(string, WeakReference)> weak)
    {
        var data = Pal5GameData.Load(path);
        var retired = new List<object>();
        weak.Add(("game data", new(data)));
        void Watch(string stage, Pal5LuaDirector director)
        {
            retired.Add(director);
            weak.Add((stage + " context", new(director.Context)));
            if (director.Context.Scene is { } scene) weak.Add((stage + " scene", new(scene)));
            var host = new object();
            director.Context.SoundRequested += (_, _) => GC.KeepAlive(host);
            weak.Add((stage + " callback", new(host)));
        }

        if (data.Profile.ScriptedTitle)
        {
            using var title = Pal5LuaDirector.CreateTitle(data);
            title.Update(0);
            if (title.Context.Scene == null || title.Error != null) throw new InvalidDataException("Title load failed");
            Watch("title", title);
        }

        using var story = new Pal5StoryController(data, new MemoryFiles());
        retired.Add(story);
        story.Director.Update(0);
        if (story.Director.YieldCount == 0 || story.Director.Error != null)
            throw new InvalidDataException("Expected suspended new game");
        Watch("new game", story.Director);
        for (int i = 0; i < 3; i++)
        {
            story.Restore(data.StorySnapshots[i].Snapshot!);
            if (story.Context.Scene == null || story.Director.Error != null)
                throw new InvalidDataException($"Restore {i} failed");
            Watch($"restore {i}", story.Director);
        }
        story.Dispose(); // The enclosing using must be safe too.
        return retired;
    }

    public static void Run(Pal5GameData data)
    {
        static void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidDataException("PAL5 controller regression: " + name);
        }

        // PAL5 scripts fade the current music out and later fade the same
        // stream back in (e.g. sleep_touch/player_sleep). The context must
        // keep the track id and forward the optional fade range/duration.
        var mixer = new Pal5ScriptContext(data);
        (int Id, float Volume, double Fade)? played = null;
        (double Ms, float? From, float To)? fadeOut = null, fadeIn = null;
        mixer.MusicRequested += (id, volume, fade) => played = (id, volume, fade);
        mixer.MusicFadeOutRequested += (ms, from, to) => fadeOut = (ms, from, to);
        mixer.MusicFadeInRequested += (ms, from, to) => fadeIn = (ms, from, to);
        mixer.PlayMusic(164, 100, 500);
        Check(played == (164, 100f, 500d), "PlayMusic forwards fade duration");
        mixer.MusicFadeOut(1000);
        Check(mixer.MusicId == 164 && fadeOut == (1000d, (float?)null, 0f), "fade-out keeps current track");
        mixer.MusicFadeIn(1000);
        Check(mixer.MusicId == 164 && fadeIn == (1000d, (float?)null, 100f), "fade-in restores current track");
        mixer.MusicFadeOut(250, 0, 50);
        Check(fadeOut == (250d, 0f, 50f), "explicit zero differs from omitted start");
        mixer.MusicFadeIn(1500, 100, 0);
        Check(fadeIn == (1500d, 100f, 0f), "fade range forwards start/end levels");

        var files = new MemoryFiles();
        using var story = new Pal5StoryController(data, files);
        if (data.Profile == Pal5Profile.Original)
        {
            var point = data.StorySnapshots[48].Snapshot!;
            var old = point with
            {
                Players = point.Players.Select(p => p with
                {
                    Position = p.Id == 8 ? p.Formation : p.Position with { Y = 0 }
                }).ToArray(),
                Npcs = point.Npcs.Select((p, i) => i == 0 ? p with
                    { Position = p.Position with { Y = 4567 } } : p).ToArray()
            };
            string original = old.Serialize();
            void Validate(bool allowMigration) => Program.ValidateSnapshot(data, 49, old.Map, old.Progress,
                old.Quest, "legacy deck", old, allowMigration);
            Validate(true);
            bool strictRejected = false;
            try { Validate(false); }
            catch (InvalidDataException) { strictRejected = true; }
            Check(strictRejected, "embedded snapshots must already contain corrected positions");
            story.Restore(old);
            var restored = story.Context;
            var migrated = old.NormalizePositions(restored.Scene!);
            Check(ReferenceEquals(migrated, migrated.NormalizePositions(restored.Scene!)) &&
                ReferenceEquals(point, point.NormalizePositions(restored.Scene!)), "stable snapshot normalization");
            var leader = restored.Players[restored.MainPlayerId];
            Check(leader.Position.Y > 2300 && Vector3.Distance(leader.Position, restored.Players[8].Position) < 100,
                "legacy elevated deck and stranded member");
            Check(restored.Npcs[old.Npcs[0].Id].Position.Y == 4567 && restored.CameraEye == old.Eye &&
                restored.CameraLook == old.Look && original == old.Serialize(), "explicit placements and saved camera");
            restored.SnapFollowCamera();
            Check(restored.CameraLook.Y > leader.Position.Y, "follow camera on deck");
            var swap = data.StorySnapshots[119].Snapshot!;
            story.Restore(swap with { Players = swap.Players.Select(p => p with
                { Position = p.Id == 1 ? new Vector3(7782, 0, 1952) : p.Formation }).ToArray() });
            Check(story.Context.Players.Values.All(p => p.Position.Y > 2100) &&
                story.Context.Players.Values.Select(p => p.Position).Distinct().Count() == swap.Players.Length,
                "leader changed while party was at origin");
        }
        if (data.Profile == Pal5Profile.Prequel)
        {
            // Two cross-map calls used to restore the caller's blocked position.
            // The Shushan case deliberately keeps the valid outer handoff.
            foreach (var (index, script) in new (int, uint)[] { (168, 7727), (192, 7787), (198, 7843) })
            {
                var snapshot = data.StorySnapshots[index - 1].Snapshot!;
                using var run = Pal5LuaDirector.FromSave(data, data.StorySnapshots[index - 2].Snapshot!);
                Check(run.StartScript(script), $"start handoff {script}");
                run.RunToCompletion(20000);
                Check(run.Error == null && run.Context.Scene?.MapId == snapshot.Map &&
                    run.Context.StoryProgress == snapshot.Progress && run.Context.CanExplore, $"handoff {script}");
                foreach (var player in snapshot.Players)
                    Check(run.Context.Players[player.Id].Position == player.Position, $"handoff {script} party {player.Id}");

                story.Restore(snapshot);
                if (index == 198)
                {
                    var saved = story.Director.CaptureSave();
                    Check(saved.PlatformHandles?.Order().SequenceEqual([31, 34]) == true, "recover scripted platforms");
                    story.Restore(Pal5Save.Parse(data, saved.Serialize()));
                    var stage = story.Context;
                    var scene = stage.Scene!;
                    Check(Math.Abs(scene.ActorHeightAt(2149, 4674) - 2430.5f) < .2f, "restored altar");
                    stage.NpcSetVisible(31, 0);
                    Check(scene.ActorHeightAt(2149, 4674) == scene.HeightAt(2149, 4674), "hidden altar");
                    stage.NpcSetVisible(34, 1);
                    var step = scene.MoveAndSlide(new(2149, 2430.5f, 4674), new(2, 0));
                    Check(step.X > 2150 && Math.Abs(step.Y - 2430.5f) < 1, "walk on alternate altar");
                    stage.NpcDestroy(34);
                    Check(scene.ActorHeightAt(2149, 4674) == scene.HeightAt(2149, 4674), "destroyed altar");
                    story.Restore(snapshot);
                    Check(run.StartScript(7862), "start altar scene");
                    for (int tick = 0; tick < 3000 && run.Error == null && !run.Finished; tick++)
                    {
                        run.Update(.1f);
                        if (run.Context.Dialog?.VisibleText.Contains("人界水脉") == true) break;
                        if (run.Context.Dialog != null) run.Context.CloseDialog();
                    }
                    Check(run.Context.Dialog?.VisibleText.Contains("人界水脉") == true &&
                        Math.Abs(run.Context.Npcs[1].Position.Y - 2430.5f) < .2f, "Xiahou on altar at dialogue 85173");
                }
                var actor = story.Context.Players[story.Context.MainPlayerId];
                var origin = actor.Position;
                Check(story.Context.Scene!.WalkGrid?.Allows(new(origin.X, origin.Z)) == true, $"walk grid {index}");
                for (int i = 0; i < 8; i++)
                {
                    actor.Position = origin;
                    float angle = i * MathF.PI / 4;
                    story.TickExploration(new(new(MathF.Cos(angle), MathF.Sin(angle))), 1f / 60f);
                    Check(Vector3.Distance(actor.Position, origin) > 1f, $"blocked at {index}, direction {i}");
                }
            }
        }
        var first = data.StorySnapshots[0].Snapshot!;
        // Releasing movement must reach the controller on the very next frame.
        // PAL5's first snapshot is map 14, where Unity used to keep running in place.
        foreach (var (strength, animation) in new[] { (1f, 202), (.4f, 201) })
        {
            story.Restore(first);
            var player = story.Context.Players[story.Context.MainPlayerId];
            var start = player.Position;
            story.TickExploration(new(default, Stick: new(0, strength)), 1f / 60f);
            Check(player.Position != start && player.Animation == animation, $"start movement {animation}");
            var stopped = player.Position;
            story.TickExploration(default, 1f / 60f);
            Check(player.Position == stopped && player.Animation == player.IdleAnimation,
                $"release movement {animation} returns to idle without displacement");
        }
        story.Restore(first);
        var probe = story.Context;
        var actorAtStart = probe.Players[probe.MainPlayerId];
        var originBeforeInput = actorAtStart.Position;
        Check(Pal5ExplorationInput.IsTap(28, 0, .7) && !Pal5ExplorationInput.IsTap(20, 20, .1) &&
            !Pal5ExplorationInput.IsTap(0, 0, .71), "tap movement and hold limits");
        story.TickExploration(default, .05f);
        var eye = probe.CameraEye;
        story.TickExploration(new(default, CameraStick: .15f), .05f);
        Check(probe.CameraEye == eye, "camera dead zone");
        story.TickExploration(new(default, Turn: 1), .05f);
        Check((probe.CameraEye != eye) == story.CanTurnCamera && actorAtStart.Position == originBeforeInput,
            "free camera turns in place and a trail locks the camera");
        story.TickExploration(new(default, CameraStick: -.6f), .05f);
        Check(Vector3.Distance(probe.CameraEye, eye) < .01f, "keyboard and stick turn rates agree");
        story.TickExploration(new(Vector2.UnitX, -Vector2.UnitX), .05f);
        Check(actorAtStart.Position == originBeforeInput, "keyboard and stick cancel");
        story.TickExploration(new(new(.05f, 0)), .05f);
        Check(actorAtStart.Position == originBeforeInput, "movement dead zone");
        story.TickExploration(new(Vector2.UnitY, Vector2.UnitY), .05f);
        var combined = actorAtStart.Position;
        story.Restore(first);
        story.TickExploration(new(Vector2.UnitY), .05f);
        Check(story.Context.Players[story.Context.MainPlayerId].Position == combined, "combined movement capped");
        story.TickExploration(new(new(float.NaN, 0)), .05f);
        var still = story.Context.Players[story.Context.MainPlayerId];
        Check(still.Position == combined && still.Animation == still.IdleAnimation, "invalid input releases movement");
        story.Context.PlayerSetAnim(story.Context.MainPlayerId, 202);
        story.TickExploration(default, .05f);
        Check(still.Animation == 202, "stationary exploration preserves scripted animation");
        story.Context.PlayerControl(0);
        story.TickExploration(new(Vector2.UnitY, Turn: 1), .05f);
        Check(still.Position == combined && still.Animation == 202, "script retains control");
        story.Restore(first with { Events = [] });
        var walker = story.Context.Players[story.Context.MainPlayerId];
        bool blocked = false;
        for (int step = 0; step < 240 && !blocked; step++)
        {
            Vector3 previous = walker.Position;
            story.TickExploration(new(Vector2.UnitY), .1f);
            blocked = walker.Position == previous;
        }
        Check(blocked && walker.Animation == walker.IdleAnimation, "blocked movement cannot run in place");
        story.Restore(first);
        var context = story.Context;
        bool rejected = false;
        try { story.Restore(first with { Game = "other" }); }
        catch (InvalidDataException) { rejected = true; }
        Check(rejected && story.Context == context, "bad restore keeps live session");
        Check(story.CanControl && story.CanSave && !context.AutoChoose, "manual handoff");
        Check(!story.AutoSave() && files.Writes == 0, "restore preserves autosave");
        context.FlagSet(data.Profile.StoryFlag, first.Progress + 1);
        Check(story.AutoSave() && !story.AutoSave(), "signal only a completed autosave");
        Check(files.Writes == 1 && story.Saves.Read(0).Progress == first.Progress + 1, "one autosave per handoff");
        context.FlagSet(data.Profile.StoryFlag, first.Progress);

        files.Files["slot_3.json"] = "{";
        var menu = new Pal5MenuController(story, false);
        menu.OpenSaves();
        Pal5MenuResult Save(string id) => menu.Dispatch("saves", id);
        Check(Save("save_selected").Status == "read-only", "slot zero");
        Save("slot_3");
        Check(Save("load_selected").Status == "empty", "corrupt slot");
        Save("Slot_2");
        Check(Save("save_selected").Action == Pal5MenuAction.Saved, "manual slot");
        Check(Save("save_selected").Status == "confirm", "confirm overwrite");
        Save("Slot_1");
        Save("slot_2");
        Check(Save("save_selected").Status == "confirm" && files.Writes == 2, "selection resets confirm");
        Check(Save("save_selected").Action == Pal5MenuAction.Saved && files.Writes == 3, "confirmed overwrite");
        Check(Save("LOAD_SELECTED").Save?.Map == first.Map, "case insensitive load");

        var title = new Pal5MenuController(story, true);
        title.OpenSaves();
        title.Dispatch("saves", "slot_2");
        Check(title.Dispatch("saves", "save_selected").Status == "read-only", "title is read only");
        title.Dispatch("story", "story_next");
        Check(title.Dispatch("story", "story_0").Point == data.StorySnapshots[8], "story page");
        Check(title.Dispatch("story", "back").Action == Pal5MenuAction.Saves, "title back");
        Check(menu.Dispatch("story", "back").Action == Pal5MenuAction.Main, "pause back");

        if (data.Profile == Pal5Profile.Prequel)
        {
            // Real Mingzhou lines. The script can use a temporary speaker handle.
            context.UiDialog(75424, 193, 2, 57, 0, 0);
            var xia = story.GetDialogInfo();
            Check(xia.Right && xia.PortraitRegion is { U0: 0, V0: 1500f / 2048f, U1: 450f / 2048f, V1: 2000f / 2048f } uv &&
                uv.Atlas.EndsWith("z08@", StringComparison.OrdinalIgnoreCase) && data.UiImagePath(uv.Atlas) != null,
                "Xia portrait and exact atlas bounds");
            context.UiDialog(75415, 521, 0, 1, 0, 0);
            Check(story.GetDialogInfo() is { Right: false, PortraitRegion: { } xiahou } &&
                xiahou.Atlas.EndsWith("z11@", StringComparison.OrdinalIgnoreCase), "Xiahou portrait");
            context.UiDialog(75399, 100, 0, 27, 0, 0);
            Check(story.GetDialogInfo().PortraitRegion == null, "no adjacent portrait for a bystander");
            context.AdvanceDialog();
        }
        Check(story.AutoDialogue, "automatic dialogue enabled by default");
        context.UiDialog(1, 0, 0, 0, 0, 0);
        story.UpdateDialogue(2, false, true);
        story.UpdateDialogue(0.3f, false, false);
        Check(context.IsDialogOpen, "voice tail");
        story.UpdateDialogue(0.11f, false, false);
        Check(!context.IsDialogOpen, "voice finished");
        context.UiDialog(1, 0, 0, 0, 0, 0);
        story.UpdateDialogue(2.99f, false, false);
        Check(context.IsDialogOpen, "unvoiced reading time");
        story.UpdateDialogue(0.02f, false, false);
        Check(!context.IsDialogOpen, "unvoiced advance");
        IReadOnlyList<Pal5TextRun>? message = null;
        void OnMessage(IReadOnlyList<Pal5TextRun> runs) => message = runs;
        context.MessageRequested += OnMessage;
        context.UiMessage(@"提示\n\1\2cff9900|任务\1\2r|！");
        Check(!context.IsDialogOpen && context.LastMessage == "提示\n任务！" &&
              message is [{ Rgb: null }, { Rgb: 0xff9900, Text: "任务" }, { Rgb: null }],
            "rich notification without opening a dialogue");
        context.UiDialog(1, 0, 0, 0, 0, 0);
        var spokenLine = context.Dialog;
        context.UiMessage("\u0001\u0002Cff9900|任务");
        Check(ReferenceEquals(context.Dialog, spokenLine) && message is [{ Rgb: 0xff9900 }],
            "message preserves a playing line");
        string id = data.Profile == Pal5Profile.Prequel ? "89646" : "51714";
        context.UiMessage(id);
        Check(context.LastMessage == Pal5ScriptContext.CleanDialogMarkup(data.Config.String(int.Parse(id))!) &&
              ReferenceEquals(context.Dialog, spokenLine), "quoted retail message ID");
        context.UiMessage("0000000002147483647");
        Check(context.LastMessage == "0000000002147483647", "unmapped numeric message remains literal");
        context.MessageRequested -= OnMessage;
        context.AdvanceDialog();

        story.SetAutoStory(true);
        var auto = story.TickExploration(new(Vector2.UnitY, Turn: 1), 1);
        Check(auto.Automatic && auto.Script == null &&
            context.Players[context.MainPlayerId].Position == originBeforeInput, "auto story ignores manual input");
        story.SetAutoStory(false);
        Check(story.AdvanceStory(2) == null && context.StoryProgress == first.Progress, "cancel debug playback");

        // Use a shipped interactive NPC and a deterministic pixel projection.
        var p = context.Players[context.MainPlayerId].Position;
        int npc = data.Profile == Pal5Profile.Original ? 4351 : 3201;
        const int handle = 99001;
        context.NpcCreateFloat(npc, handle, p.X, p.Y, p.Z);
        var target = context.Npcs[handle];
        Check(story.CanInteract(target), "interaction fixture");
        Vector2? Project(Vector3 point) => point == Pal5StoryController.PickPoint(target) ? new(320, 240) : null;
        Check(story.PickNpc(new(320, 240), 720, Project) == handle, "pointer projection");
        context.NpcDisable(handle);
        Check(story.PickNpc(new(320, 240), 720, Project) != handle && story.Interact(handle) == null, "disabled NPC");
        context.NpcEnable(handle);
        target.Position += Vector3.UnitX * 321;
        Check(story.TickExploration(new(default, Target: handle), .03f).InteractedNpc == null &&
            story.CanControl, "discard stale pointer target outside interaction range");
        target.Position = p;
        story.TickExploration(new(Vector2.UnitY), .03f);
        var controlled = context.Players[context.MainPlayerId];
        var beforeInteraction = controlled.Position;
        var result = story.TickExploration(new(Vector2.UnitY, Target: handle), .03f);
        Check(result.Script == data.Config.NpcScript(npc) && result.InteractedNpc == handle &&
            context.CurrentNpcHandle == handle && controlled.Position == beforeInteraction &&
            controlled.Animation == controlled.IdleAnimation, "interaction interrupts locomotion before movement");
        story.Restore(first);
        Check(story.Context != context && !story.AutoStory && story.AutoDialogue, "session replacement");
        Console.WriteLine($"PAL5 controller checks passed ({data.Profile.GameId})");
    }
}
