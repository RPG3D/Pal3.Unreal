using PalUiFramework.Null;
using Pal.UI;
using Pal.UI.Frontend;
using Pal3.Core;
using Pal3.Runtime;
using Pal3.UI.Frontend;
using Pal4.Core.Archive;
using Pal4.Core.Game;
using Pal4.Core.UI;
using Pal4.UI.Frontend;
using Pal5.Runtime;
using Pal5.UI.Frontend;

internal static class GameMenuChecks
{
    private sealed class EmptySlots : IPal3SaveFiles, IPal5SaveFiles
    {
        public bool Exists(string name) => false;
        public DateTime LastWriteTime(string name) => throw new FileNotFoundException();
        public string Read(string name) => throw new FileNotFoundException();
        public void WriteAtomic(string name, string text) => throw new Exception("Title menu attempted a write");
    }

    public static void Run(Action<bool,string> check)
    {
        using var viewport = new NullUi();
        NullSurface Mount(string json) => viewport.Mount(json);
        foreach (var profile in new[] { Pal3Profile.Original, Pal3Profile.SideStory })
        {
            var session = new Pal3Session(profile);
            var slots = new Pal3SaveSlots(session,new EmptySlots());
            var file = profile.Files.GetScnFileVirtualPath("q02","qH");
            var entries = Pal3SceneCatalog.List(profile,[file,file.ToUpperInvariant(),"other.cpk\\foo.txt",
                profile.Files.GetScnFileVirtualPath("q03","bad")],
                path => path == profile.Files.GetSceneSceFileVirtualPath("q02"));
            check(entries.Length == 1 && entries[0] == ("q02","qh"), profile.GameId + " canonical scene paths");
            using var menu = new Pal3MenuPresenter(Mount, () => (1920,1080), session, slots,
                () => new ScenePicker(entries,profile.Scenes.SceneCpkNameInfos), true,
                () => throw new Exception("capture in title"), () => "关", () => { });
            menu.OpenSaves();
            check(menu.HandleAction("slot_99") == "ok" && menu.HandleAction("save_selected") == "read-only" &&
                !viewport.Top!.IsVisible("save_selected"), "last manual slot read-only on title");
            menu.OpenScenes();
            string? chosen = null;
            menu.SceneRequested += (city,scene) => chosen = city + "/" + scene;
            menu.HandleAction("area_q02");
            check(menu.HandleAction("scene_bad") == "unknown" && chosen == null, "unknown room blocked");
            menu.HandleAction("scene_back");
            check(viewport.Top!.IsVisible("area_q02"), "room back to area");
            menu.HandleAction("AREA_Q02");
            menu.HandleAction("SCENE_QH");
            check(chosen == "q02/qh", "case independent room dispatch");
        }

        using (var page = Mount(SharedLayouts.BuildSaveMenu(1920,1080,20)))
        {
            int capacity = page.Document.Layout.Lists["save_slots"].Rows.Count;
            int reads = 0;
            var list = new SaveListPresenter(page.Document, 20, i =>
            {
                ++reads;
                return new(i,"Slot "+i,"",false,false,i>0,"");
            });
            check(capacity == 8 && reads == capacity, "initial save rows are read lazily");
            list.Refresh(0);
            list.Refresh(1);
            list.Refresh(1,confirming:true);
            check(list.RowWrites == capacity + 2 && page.Text("save_selected") == "确认覆盖存档", "incremental row writes");
            list.Scroll(false);
            float before = page.ScrollOffset("save_slots");
            list.Refresh(1,confirming:true);
            check(before > 0 && page.ScrollOffset("save_slots") == before, "scroll does not snap back");
            int beforeWrite = list.RowWrites;
            list.Refresh(1,1);
            check(list.RowWrites == beforeWrite + (page.Document.RowForAction("save_slots", "slot_1") == null ? 0 : 1)
                && page.Text("save_selected") == "写入存档", "write touches only a mounted saved row");
            list.Refresh(20);
            check(page.Document.RowForAction("save_slots", "slot_20") is { } last && page.Press(last) &&
                page.Document.TryConsumeClick(out var click) && click == "slot_20", "last save slot receives its own action");
        }

        using (var page = Mount(PresentationLayout.Arrange(SharedLayouts.Read("PresentationMenu.json"),1920,1080,true,true,false)))
        {
            var levels = new AudioLevels();
            int changes = 0;
            bool hidden = false;
            float fps = 30;
            var settings = new PresentationPresenter(page.Document,levels,() => changes++,
                () => new PresentationValues(fps,1,0,1920,1080,1,null,hidden),
                action => { if (action.Option != PresentationOption.FrameRateLimit) return false; fps = action.Value; return true; },
                value => hidden = value, separateEffects:true);
            check(settings.Handle("PAL4_AUDIO_BGM_MINUS") == "ok" && changes == 1 &&
                page.Text("pal4_audio_bgm_value") == "90%", "common volume update");
            check(settings.Handle("pal4_presentation_stick_toggle") == "ok" && hidden, "stick toggle");
            check(settings.Handle("pal4_presentation_fps_60") == "ok" &&
                page.Text("pal4_presentation_fps_value") == "60 FPS", "renderer readback");
            check(!page.Document.Layout.Elements.ContainsKey("pal4_presentation_inset_row") && settings.Handle("pal4_presentation_inset_on") == "unavailable",
                "unsupported shadows hidden and rejected");
            check(settings.Handle("pal4_presentation_aa_taa") == "unavailable" &&
                page.Text("pal4_presentation_aa_value") == "FXAA", "rejected values never appear applied");
        }

        if (Environment.GetEnvironmentVariable("PAL4_DATA_PATH") is not { Length: > 0 } root) return;
        if (Directory.Exists(Path.Combine(root,"gamedata"))) root = Path.Combine(root,"gamedata");
        using var library = new Pal4ScriptLibrary(Path.Combine(root,"script.cpk"));
        using var scenes = new Pal4SceneData(Path.Combine(root,"scenedata.cpk"));
        using var archive = Pal4CpkArchive.Open(Path.Combine(root,"ui.cpk"));
        var game = new Pal4GameSession(library){ SceneData = scenes };
        check(game.StartAtStoryPoint(new("test","test","Q06","Q06Q",90100)),"PAL4 start");
        game.RunUntilIdle(20000);
        check(game.RequestWorldMap(),"PAL4 open map");
        var layout = Pal4WorldMapLayout.Build(archive,1920,1080);
        using var host = Mount(layout.Json);
        var map = new Pal4WorldMapPresenter(host.Document,layout.Buttons);
        map.Tick(game);
        var target = layout.Buttons.First(b => Pal4WorldMapLayout.TryGetDestination(b.Normal.Image,out var id) && id == "M11");
        string actionId = "wm_" + target.Id;
        check(host.Document.SiblingIndex(actionId, 1) < host.Document.SiblingIndex(Pal4WorldMapLayout.CloseButtonId, 5) &&
            host.Document.SiblingIndex(Pal4WorldMapLayout.CloseButtonId, 5) <
                host.Document.SiblingIndex(Pal4WorldMapLayout.ConfirmYesId, 10), "map buttons stay below confirmation");
        check(map.HandleAction(game,actionId.ToUpperInvariant()) == "confirm" && map.PendingDestination == "M11","map selection");
        check(map.HandleAction(game,Pal4WorldMapLayout.CloseButtonId) == "ignored" && game.WorldMapOpen,"map confirmation is modal");
        map.HideConfirm();
        check(map.HandleAction(game,Pal4WorldMapLayout.ConfirmYesId) == "ignored" && game.WorldMapOpen,"cancel prevents stale travel");
        map.HandleAction(game,actionId);
        check(map.HandleAction(game,Pal4WorldMapLayout.ConfirmYesId) == "ok" && !game.WorldMapOpen,"confirmed travel");
    }

    private sealed class TestPause(Pal5StoryController story, NullUi viewport) : Pal5PausePresenter(story, false,
        (json, layer, mode) => viewport.Mount(json, mode),
        () => (1920,1080), () => "关", () => { });

    public static void CheckPal5Menu(Pal5.Core.Game.Pal5GameData data, Action<bool,string> check)
    {
        using var session = new Pal5StoryController(data, new EmptySlots());
        using var viewport = new NullUi();
        using var menu = new TestPause(session,viewport);
        menu.Main();
        var main = menu.Current!;
        check(main.Layout.Elements.ContainsKey(MenuLayouts.StatsId), "one performance command");
        check(menu.TryShortcut("Tab") && menu.ConsumeClicked(out var action) &&
            action == "pal4_menu_resume" && !menu.ConsumeClicked(out _), "PAL5 pause shortcut fires once");
        menu.Dispatch("pal4_menu_saves");
        check(!main.IsValid && menu.Page == "saves" && menu.RowWrites == 8,"pause to save");
        menu.Dispatch("slot_3");
        check(menu.RowWrites == 10, "PAL5 two-row update");
        menu.Dispatch("saves_original");
        check(menu.Page == "story" && menu.PageRefreshes == 1,"save to story");
        menu.Dispatch("story_close");
        check(menu.Page == "main","story returns to pause");
    }
}
