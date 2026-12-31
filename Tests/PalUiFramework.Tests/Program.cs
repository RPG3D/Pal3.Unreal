using System.Numerics;
using System.Text.Json;
using Pal.UI;
using Pal.UI.Frontend;
using Pal5.Runtime;
using Pal5.UI.Frontend;
using Pal4.Core.Archive;
using Pal4.Core.UI;
using PalUiFramework;

string root = AppContext.BaseDirectory;
while (!Directory.Exists(Path.Combine(root, "ModelController")))
    root = Directory.GetParent(root)?.FullName ?? throw new DirectoryNotFoundException("Repository root");
string layouts = Path.Combine(root, "ModelController/Pal.UI/Layouts");
string Read(string path) => File.ReadAllText(Path.Combine(layouts, path));
int assertions = 0;
void Check(bool ok, string name)
{
    if (!ok) throw new InvalidOperationException(name);
    assertions++;
}
void Near(float actual, float expected) => Check(Math.Abs(actual - expected) < .0001f, $"{actual} != {expected}");
void Reject(string json)
{
    try { UiLayout.Parse(json); }
    catch (JsonException) { assertions++; return; }
    throw new Exception("Accepted invalid layout: " + json);
}

PalUiChecks.Run(Read, Check);
FlowChecks.Run(Check);
WidgetChecks.Run(Check);
ListChecks.Run(Check);
GameMenuChecks.Run(Check);
var kinds = new HashSet<UiKind>();
int count = 0;
void Visit(UiNode node)
{
    kinds.Add(node.Kind);
    foreach (var child in node.Children) Visit(child);
}

foreach (string path in Directory.GetFiles(layouts, "*.json", SearchOption.AllDirectories))
{
    string json = File.ReadAllText(path);
    using var parsed = JsonDocument.Parse(json);
    if (!parsed.RootElement.TryGetProperty("root", out _)) continue;
    var layout = UiLayout.Parse(json);
    Visit(layout.Root);
    count++;
    if (!layout.HasAnimation("AutoSave")) continue;
    var output = new Recorder();
    using var mounted = new UiDocument(layout, output);
    Check(mounted.Animations.Play("AutoSave"), path);
    bool logo = path.EndsWith("AutoSaveLogo.json", StringComparison.Ordinal);
    mounted.Animations.Seek("AutoSave", logo ? .35f : .25f);
    Near(output.At("touch_menu_art", UiChannel.Scale), logo ? 1.06f : .94f);
    Near(output.At("touch_menu_art", UiChannel.Opacity), logo ? 1 : .55f);
    mounted.Animations.Tick(2);
    Near(output.At("touch_menu_art", UiChannel.Scale), 1);
    Near(output.At("touch_menu_art", UiChannel.Opacity), logo ? 0 : 1);
}
Check(count >= 31 && kinds.Count == 9, "All shared layouts");
var fallback = UiLayout.Parse(Read("Pal4/Pal4TitleFallback.json"));
var small = new Vector2(640, 360);
foreach (string id in new[] { "title_new", "title_load", "title_story", "title_about", "title_quit", "title_error" })
{
    var item = fallback.Elements[id];
    var pos = item.Slot.TopLeft(small);
    Check(pos.X >= 0 && pos.Y >= 0 && pos.X + item.Slot.Size.X <= small.X && pos.Y + item.Slot.Size.Y <= small.Y
        && item.Kind == (id == "title_error" ? UiKind.Text : UiKind.Button), $"PAL4 fallback {id} is reachable");
}
var actions = UiLayout.Parse(Read("Shared/CombatTouch.json"));
Check(actions.Elements["light"].Slot.Anchor == Vector2.One, "button style supplies bottom-right anchor");
Check(UiLayout.Parse(Read("Shared/ClientMessage.json")).Elements["retry"].Properties.GetProperty("fontSize").GetInt32() == 22,
    "message uses shared action style");
var controls = new Recorder();
var buttons = new UiDocument(actions, controls);
var light = buttons.Get<UiButton>("light");
Check(ReferenceEquals(light, buttons.Get<UiText>("light")), "same typed handle");
int clicked = 0;
light.Clicked += () => clicked++;
buttons.Click("light");
Check(clicked == 1 && !buttons.TryConsumeClick(out _), "typed click has a single consumer");
light.Text = "one";
light.Text = "two";
light.Opacity = 2;
Check(controls.Writes == 0 && buttons.FlushChanges() && controls.Writes == 2, "typed writes are batched");
Near(controls.At("light", UiChannel.Opacity), 1);
Check(controls.Values[("light", UiChannel.Text)].Text == "two", "last value wins");
try { buttons.Get<UiProgress>("light"); throw new Exception("bad handle type"); }
catch (InvalidOperationException) { assertions++; }
buttons.Dispose();
light.Text = "stale";
buttons.Click("light");
Check(buttons.FlushChanges() && clicked == 1 && controls.Writes == 2, "stale callbacks and writes dropped");
var siblings = UiLayout.Parse("""
{"root":{"type":"canvas","children":[{"id":"top","zorder":1},{"id":"a"},{"id":"b"}]}}
""");
Check(siblings.Root.Children.Select(n => n.Id).SequenceEqual(new[]{"a","b","top"}), "stable canvas order");
var tips = new TipPresenter();
using var tip = new UiDocument(UiLayout.Parse(Read("Shared/HudTip.json")), controls);
tips.Enqueue("first");
tips.Enqueue("second");
Check(tips.Advance(0, false) && !tips.Advance(8, true) && tips.Advance(2.25f, false), "hidden tips pause");
tips.Render(tip);
Near(controls.At("tip", UiChannel.Opacity), .5f);
Check(tips.Advance(.25f, false), "next tip");
tips.Render(tip);
Check(controls.Values[("tip", UiChannel.Text)].Text == "second", "tip order");
foreach (string mode in new[] { "basic", "detail", "full" })
{
    var profile = new PerformanceProfile();
    profile.Initialize(mode);
    profile.RecordFrame(0, 20);
    profile.RecordStory(1, 1, 1, 1, 1);
    profile.RecordFrame(1, 20);
    var metrics = new Recorder();
    using var panel = new UiDocument(UiLayout.Parse(PerformanceHudLayout.Build(profile)), metrics);
    PerformancePresenter.Refresh(panel, profile);
    Check(profile.HasStory == profile.Details && metrics.Writes == (profile.Details ? 19 : 7), "performance rows " + mode);
    Check(panel.Layout.Elements.ContainsKey(PerformanceHudLayout.GraphId) == profile.Graph, "performance graph " + mode);
}
var touchSink = new Recorder();
using var pad = new UiDocument(UiLayout.Parse(Read("Pal4/Pal4TouchButtons.json")), touchSink);
var touch = new Pal4TouchPresenter(pad, false, false);
touch.Update(true, true, Pal4TouchAction.Jump);
Check(touchSink.Shown("touch_jump") && !touchSink.Shown("touch_action"), "only jump active");
pad.Click("touch_jump");
Check(touch.Update(true, true, Pal4TouchAction.Talk) == Pal4TouchAction.None, "stale jump never selects conversation");
pad.Click("touch_action");
Check(touch.Update(true, true, Pal4TouchAction.Talk) == Pal4TouchAction.Talk, "typed talk click");
pad.Click("touch_action");
pad.Click("touch_menu");
pad.Click("touch_worldmap");
Check(touch.Update(true, true, Pal4TouchAction.Talk) == Pal4TouchAction.Menu && !pad.TryConsumeClick(out _), "single modal action");
pad.Click("touch_menu");
touch.Update(false, true, Pal4TouchAction.Jump);
Check(!touchSink.Shown("touch_menu") && !touchSink.Shown("touch_worldmap") && touch.Prompt == null &&
    touch.Update(true, true, Pal4TouchAction.Jump) == Pal4TouchAction.None, "no input behind menus");
pad.Click("touch_jump");
Check(touch.Update(true, true, Pal4TouchAction.Jump) == Pal4TouchAction.Jump, "typed jump click");
var loadingSink = new Recorder();
using var loading = new UiDocument(UiLayout.Parse(LoadingPresenter.Build(1920, true)), loadingSink);
var progress = new LoadingPresenter(loading, "Map", 1);
progress.SetProgress(.75f, "models");
progress.SetProgress(.3f, "textures");
Near(loadingSink.At("loading_progress", UiChannel.Progress), .75f);
var uv = LoadingPresenter.CoverUv(2048, 1024, true, 1440, 900);
Near(uv.U1, 1440f / 2048f);
Near(uv.V1, 900f / 1024f);
Check(UiLayout.Parse(MenuLayouts.Pause("PAL3", false, false, "off", true)).Elements.ContainsKey("scene"), "PAL3 pause");
Check(UiLayout.Parse(MenuLayouts.Story()).Elements.ContainsKey("story_7"), "PAL3 story page");
foreach (bool search in new[] { false, true })
{
    var mapped = UiLayout.Parse(MenuLayouts.StoryWithMaps(search));
    Check(mapped.Elements["story_maps"].Kind == UiKind.Button &&
          mapped.Elements["story_7"].Kind == UiKind.Button, "story navigation and eight rows");
    Check(mapped.Elements.ContainsKey("story_filter") == search, "optional story search");
    var ids = search ? new[] { "story_prev", "story_next", "story_maps", "story_filter", "story_close" }
                     : new[] { "story_prev", "story_next", "story_maps", "story_close" };
    for (int i = 1; i < ids.Length; i++)
    {
        var left = mapped.Elements[ids[i-1]].Slot;
        var right = mapped.Elements[ids[i]].Slot;
        Check(left.Position.X + left.Size.X <= right.Position.X && right.Size.X > 0, "story actions fit");
    }
}
Check(UiLayout.Parse(MenuLayouts.Pal3Saves(99)).Lists["save_slots"].Rows.Count == 8, "PAL3 save row pool");
var travel = UiLayout.Parse(MenuLayouts.Travel("Map", new[] { ("road", "Road") }, "back", "Back", ""));
Check(travel.Elements.ContainsKey("road") && travel.Elements["travel_slots"].Kind == UiKind.ScrollBox, "PAL3 travel");
Check(UiLayout.Parse(Read("Pal3/Pal3StartMenu.json")).Elements["scene_scan_spinner"].Kind == UiKind.Canvas, "PAL3 spinner anchor");
Check(UiLayout.Parse(Read("Pal3/Pal3Loading.json")).Elements["loading_progress"].Kind == UiKind.ProgressBar, "PAL3 loading bar");
Check(UiLayout.Parse(MenuLayouts.OriginalSaves(0, 1, new[] { "A" }, "")).Elements.ContainsKey("orig_0"), "PAL4 original save browser");
// Optional local asset checks use the installed data reader and never copy game files.
if (Environment.GetEnvironmentVariable("PAL4_DATA_PATH") is { Length: > 0 } pal4)
{
    using var archive = Pal4CpkArchive.Open(Path.Combine(pal4, "ui.cpk"));
    foreach (int width in new[] { 1920, 2400 })
    {
        foreach (var json in new[] { Pal4LoadingLayout.Build(archive, width,1080).Json,
                     Pal4StartMenuLayout.Build(archive,width,1080).Json, Pal4LoadMenuLayout.Build(archive,width,1080).Json,
                     Pal4WorldMapLayout.Build(archive,width,1080).Json })
            Check(UiLayout.Parse(json).Elements.Count > 0, "PAL4 dynamic layout");
    }
    Console.WriteLine("PAL4_DATA_PATH: title, loading, load menu and world map validated");
}
foreach (var variable in new[] { "PAL5_DATA", "PAL5Q_DATA" })
{
    if (Environment.GetEnvironmentVariable(variable) is not { Length: > 0 } folder) continue;
    var data = Pal5.Core.Game.Pal5GameData.Load(folder);
    GameMenuChecks.CheckPal5Menu(data, Check);
    var ui = StoryHudLayout.Build(data, 1920, 1, Console.WriteLine);
    Check(UiLayout.Parse(ui.Json).HasAnimation("AutoSave"), "story save animation");
    var textures = new List<(string Id, object Texture, float Alpha)>();
    var title = TitleLayout.Build(data, 1920, 1080, (_, _, _, _, _) => new object(),
        (_, _) => new object(), textures, Console.WriteLine);
    var layout = UiLayout.Parse(title.Json);
    Check(layout.Elements.ContainsKey("title_new") && layout.Elements.ContainsKey("title_quit"), "title");
    Check(layout.Elements.ContainsKey(data.Profile.ScriptedTitle ? "title_music" : "title_dlc"), "profile");
    var plan = ScreenEffectLayout.Build(data, 943, title.Scale, ScreenEffectKind.Title);
    Check(plan != null && plan.Images.Count > 0, "title animation");
    PalUiChecks.CheckTitle(plan!, Check);
    using var intro = new UiDocument(UiLayout.Parse(plan!.Json), new Recorder());
    Check(intro.Animations.Play("Enter"), "intro");
    intro.Animations.Tick(plan.Duration + .01);
    Check(!intro.Animations.IsActive("Enter"), "intro completes");
    // Use the same in-memory practice entry as Pal5BattleChecks. Never open the player's saves.
    using var story = new Pal5StoryController(data, new ReadOnlySaves()) { InteractiveBattles = true };
    story.Restore(data.StorySnapshots[0].Snapshot!);
    var menuController = new Pal5MenuController(story, false);
    Check(menuController.Dispatch("main", "battle_practice").Action == Pal5MenuAction.Practice, "practice menu");
    var model = story.Battle ?? throw new InvalidOperationException("No practice battle");
    var screen = new Recorder();
    using var page = new UiDocument(UiLayout.Parse(Read("Pal5/Pal5Battle.json")), screen);
    var session = new BattleHudPresenter(page, false, 370);
    var focus = new Vector2(190, 240);
    session.Draw(model, false, false, focus, null);
    Check(screen.Shown("focus") && screen.Shown("actions") && !screen.Shown("result"), "practice HUD");
    Near(screen.At("hp", UiChannel.Progress), (float)model.Hero.Health / model.Hero.MaxHealth);
    Near(screen.At("enemy_hp", UiChannel.Progress), (float)model.Target.Health / model.Target.MaxHealth);
    int idle = screen.Writes;
    session.Draw(model, false, false, focus, null);
    Check(screen.Writes == idle, "stationary HUD emits no changes");
    session.Draw(model, true, false, focus, null);
    Check(screen.Shown("result") && !screen.Shown("actions") && !screen.Shown("focus") &&
        screen.Values[("battle_leave", UiChannel.Text)].Text == "结束切磋", "practice pause");
    session.Draw(model, true, true, focus, null);
    Check(screen.Values[("battle_leave", UiChannel.Text)].Text == "结束战斗", "encounter pause");
    session.Draw(model, false, false, focus, new Vector2(440, 300));
    Near(screen.Values[("damage", UiChannel.Translation)].Data.Y, 370);
    page.Click("battle_skill");
    session.ShowFailure();
    Check(!screen.Shown("actions") && screen.Shown("result") && !screen.Shown("damage") && !screen.Shown("focus")
        && !page.TryConsumeClick(out _), "failure recovery");
    var feedback = new Pal5BattlePresentation();
    feedback.Reset(model);
    bool paused = false;
    Check(!feedback.HandleMenu(story, "battle_pause", ref paused) && paused, "shared battle pause");
    Check(!feedback.HandleMenu(story, "battle_resume", ref paused) && !paused, "shared battle resume");
    model.Tick(.05f, new BattleInput(Vector2.Zero, BattleAction.Attack));
    Check(feedback.ReadCues(model).Action == 504 && feedback.ReadCues(model) == (0, 0),
        "one attack sound per revision");
    Check(!feedback.HandleMenu(story, "battle_leave", ref paused) && story.Battle != null,
        "ignore leave while fighting");
    paused = true;
    Check(!feedback.HandleMenu(story, "battle_leave", ref paused) && story.CanControl,
        "practice returns to exploration");
    int effects = 0, mapNames = 0;
    for (int id = 1; id <= 4096; id++)
    {
        if (data.Flash.Group(id).Duration <= 0 || id is 943 or 944) continue;
        var effect = ScreenEffectLayout.Build(data, id, title.Scale, ScreenEffectKind.CameraSe);
        if (effect == null) continue;
        using var mounted = new UiDocument(UiLayout.Parse(effect.Json), new Recorder());
        Check(mounted.Animations.Play("Enter") && mounted.Animations.Finish("Enter"), $"{variable} effect {id}");
        effects++;
        if (mapNames == 0 && ScreenEffectLayout.Build(data, id, title.Scale, ScreenEffectKind.MapName) is { } map)
        {
            using var name = new UiDocument(UiLayout.Parse(map.Json), new Recorder());
            Check(!name.Layout.Elements.ContainsKey("skip") && name.Animations.Play("Enter") &&
                name.Animations.Finish("Enter"), $"{variable} passive map name {id}");
            mapNames++;
        }
    }
    Check(mapNames > 0, $"{variable} map name fallback must not hide all effects");
    Console.WriteLine($"{variable}: title and intro validated, layers={plan.Images.Count}, other effects={effects}");
}
// Help and clipboard must agree for the selected title and actual destination.
foreach (var english in new[] { false, true })
foreach (var platform in new[] { LauncherPlatform.Android, LauncherPlatform.IOS, LauncherPlatform.Desktop })
{
    using var host = new PalUiFramework.Null.NullUi();
    var template = File.ReadAllText(Path.Combine(root, "View/Unreal/Script/GameHost/Resources/GameLauncher.json"));
    var all = new[] { "pal3", "pal3a", "pal4", "pal5", "pal5q", "gujian3" };
    var catalogForHelp = LauncherLayout.BindGames(template, all, id => id, id => id);
    using var surface = host.Mount(InkLauncher.Compose(catalogForHelp));
    string copy = "";
    using var guide = new LauncherPresenter(surface.Document, json => host.Mount(json),
        text => copy = text, platform, "PalTest", "local.test", canImport: platform == LauncherPlatform.IOS,
        supportsGujianIOS: platform != LauncherPlatform.Desktop);
    guide.Refresh("gujian3", null, english);
    guide.OpenHelp();
    var sheet = host.Top!;
    string ReadHelp()
    {
        Check(sheet.Press("host_help_copy") && sheet.Text("host_help_text") == copy, "copy visible help");
        Check(copy.Contains("PAL3A") && copy.Contains("scene/SCN.CPK") && copy.Contains("gamedata") &&
            copy.Contains("scenedata.cpk") && copy.Contains("PAL5Q") && copy.Contains("Config/Data/MapInfo.ini"),
            "PAL folder checks");
        return copy;
    }
    var initial = ReadHelp();
    Check(initial.Contains(platform == LauncherPlatform.IOS ? "Documents/GUJIAN3/" : "/sdcard/Download/GUJIAN3/") &&
        initial.Contains("GUJIAN3/archive-keys.json") && initial.Contains("data/data000") &&
        initial.Contains("data/_index/303.idx") && initial.IndexOf("GUJIAN3", StringComparison.Ordinal) <
        initial.IndexOf("PAL3A", StringComparison.Ordinal), "current game first and Gujian data checks");
    if (platform == LauncherPlatform.IOS)
        Check(initial.Contains("HouseArrest") && initial.Contains("local.test") && !initial.Contains("/sdcard/") &&
            initial.Contains(english ? "Import App Data" : "导入 App 内数据"), "iOS target and import action");
    else
        Check(initial.Contains("/sdcard/Download/") && initial.Contains("adb devices") &&
            !initial.Contains("HouseArrest"), "Android destination");
    if (platform == LauncherPlatform.Desktop)
    {
        sheet.ScrollScrollBoxBy("host_help_scroll", 80);
        Check(sheet.Press("host_help_switch") && sheet.ScrollOffset("host_help_scroll")==0, "target resets scroll");
        var alternate = ReadHelp();
        Check(!alternate.Contains("GUJIAN3") && !alternate.Contains("adb devices") &&
            alternate.Contains("HouseArrest") && !alternate.Contains(english ? "Import App Data" : "导入 App 内数据"),
            "do not offer unsupported iOS import or game");
    }
}

// PalUI integration: advance a real six-entry catalog, without an engine or wall clock.
{
    using var host = new PalUiFramework.Null.NullUi();
    var games = new[] { "pal3", "pal3a", "pal4", "pal5", "pal5q", "gujian3" };
    string template = File.ReadAllText(Path.Combine(root, "View/Unreal/Script/GameHost/Resources/GameLauncher.json"));
    using var surface = host.Mount(InkLauncher.Compose(LauncherLayout.BindGames(template, games,
        id => id, id => id == "gujian3" ? "古剑奇谭三" : id)));
    using var inkPresenter = new LauncherPresenter(surface.Document, json => host.Mount(json),
        _ => {}, LauncherPlatform.Desktop, "Demo", "Test", seed: 37);
    var sky = inkPresenter.Sky!;
    var live = new HashSet<object>();
    int uploads = 0, maximum = 0;
    object Create(byte[] bytes)
    {
        var handle = new object();
        live.Add(handle);
        maximum = Math.Max(maximum,live.Count);
        return handle;
    }
    using (var backdrop = new InkBackdrop<object>(inkPresenter, (_,_) => {}, Create, Create,
        (_,bytes) => uploads++, item => Check(live.Remove(item), "release each landscape handle once")))
    {
        const string last = "host_game:gujian3";
        inkPresenter.Refresh("gujian3", null, false);
        var ink = surface.Palettes[last].Color;
        Check(!surface.Document.Layout.Elements.ContainsKey("host_title") &&
            !surface.Document.Layout.Elements.ContainsKey("host_count") &&
            surface.Text(last) == "「古剑奇谭三」" && surface.Text("host_error") == "", "compact ink launcher");
        inkPresenter.Refresh("pal4", null, false);
        Check(surface.Text(last) == "古剑奇谭三" && surface.Palettes[last].Color != ink, "restore unselected ink");
        inkPresenter.Refresh("gujian3", null, false);
        var original = sky.Current;
        inkPresenter.HandleSharedAction("host_season");
        for (int i=0;i<25;i++) backdrop.Tick(.1f);
        Check(Math.Abs(sky.Blend-.5f)<.01f && live.Count==3, "season midpoint");
        inkPresenter.OpenHelp();
        var paused=sky.Time;
        int before=uploads;
        backdrop.Tick(.1f);
        Check(sky.Time==paused && uploads==before, "pause beneath install help");
        inkPresenter.CloseHelp();
        for (int i=0;i<27;i++) backdrop.Tick(.1f);
        Check(sky.Current != original && sky.Blend==0 && live.Count==2, "old season released");
        bool night=inkPresenter.IsNight;
        inkPresenter.HandleSharedAction("host_theme");
        inkPresenter.HandleSharedAction("host_weather");
        for (int i=0;i<21;i++) backdrop.Tick(.1f);
        Check(sky.Wetness is >.4f and <.6f, "weather interpolation");
        for (int i=0;i<10;i++) backdrop.Tick(.1f);
        Check(inkPresenter.IsNight!=night && surface.Palettes[last].Color!=ink, "selection follows daylight");
        Check(maximum==3, "bounded landscape textures");
    }
    Check(live.Count==0, "release launcher textures");
    var cycle = new QuyuanSky(42);
    var seasons = new HashSet<Season>();
    bool daylight=false, dark=false, rain=false, sun=false, smooth=true;
    for (int i=0;i<3600;i++)
    {
        float prior = cycle.Night;
        cycle.Advance(.1f);
        seasons.Add(cycle.Current);
        daylight |= cycle.Night==0;
        dark |= cycle.Night==1;
        rain |= cycle.Wetness==1;
        sun |= cycle.Wetness==0;
        smooth &= Math.Abs(cycle.Night-prior)<.03f;
    }
    Check(seasons.Count==4 && daylight && dark && rain && sun && smooth, "automatic seasons, weather and daylight");
}
foreach (string path in new[] { "Unreal/Script/GameHost/Resources" })
{
    string json = File.ReadAllText(Path.Combine(root, "View", path, "GameLauncher.json"));
    var bound = LauncherLayout.BindGames(json, new[] { "pal3", "pal3a", "pal4", "pal5", "pal5q" }, id => id, id => id);
    var layout = UiLayout.Parse(bound);
    foreach (var (width, height) in new[] { (640,360), (1280,720), (1920,1080), (2560,1080) })
    {
        using var host = new PalUiFramework.Null.NullUi();
        host.Viewport = new System.Numerics.Vector2(width, height);
        using var surface = host.Mount(InkLauncher.Compose(bound));
        string clipboard = "";
        using var launcher = new LauncherPresenter(surface.Document, source => host.Mount(source),
            text => clipboard = text, LauncherPlatform.Desktop, "Demo", "Test");
        launcher.Refresh("pal4", null, true);
        Check(surface.Text("host_game:pal4").StartsWith("> ") && surface.Text("host_start") == "Start Game",
            "launcher selection and language");
        launcher.OpenHelp();
        var modal = host.Top!;
        var scroll = modal.Document.Layout.Elements["host_help_scroll"].Slot;
        Check(scroll.Size.X > width * .4f && scroll.Size.Y > height * .4f &&
            scroll.Position.Y + scroll.Size.Y < modal.Document.Layout.Elements["host_help_copy"].Slot.Position.Y,
            "help content fits above actions");
        Check(!surface.Press("host_start") && modal.Press("host_help_copy") && clipboard.Contains("/sdcard/Download"),
            "modal blocks game launch and copies Android steps");
        Check(modal.Press("host_help_switch") && modal.Press("host_help_copy") && clipboard.Contains("HouseArrest"),
            "switch help target");
        modal.ScrollScrollBoxBy("host_help_scroll", 80);
        int textWrites = modal.Writes;
        host.Viewport = new Vector2(900,540);
        host.Viewport = new Vector2(800,450);
        Check(host.FlushLayout() > 0 && host.FlushLayout() == 0 && modal.Writes == textWrites &&
            modal.ScrollOffset("host_help_scroll") == 80 && modal.Text("host_help_text") == clipboard &&
            modal.Document.TryGetPlacement("host_help_scroll", out var body) &&
            modal.Document.TryGetPlacement("host_help_copy", out var copy) &&
            body.Position.Y + body.Size.Y < copy.Position.Y && copy.Position.Y + copy.Size.Y <= 450 &&
            surface.Document.TryGetPlacement("host_start", out var start) && start.Position.X + start.Size.X <= 800 &&
            !surface.Press("host_start"), "reflow both pages without losing scroll, text or modal input");
        Check(modal.Press("host_help_close") && !modal.IsValid && host.Count == 1 &&
            surface.Text("host_game:pal4").StartsWith("> "), "closing help retains selection");
    }
    Check(layout.Elements.ContainsKey("host_start") && layout.Elements["host_game:pal4"].Kind == UiKind.Button, path);
}
foreach (var size in new[] { (640, 360), (1920, 1080), (2400, 1080) })
{
    var save = UiLayout.Parse(SharedLayouts.BuildSaveMenu(size.Item1, size.Item2, 20));
    Check(save.Lists["save_slots"].Rows.Count == 8 && !save.Elements.ContainsKey("slot_20"), "dynamic save list");
    var pause = SharedLayouts.TranslateCegui(Read("Shared/GameMenu.xml"), Read("Shared/GameMenuTheme.json"), size.Item1, size.Item2);
    Check(UiLayout.Parse(SharedLayouts.FitPause(pause, size.Item1, size.Item2)).Elements.Count > 0, "pause");
    Check(UiLayout.Parse(SharedLayouts.TranslateCegui(Read("Pal4/Pal4TitleMenu.xml"), Read("Pal4/Pal4TitleTheme.json"), size.Item1, size.Item2)).Elements.Count > 0, "PAL4 title");
    Check(UiLayout.Parse(Pal3ChoiceLayout.Build(new[] { "A", "B" }, 0, 2, true)).Elements.Count >= 2, "PAL3 choices");
    Check(UiLayout.Parse(Pal5ChoiceLayout.Build("请选择", new[] { "A", "B" }, size.Item1, size.Item2)).Elements.Count >= 2, "PAL5 choices");
}

var backend = new Recorder();
using var dialog = new UiDocument(UiLayout.Parse(Read("Shared/Dialog.json")), backend);
var speaker = new DialogPresenter(dialog);
speaker.Show("你好", "名字", false, true, false, true);
Near(backend.At("lines", UiChannel.Translation), 320);
Check(backend.Shown("portrait_left") && backend.Shown("body_scroll"), "left portrait, separate speaker");
int writes = backend.Writes;
speaker.Show("你好", "名字", false, true, false, true);
Check(backend.Writes == writes, "no redundant changes");
speaker.Show("下一句", null, true, false, false, false);
Near(backend.At("lines", UiChannel.Translation), 0);
Check(!backend.Shown("speaker") && !backend.Shown("portrait_left") && backend.Shown("inline_wide_scroll") && !backend.Shown("dialog_advance_area"), "no stale dialog");
dialog.Queue("speaker", UiChannel.Text, new UiValue("obsolete"));
dialog.Queue("speaker", UiChannel.Text, new UiValue("last"));
writes = backend.Writes;
Check(dialog.FlushChanges() && backend.Writes == writes + 1 && backend.Values[("speaker", UiChannel.Text)].Text == "last", "coalesced writes");
backend.Fail = true;
Check(!dialog.SetText("speaker", "retry"), "failure propagated");
backend.Fail = false;
Check(dialog.SetText("speaker", "retry") && backend.Values[("speaker", UiChannel.Text)].Text == "retry", "failed writes not cached");

var battle = UiLayout.Parse(Read("Pal5/Pal5Battle.json"));
using var hud = new UiDocument(battle, new Recorder());
Check(battle.Elements.Count == 27 && battle.ClickQueueSize == 16, "battle layout");
var presenter = new BattleHudPresenter(hud, true, 370);
hud.Click("battle_attack");
hud.Click("battle_skill");
Check(presenter.Poll(default, out _) == BattleAction.Skill, "battle arbitration");
hud.Click("battle_dodge");
hud.Click("battle_pause");
Check(presenter.Poll(default, out var menu) == BattleAction.None && menu == "battle_pause", "menu takes precedence");
Check(presenter.Poll(default, out menu) == BattleAction.None && menu == null, "no stale attack");
for (int i = 0; i < 17; i++) hud.Click(i.ToString());
Check(hud.TryConsumeClick(out var first) && first == "1", "bounded FIFO");

// Mirrors the native PalUnreal.Widget.JsonAnimation regression in RuntimeWidgetLayout.
var clipLayout = UiLayout.Parse("""
{"root":{"type":"progressbar","id":"bar","size":[100,40],"position":[5,-10],"anchor":"center"},
 "animations":{
  "enter":{"duration":2,"tracks":[
   {"target":"bar","property":"RenderOpacity","keys":[[0,0],[2,1]]},
   {"target":"bar","property":"RenderTransform.Scale","keys":[[0,[2,2]],[2,[1,1]]]},
   {"target":"bar","property":"RenderTransform.Translation","ease":"OutCubic","keys":[[0,[0,80]],[2,[0,0]]]},
   {"target":"bar","property":"Visibility","keys":[[0,"Hidden"],[1,"SelfHitTestInvisible"]]},
   {"target":"bar","property":"Percent","keys":[[0,0],[2,1]]},
   {"target":"bar","property":"FillColorAndOpacity","keys":[[0,[1,0,0,1]],[2,[0,1,0,1]]]}]},
  "cover":{"duration":1,"tracks":[{"target":"bar","property":"RenderOpacity","keys":[[0,1],[1,0]]}]},
  "bad":{"duration":1,"tracks":[{"target":"bar","property":"Percent","keys":[[0,0]]},{"target":"bar","property":"Material.Missing","keys":[[0,0]]}]}
 }}
""");
Check(clipLayout.Root.Slot.TopLeft(new Vector2(800, 600)) == new Vector2(355,270), "anchor");
var sink = new Recorder();
using var view = new UiDocument(clipLayout, sink);
view.SetProgress("bar", .25f);
var player = view.Animations;
int finished = 0;
player.Finished += _ => finished++;
Check(player.Play("enter") && player.Pause("enter") && player.IsActive("enter") && !player.IsPlaying("enter"), "paused");
Check(player.Seek("enter", 1), "seek");
Near(sink.At("bar", UiChannel.Progress), .5f);
Near(sink.At("bar", UiChannel.Scale), 1.5f);
Near(sink.Values[("bar", UiChannel.Translation)].Data.Y, 10);
Check(sink.Values[("bar", UiChannel.Visible)].Text == "SelfHitTestInvisible", "discrete");
Check(sink.Values[("bar", UiChannel.Fill)].Data == new Vector4(.5f,.5f,0,1), "color");
Check(!player.Play("bad") && player.Resume("enter"), "failure preserved prior ownership");
Check(player.Play("cover") && player.Seek("cover", .2f) && player.Stop("enter", true), "ownership");
Near(sink.At("bar", UiChannel.Opacity), .8f);
Near(sink.At("bar", UiChannel.Progress), .25f);
Check(player.Finish("cover") && finished == 1, "finish notification");
Check(player.Seek("enter", .5f) && !player.IsPlaying("enter"), "preview");
player.Tick(.5);
Near(sink.At("bar", UiChannel.Progress), .25f);
player.Resume("enter");
player.Tick(3);
Check(finished == 2 && !player.IsActive("enter"), "completed");
player.Play("enter", true, 2);
player.Tick(2.25);
Near(sink.At("bar", UiChannel.Progress), .25f);
Check(!player.Seek("enter", float.NaN) && !player.Play("enter", false, -2), "invalid playback");
player.Stop("enter");
player.Finished += _ => view.Dispose();
player.Play("enter");
player.Tick(3);
Check(!player.Play("enter") && !view.SetText("bar","stale"), "reentrant dispose");
Reject("""{"root":{"type":"canvas","children":[{"id":"x"},{"id":"x"}]}}""");
Reject("""{"root":{"id":"bad","size":["wide",120]}}""");
Reject("""{"root":{},"animations":{"broken":{"duration":1}}}""");
Reject("""{"styles":[],"root":{"type":"canvas"}}""");
Reject("""{"styles":{},"root":{"type":"button","style":"unknown"}}""");
Reject("""{"root":{"id":"a"},"animations":{"bad":{"duration":1,"tracks":[{"target":"a","property":"RenderOpacity","keys":[[1,1],[0,0]]}]}}}""");
Console.WriteLine($"PASS {assertions} checks, {count} shared layouts, {kinds.Count} kinds");

sealed class ReadOnlySaves : IPal5SaveFiles
{
    public bool Exists(string name) => false;
    public string Read(string name) => throw new InvalidOperationException("Unexpected save file read");
    public void WriteAtomic(string name, string text) => throw new InvalidOperationException("Unexpected save file write");
}

sealed class Recorder : IUiBackend
{
    public readonly Dictionary<(string, string), UiValue> Values = new();
    public bool Fail;
    public int Writes;
    public bool Shown(string id) => Values[(id, UiChannel.Visible)].IsShown;
    public float At(string id, string property) => Values[(id, property)].Data.X;
    public bool Apply(string id, string property, UiValue value)
    {
        if (Fail) return false;
        Writes++;
        Values[(id, property)] = value;
        return true;
    }
    public bool TryRead(string id, string property, out UiValue value)
    {
        Values.TryGetValue((id, property), out value);
        return property != "Material.Missing";
    }
}
