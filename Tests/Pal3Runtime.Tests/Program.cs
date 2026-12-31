using Pal3.Game.Script;
using Pal3.Core.DataReader.Sce;
using System.Text;
using Pal3.Core.Algorithm.PathFinding;
using Pal3.Core.DataReader;
using Pal3.Core.DataReader.Nav;
using Pal3.Game.Scene;
using Pal3.Runtime.Navigation;
using Pal3.Core;
using Pal3.Core.Command;
using Pal3.Core.Command.SceCommands;
using Pal3.Core.Contract.Enums;
using Pal3.Core.DataReader.Gdb;
using Pal3.Core.DataReader.Scn;
using Pal3.Core.DataReader.Txt;
using Pal3.Game.Command;
using Pal3.Game.Command.Extensions;
using Pal3.Runtime;

static void Check(bool ok, string name)
{
    if (!ok) throw new InvalidOperationException(name);
}

LightmapTest.Run(Check);
PolicyTests.Run(Check);

// This obstacle has two equal-cost routes. Keep the original FIFO tie break.
var path = LazyThetaStarPathFinder.FindPath((0, 5), (10, 5), (11, 11),
    p => p.x == 5 && Math.Abs(p.y - 5) <= 2,
    (a, b) => Math.Abs(a.x - b.x) + Math.Abs(a.y - b.y));
Check(path.SequenceEqual([(0, 5), (5, 2), (10, 5)]), "equal-cost route order");

var layer = new NavLayer
{
    Width = 6, Height = 4, GameBoxMinWorldPosition = new(-24, 0, 72),
    Tiles = Enumerable.Repeat(new NavTile { DistanceToNearestObstacle = 2, GameBoxYPosition = 40 }, 24).ToArray(),
    Portals = []
};
var map = new Tilemap(new NavFile([layer], []));
var tile = new TileCoord(3, 2);
var position = map.GetWorldPosition(tile, 0);
Check(position == new System.Numerics.Vector3(-0.9f, 2, 5.1f) && map.GetTilePosition(position, 0) == tile,
    "Y-up world and tile coordinates");
Check(map.FindPathToTilePositionThreadSafe(new TileCoord(1, 1), tile, 0, []).Last() == tile, "walkable path");
Check(map.FindPathToTilePositionThreadSafe(new TileCoord(-1, 1), tile, 0, []).Length == 0, "invalid path");

Check(!map.TryGetTile(new System.Numerics.Vector3(1.21f, 0, 3.7f), 0, out _), "outside lower X");
Check(!map.TryGetTile(new System.Numerics.Vector3(1, 0, 3.59f), 0, out _), "outside lower Z");
Check(!map.TryGetTile(tile, -1, out _) && !map.TryGetTile(position, 1, out _) &&
      !map.TryGetAdjacentWalkableTile(tile, 1, out _), "invalid layers");
Check(!map.TryGetTile(new System.Numerics.Vector3(float.NaN), 0, out _), "non-finite position");

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
foreach (var encoding in new[] { 936, 950 })
{
    var nameBytes = Encoding.GetEncoding(encoding).GetBytes("行走");
    using var reader = new GameBoxReader([0xC3, 0xA9, .. nameBytes, 0, 1, 42]);
    Check(reader.ReadChars(2).Length == 2 && reader.Position == 2 &&
        reader.ReadString(nameBytes.Length + 2, encoding) == "行走" && reader.ReadByte() == 42,
        $"fixed byte widths and zero padding ({encoding})");

    var ini = Encoding.GetEncoding(encoding).GetBytes(";#MV3#\r\n[action_1]\n name = 行走 \nfile=a=b.mv3\n; ignored");
    var model = new Pal3.Core.DataReader.Ini.Mv3ConfigFileReader().Read(ini, encoding);
    Check(model.ActorActions.Single().ActionName == "行走" && model.ActorActions.Single().ActionFileName == "a=b.mv3",
        $"INI encoding and equals {encoding}");
}
var empty = new SceFile([], [], 936);
var original = new Pal3Session(Pal3Profile.Original);
var sideStory = new Pal3Session(Pal3Profile.SideStory);
var definitions = new TaskDefinitionFile([
    new() { Id = "071", Description = "first", Type = "0" },
    new() { Id = "072", Description = "second", Type = "0" },
    new() { Id = "073", Description = "third", Type = "0" },
    new() { Id = "074", Description = "fourth", Type = "0" }
]);
var items = new Dictionary<int, GameItemInfo> { [42] = new() { Name = "test", Type = ItemType.Plot } };
var other = sideStory.StartStory(new Host(), empty, empty, items, definitions);
foreach (var session in new[] {original, sideStory})
{
    bool side = session.Profile.IsPal3A;
    Check(session.Stories.Labels.Length == (side ? 30 : 31), "checkpoint count");
    foreach (var name in session.Stories.Labels)
        Check(session.Commands.Parse(session.Stories[name]).OfType<SceneLoadCommand>().Any(), name);
    Check(session.Stories.MazeKeys.Count() == (side ? 115 : 79), "maze route count");
    foreach (var key in session.Stories.MazeKeys)
        Check(session.Stories.ParseMazeRoute(key, session.Commands).Length >= 2, key);
    if (side)
    {
        Check(other.Team.GetActorsInTeam().Count == 0 && other.Inventory.GetTotalMoney() == 0, "isolated editions");
        other.Dispose();
    }
    var dispatch = new CommandDispatcher<ICommand>(session.Executors);
    var host = new Host();
    using (var rules = session.StartStory(host, empty, empty, items, side ? definitions : null))
    {
        var scene = new ScnSceneInfo { CityName = "town", SceneName = "hall" };
        PolicyTests.Mechanisms(Check, rules, scene, side);
        var gate = new ScnObjectInfo { Id = 3, Type = SceneObjectType.Door, Parameters = [0, 1, 1, 0, 0, 0] };
        Check(rules.TryEnterTrigger(scene, ref gate) == !side, "only the side story locks this door");
        if (side)
        {
            Check(rules.DoorBehavior(gate) == DoorAction.Unlock, "locked door");
            rules.ToggleSwitch(scene, ref gate);
            Check(rules.DoorBehavior(gate) == DoorAction.AlreadyOpen &&
                  rules.SceneState.TryGetSceneObjectStateOverride("town", "hall", 3, out var state) &&
                  state.SwitchState == 1, "unlocked door persists");
        }
        var chest = new ScnObjectInfo { Id = 4, Type = SceneObjectType.Chest, Times = 1,
            Parameters = [42, 0, 0, 0, 0, 25] };
        Check(rules.TryConsumeUse(scene, ref chest) && !rules.TryConsumeUse(scene, ref chest),
            "single-use chest cannot repeat");
        rules.GrantObjectContents(chest);
        Check(rules.Inventory.HaveItem(42) && rules.Inventory.GetTotalMoney() == (side ? 25 : 0),
            "chest money follows edition");
        rules.GrantObjectContents(new ScnObjectInfo { Type = SceneObjectType.Collectable,
            Parameters = [0, 1, 20, 0, 0, 0] });
        Check(rules.Inventory.GetTotalMoney() == (side ? 45 : 20), "collectable money fallback");
    }
    host = new Host();
    using (var game = session.StartStory(host, empty, empty, items, side ? definitions : null))
    {
        void Send(ICommand cmd) => game.Execute(cmd);
        bool rejected = false;
        try { session.StartStory(host, empty, empty, items, side ? definitions : null); }
        catch (InvalidOperationException) { rejected = true; }
        Check(rejected && session.Story == game, "one story per session");
        Check(!game.Inventory.HaveItem(42), "default plot items come from inventory");
        Send(new InventoryAddItemCommand(42, 2));
        Send(new InventoryAddMoneyCommand(137));
        Send(new ScriptVarSetMoneyCommand(13));
        Check(game.Variables.Get(13) == 137 && host.Messages.Count == 2, "money and notifications");
        Send(new TeamAddOrRemoveActorCommand(0, 1));
        Send(new TeamAddOrRemoveActorCommand(1, 1));
        Send(new TeamAddOrRemoveActorCommand(5, 1));
        Check(game.Team.Formation(0).Single().Angle == (side ? -40 : 40), "party and flying companion");
        Send(new ActorEnablePlayerControlCommand(1));
        Send(new PlayerEnableInputCommand(1));
        Check(game.Player.GetPlayerActorId() == 1 && game.Player.IsPlayerInputEnabled(), "player handover");
        Send(new FavorAddCommand(1, 4));
        Send(new ScriptVarSetActorFavorCommand(14, 1));
        Check(game.Variables.Get(14) == 24, "favor baseline");
        Send(new ScenePreLoadingNotification(new ScnSceneInfo { CityName = "Q01" }));
        Send(new SceneSaveGlobalObjectSwitchStateCommand("q01", "a", 35, 1));
        Check(game.Player.GetPlayerActorId() == 0, "non-maze scene restores leader");
        Send(new ScriptVarSetMazeSwitchStatusCommand("A", 35, 15));
        Check(game.Variables.Get(15) == 1, "maze switch");
        Send(new WorldMapEnableRegionCommand(0, 2));
        if (side)
        {
            Send(new TaskOpenCommand("071"));
            Send(new TaskOpenCommand("072"));
            Send(new TaskOpenCommand("no-description"));
            Check(game.Tasks!.CurrentMainTaskDescription == "second", "HUD text");
            Send(new TaskOpenCommand("073"));
            Send(new TaskCompleteCommand("072"));
            Send(new TaskOpenCommand("074"));
        }
        Check(game.Dialogue.AutoAdvance, "automatic dialogue enabled by default");
        Send(new DialogueRenderTextCommand("silent"));
        game.Update(.2f);
        game.Update(2.99f);
        Check(game.Dialogue.Text == "silent", "silent dialogue stays for three seconds");
        game.Update(.02f);
        game.Update(.2f);
        Check(game.Dialogue.Text == "", "silent dialogue advances");
        game.Dialogue.AutoAdvance = false;
        Send(new DialogueRenderTextCommand("test\\ntext"));
        game.Update(.2f);
        game.Update(4f);
        Check(game.Dialogue.Text == "test\ntext", "manual dialogue waits");
        session.Input.RequestContinue();
        game.Update(.1f);
        game.Update(.2f);
        game.Dialogue.AutoAdvance = true;
        Send(new DialogueAddSelectionsCommand(["1. yes", "2. no"]));
        game.Update(4f);
        Check(game.Dialogue.ChoicePrompt == "test\ntext" && !game.Dialogue.TryChoose(2) &&
              game.Dialogue.TryChoose(1), "choice bounds");
        Send(new ScriptVarSetDialogueSelectionResultCommand(16));
        Check(game.Variables.Get(16) == 1, "choice response");
        var snapshot = game.SaveWorldCommands().Concat(game.Tasks?.SaveCommands() ?? [])
            .Select(session.Commands.Format).ToArray();
        Send(new ResetGameStateCommand());
        Check(!game.Player.IsPlayerInputEnabled() && !game.Inventory.HaveItem(42) && game.Variables.Get(15) == 0 && !game.HasWorldMapRegions &&
            game.Team.GetActorsInTeam().Count == 0 && game.Favor.GetFavorByActor(1) == 20, "reset");
        var favorIds = game.Favor.GetAllActorFavorInfo().Keys.ToArray();
        foreach (int id in favorIds) Send(new FavorAddCommand(id, 5));
        Send(new ResetGameStateCommand());
        Check(favorIds.Length == (side ? 2 : 4) && favorIds.All(id => game.Favor.GetFavorByActor(id) == 20) &&
            game.Favor.GetAllActorFavorInfo().Keys.SequenceEqual(favorIds), "repeated favor reset preserves all actors");
        foreach (var cmd in session.Commands.Parse(string.Join('\n', snapshot))) Send(cmd);
        Check(game.Inventory.HaveItem(42) && game.Team.GetActorsInTeam().Count == 2 && game.CanTravelTo(0) &&
              game.SceneState.TryGetSceneObjectStateOverride("Q01", "A", 35, out var obj) && obj.SwitchState == 1,
              "restore");
        if (side) Check(game.Tasks!.CurrentMainTaskDescription == "fourth", "main task after replay");
        Check(game.SaveWorldCommands().Concat(game.Tasks?.SaveCommands() ?? [])
            .Select(session.Commands.Format).SequenceEqual(snapshot), "command round-trip");
    }
    Check(!dispatch.TryDispatchAndExecute(new InventoryAddMoneyCommand(1)), "unsubscribe");
}
// An actual two-instruction SCE script: SceneLoad q01 b, then set variable 15.
using var bytes = new MemoryStream();
using var writer = new BinaryWriter(bytes);
writer.Write((ushort)63); writer.Write((ushort)0);
foreach (string arg in new[] { "b", "q01" })
{
    writer.Write((ushort)arg.Length);
    writer.Write(Encoding.ASCII.GetBytes(arg));
}
writer.Write((ushort)13); writer.Write((ushort)1); writer.Write(777); writer.Write((ushort)15);
var scriptFile = new SceFile([], [new() { Id = 7, Description = "test", ScriptData = bytes.ToArray(), UserVariables = [] }], 936);
foreach (string mode in new[] { "sync", "async", "refuse", "failure", "reset", "dispose" })
{
    var host = new Host { Mode = mode };
    using var game = original.StartStory(host, scriptFile, empty, items);
    Check(game.Scripts.AddScript(7), "schedule");
    game.Update(.016f);
    if (mode == "async")
    {
        game.Update(.016f);
        Check(game.Variables.Get(15) == 0, "must not run ahead of scene load");
        await System.Threading.Tasks.Task.Run(host.Ready!);
        host.Abort!(new Exception("duplicate"));
    }
    if (mode is "reset" or "dispose")
    {
        if (mode == "dispose") game.Dispose();
        else game.Execute(new ResetGameStateCommand());
        var oldAbort = host.Abort!;
        oldAbort(new Exception("stale"));
        Check(host.Errors.Count == 0 && game.Scripts.GetNumberOfRunningScripts() == 0, mode);
        if (mode == "dispose") continue;
        host.Mode = "async";
        host.Loading = false;
        game.Scripts.AddScript(7);
        game.Update(.016f);
        oldAbort(new Exception("late after restart"));
        Check(host.Errors.Count == 0 && game.Scripts.IsScriptScheduled(7), "stale callback ignored");
        host.Ready!();
    }
    for (int i = 0; i < 5; i++) game.Update(.016f);
    Check(game.Scripts.GetNumberOfRunningScripts() == 0 && game.Variables.Get(15) == (mode == "failure" ? 0 : 777)
        && host.Errors.Count == (mode == "failure" ? 1 : 0), mode);
}
var restoreHost = new Host { Mode = "failure" };
using (var restore = original.StartStory(restoreHost, empty, empty, items))
{
    Exception? failure = null;
    restore.Restore("ResetGameState\nSceneLoad q01 b\nPlayerEnableInput 1",
        _ => { }, _ => throw new Exception("placement before load"), error => failure = error);
    restore.Update(.1f);
    Check(failure?.Message == "load failed" && !restore.IsRestoring && !restore.CanControl, "failed restore unlocks");
}
Console.WriteLine("PASS PAL3/PAL3A story, navigation, scene completion, reset, saves and isolation");

if (args is ["--pal3", var root]) new RaftTest().Run(root);
else if (args is ["--pal3a", var sideRoot]) SwitchTest.Run(sideRoot);
else if (args.Length > 0) throw new ArgumentException("Use --pal3 or --pal3a followed by the game root.");

sealed class Host : IPal3ScriptHost
{
    public string Mode = "";
    public bool Loading;
    public Action? Ready;
    public Action<Exception>? Abort;
    public List<string> Errors { get; } = [];
    public List<ICommand> Messages { get; } = [];
    public bool IsSceneLoading => Loading;
    public void OnUnhandledCommand(ICommand command)
    {
        if (command is SceneLoadCommand) Loading = true;
        Messages.Add(command);
    }
    public bool TryWaitForSceneLoad(Action ready, Action<Exception> failed)
    {
        Ready = () => { Loading = false; ready(); };
        Abort = error => { Loading = false; failed(error); };
        if (Mode == "refuse") { Loading = false; return false; }
        if (Mode == "sync") Ready();
        if (Mode == "failure") Abort(new Exception("load failed"));
        return true;
    }
    public void ReportScriptError(string message) => Errors.Add(message);
}
