using Pal3.Core;
using Pal3.Core.Command;
using Pal3.Core.Command.SceCommands;
using Pal3.Core.Contract.Constants;
using Pal3.Core.Contract.Enums;
using Pal3.Core.DataReader.Cpk;
using Pal3.Core.DataReader.Nav;
using Pal3.Core.DataReader.Sce;
using Pal3.Core.DataReader.Scn;
using Pal3.Core.FileSystem;
using Pal3.Game.Command.Extensions;
using Pal3.Game.Scene;
using Pal3.Game.Script;
using Pal3.Runtime;
using Pal3.Runtime.Navigation;

// Optional integration test using a local PAL3 installation. No UE, rendering, audio or input simulation.
sealed class RaftTest : IPal3ScriptHost
{
    private readonly Pal3Session _session = new(Pal3Profile.Original);
    private Pal3StoryController Story => _session.Story!;
    private CpkFileSystem _files = null!;
    private ScnFile _scene = null!;
    private Tilemap _map = null!;
    private TileCoord _tile;
    private int _layer;
    private double _clock;
    private bool _deniedEntry;
    private readonly Dictionary<int, SceneTrigger> _triggers = [];
    private readonly HashSet<int> _active = [];

    public bool IsSceneLoading { get; private set; }
    public void ReportScriptError(string message) => throw new InvalidDataException(message);
    public bool TryWaitForSceneLoad(Action ready, Action<Exception> failed)
    {
        IsSceneLoading = false;
        ready();
        return true;
    }

    private T Read<T>(string path) => _session.Readers.Get<T>().Read(_files.ReadAllBytes(path), 936);

    public void Run(string root)
    {
        var crc = new Crc32Hash();
        crc.Init();
        _files = new(root, crc, 936);
        _files.Mount(FileConstants.BaseDataCpkFileRelativePath, 936);
        _files.Mount(FileConstants.GetSceneCpkFileRelativePath("q01.cpk"), 936);
        using var story = _session.StartStory(this, Read<SceFile>(FileConstants.SystemSceFileVirtualPath),
            Read<SceFile>(FileConstants.WorldMapSceFileVirtualPath), new Dictionary<int, Pal3.Core.DataReader.Gdb.GameItemInfo>());
        story.StartCheckpoint(_session.Stories.Labels[0]);
        WaitForControl("b");
        // SCN door 13 starts 194, which calls the refusal path 185.
        var door = _scene.ObjectInfos.Single(o => o.Type == SceneObjectType.Door && o.ScriptId == 194);
        if (!_active.Contains(door.Id)) throw new Exception("Inactive entrance");
        var rect = door.TileMapTriggerRect;
        var gate = new SceneTrigger(rect, door.LayerIndex, SceneTrigger.EnabledAt(door, _clock));
        if (gate.Visit(new(rect.Left, rect.Top), door.LayerIndex, false, _clock + 1.1) != Crossing.Enter ||
            !story.TryEnterTrigger(_scene.SceneInfo, ref door)) throw new Exception("Door entry");
        story.RunObjectScript(door);
        Pump(() => story.Dialogue.Text.Length > 0);
        if (!story.Dialogue.Text.Contains("竹林")) throw new Exception("Missing Jing Tian refusal");
        _session.Input.RequestContinue();
        WaitForControl("b");
        if (!_deniedEntry) throw new Exception("Did not execute refusal path 185");
        if (story.TryMoveTo(_map, _layer, new(75, 346), true)) throw new Exception("Blocked tile accepted");
        Cross(new(81, 357), 287, 1, "b");
        Cross(new(81, 357), 287, 0, "x");
        var savedTile = _tile;
        var point = _map.GetWorldPosition(_tile, _layer);
        if (!story.CanSave) throw new Exception("No control after crossing");
        var snapshot = story.CaptureSave(point, _layer);
        string save = string.Join('\n', snapshot.Select(_session.Commands.Format));
        Cross(new(206, 5), 288, 0, "b");
        bool restored = false;
        story.Restore(save, _ => { }, pos => _tile = _map.GetTilePosition(new(pos.XPosition, 0, pos.ZPosition), _layer),
            error => { if (error != null) throw error; restored = true; });
        WaitForControl("x");
        if (!restored || savedTile != _tile) throw new Exception("Raft save replay");
        Console.WriteLine("PASS PAL3 original CPK raft decline, crossing, return and restore");
    }

    private void WaitForControl(string expected)
    {
        Pump(() => Story.CanControl && Story.Scripts.GetNumberOfRunningScripts() == 0);
        if (!_scene.SceneInfo.Is("q01", expected)) throw new Exception($"Unexpected scene {_scene.SceneInfo}");
    }

    private void Pump(Func<bool> done)
    {
        for (int n = 0; n < 3600; ++n)
        {
            if (done()) return;
            _clock += 1d / 30;
            Story.Update(1f / 30);
            if (Story.Dialogue.Text.Length != 0) _session.Input.RequestContinue();
        }
        throw new Exception($"Timeout at {_tile}: {string.Join(", ", Story.Scripts.GetScriptStatus())} {Story.Dialogue.Text}");
    }

    public void OnUnhandledCommand(ICommand command)
    {
        var files = _session.Profile.Files;
        switch (command)
        {
            case SceneLoadCommand load:
                IsSceneLoading = true;
                string city = load.SceneCityName, name = load.SceneName;
                _scene = Read<ScnFile>(files.GetScnFileVirtualPath(city, name));
                _map = new Tilemap(Read<NavFile>(files.GetNavFileVirtualPath(city, _scene.SceneInfo.Model)));
                Story.Execute(new ScenePreLoadingNotification(_scene.SceneInfo));
                _triggers.Clear();
                _active.Clear();
                foreach (var obj in _scene.ObjectInfos)
                {
                    if (obj.InitActive == 1) _active.Add(obj.Id);
                    if (obj.Type == SceneObjectType.AutoTrigger && !obj.TileMapTriggerRect.IsEmpty)
                        _triggers[obj.Id] = new(obj.TileMapTriggerRect, obj.LayerIndex, SceneTrigger.EnabledAt(obj.ScriptId, _clock));
                }
                Story.Scripts.TryAddSceneScript(Read<SceFile>(files.GetSceneSceFileVirtualPath(city)), $"_{city}_{name}", out _);
                break;
            case SceneActivateObjectCommand change:
                if (change.IsActive == 1) _active.Add(change.ObjectId);
                else _active.Remove(change.ObjectId);
                break;
            case ActorSetTilePositionCommand pos when pos.ActorId == Story.Player.GetPlayerActorId():
                _tile = new(pos.TileXPosition, pos.TileYPosition);
                break;
            case ActorPathToCommand path when path.ActorId == Story.Player.GetPlayerActorId():
                _deniedEntry |= Story.Scripts.IsScriptScheduled(185);
                foreach (var point in _map.FindPathToTilePositionThreadSafe(_tile, new(path.TileXPosition, path.TileYPosition), _layer, []))
                {
                    _tile = point;
                    if (Story.Scripts.GetNumberOfRunningScripts() > 0) continue;
                    if (VisitTile()) break;
                }
                if (Story.Scripts.GetNumberOfRunningScripts() > 0)
                    foreach (var trigger in _triggers.Values) trigger.Visit(_tile, _layer, false, _clock);
                break;
            case ActorSetNavLayerCommand nav when nav.ActorId == Story.Player.GetPlayerActorId():
                _layer = nav.LayerIndex;
                break;
        }
    }

    private bool VisitTile()
    {
        foreach (ref var obj in _scene.ObjectInfos.AsSpan())
        {
            if (!_active.Contains(obj.Id) || !_triggers.TryGetValue(obj.Id, out var trigger) ||
                trigger.Visit(_tile, _layer, false, _clock) != Crossing.Enter || !Story.TryEnterTrigger(_scene.SceneInfo, ref obj)) continue;
            Story.RunObjectScript(obj);
            return true;
        }
        return false;
    }

    private void Cross(TileCoord destination, uint expectedScript, int choice, string expectedScene)
    {
        _clock += 1.1;
        if (!Story.TryMoveTo(_map, _layer, destination, true)) throw new Exception("Move rejected");
        if (!Story.Scripts.IsScriptScheduled(expectedScript)) throw new Exception($"No script {expectedScript} at {_tile}");
        Pump(() => Story.Dialogue.Choices.Count > 0);
        Console.WriteLine($"Script {expectedScript} at {_tile}: {Story.Dialogue.ChoicePrompt}");
        if (Story.Dialogue.Choices.Count != 2 || !Story.Dialogue.ChoicePrompt.Contains("竹筏") ||
            Story.Dialogue.TryChoose(8) || !Story.Dialogue.TryChoose(choice)) throw new Exception("Raft choices");
        WaitForControl(expectedScene);
    }
}
