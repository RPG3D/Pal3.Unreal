using Pal3.Core.Command.SceCommands;
using Pal3.Core.Command;
using Pal3.Core.Contract.Constants;
using Pal3.Core.DataReader.Gdb;
using Pal3.Core.DataReader.Sce;
using Pal3.Core.DataReader.Scn;
using Pal3.Core.DataReader.Txt;
using Pal3.Game.Command.Extensions;
using Pal3.Game.Command;
using Pal3.Game.GamePlay;
using Pal3.Game.GameSystems.Dialogue;
using Pal3.Game.GameSystems.Favor;
using Pal3.Game.GameSystems.Inventory;
using Pal3.Game.GameSystems.Task;
using Pal3.Game.GameSystems.Team;
using Pal3.Game.Scene;
using Pal3.Game.Script;
using Pal3.Game.State;
using Pal3.Runtime.Navigation;

namespace Pal3.Runtime;

/// <summary>One playthrough. Hosts supply decoded tables and presentation commands.</summary>
public sealed partial class Pal3StoryController : IDisposable, ICommandExecutor<WorldMapEnableRegionCommand>,
    ICommandExecutor<ScenePreLoadingNotification>, ICommandExecutor<ResetGameStateCommand>
{
    private readonly Pal3Session _session;
    private readonly CommandDispatcher<ICommand> _dispatcher;
    private bool _disposed;
    internal IPal3ScriptHost Host { get; }
    internal Pal3Session Session => _session;
    public ScriptManager Scripts { get; }
    public DialogueManager Dialogue { get; }
    public GameStateManager State { get; }
    public ScnSceneInfo? CurrentScene { get; private set; }
    public bool CanSave => CanControl && Scripts.GetNumberOfRunningScripts() == 0 && CurrentScene.HasValue;
    public bool CanControl => !_disposed && !IsRestoring && _sequence == null && State.GetCurrentState() == GameState.Gameplay &&
        !Host.IsSceneLoading && !Scripts.WaitingForScene && Player.IsPlayerInputEnabled() && Player.IsPlayerActorControlEnabled();
    private readonly object[] _handlers;
    private readonly Dictionary<int, int> _regions = new();

    public PlayerActorManager Player { get; } = new();
    public TeamManager Team { get; }
    public InventoryManager Inventory { get; }
    public FavorManager Favor { get; }
    public TaskManager? Tasks { get; }
    public UserVariableManager Variables { get; }
    public SceneStateManager SceneState { get; } = new();
    public bool HasWorldMapRegions => _regions.Count != 0;

    internal Pal3StoryController(Pal3Session session, IPal3ScriptHost host, SceFile systemScripts,
        SceFile worldMapScripts, IDictionary<int, GameItemInfo> items, TaskDefinitionFile? tasks,
        bool allowMissingPlotItems, int? scriptMoneyOverride)
    {
        _session = session;
        Host = host;
        _dispatcher = new(session.Executors);
        Team = new(session.Profile);
        Inventory = new(items, Execute)
        {
            AllowMissingPlotItems = allowMissingPlotItems,
            ScriptMoneyOverride = scriptMoneyOverride
        };
        Favor = new(session.Profile);
        if (session.Profile.IsPal3A)
            Tasks = new(tasks ?? throw new ArgumentNullException(nameof(tasks)));
        Variables = new(this);
        Dialogue = new(this);
        _handlers = Tasks == null
            ? [this, Player, Team, Inventory, Favor, Variables, Dialogue, SceneState]
            : [this, Player, Team, Inventory, Favor, Variables, Dialogue, SceneState, Tasks];
        foreach (var handler in _handlers) session.Executors.Register(handler);
        Scripts = new(this, systemScripts, worldMapScripts);
        State = new(session, Scripts, Execute);
        session.Input.Continue += Dialogue.RequestContinue;
    }

    public void Execute(ICommand command)
    {
        Pal.Compat.MathUtil.ThrowIfDisposed(_disposed, this);
        _session.Preprocessor.Process(command, Player.GetPlayerActorId());
        if (!_dispatcher.TryDispatchAndExecute(command)) Host.OnUnhandledCommand(command);
    }

    public void Update(float deltaTime)
    {
        Pal.Compat.MathUtil.ThrowIfDisposed(_disposed, this);
        if (Host.IsSceneLoading || State.GetCurrentState() is GameState.Combat or GameState.VideoPlaying) return;
        try
        {
            if (!AdvanceSequence()) return;
            Scripts.Update(deltaTime);
            if (Host.IsSceneLoading) return;
            Dialogue.Update(deltaTime);
            if (IsRestoring && Scripts.GetNumberOfRunningScripts() == 0) FinishRestore();
        }
        catch (Exception error) when (IsRestoring) { EndRestore(error); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _restore = null;
        _sequence = null;
        _session.Input.Continue -= Dialogue.RequestContinue;
        Scripts.Dispose();
        State.Dispose();
        foreach (var handler in _handlers) _session.Executors.UnRegister(handler);
        _session.EndStory(this);
    }

    public bool StartNewGame()
    {
        Execute(new ResetGameStateCommand());
        Variables.Set(ScriptConstants.MainStoryVariableId, 0);
        Team.AddActor(0);
        if (Tasks != null) Execute(new TaskOpenCommand(TaskConstants.InitTaskId));
        return Scripts.AddScript(ScriptConstants.InitScriptId) && State.TryGoToState(GameState.Cutscene);
    }

    public void StartCheckpoint(string label, Action<SceneLoadCommand>? validate = null, Action? prepare = null)
    {
        var commands = Session.Commands.Parse(Session.Stories[label]);
        if (validate != null)
            foreach (var scene in commands.OfType<SceneLoadCommand>()) validate(scene);
        prepare?.Invoke();
        Execute(new ResetGameStateCommand());
        State.TryGoToState(GameState.Cutscene);
        RunSceneCommands(commands);
    }

    // Hosts animate the path. The same player/control checks apply to an RC request
    // in UE and to a headless host consuming the original NAV data.
    public bool TryMoveTo(Tilemap map, int layer, TileCoord destination, bool run)
    {
        if (!CanControl || !map.TryGetTile(destination, layer, out var tile) || !tile.IsWalkable()) return false;
        int actor = Player.GetPlayerActorId();
        Execute(new ActorStopActionAndStandCommand(actor));
        Execute(new ActorPathToCommand(actor, destination.X, destination.Y, run ? 1 : 0));
        return true;
    }

    public SwitchPhase AdvanceSwitch(ScnObjectInfo obj, SwitchPhase phase)
    {
        var next = phase.Advance();
        Execute(new ThreePhaseSwitchStateChangedNotification(obj.Id, next.Previous, next.Current, obj.Parameters[1] == 1));
        return next;
    }

    public bool TryConsumeUse(ScnSceneInfo scene, ref ScnObjectInfo obj)
    {
        if (obj.Times == 0) return false;
        if (obj.Times == byte.MaxValue) return true;
        Execute(new SceneSaveGlobalObjectTimesCountCommand(scene.CityName, scene.SceneName, obj.Id, --obj.Times));
        return true;
    }

    public SwitchPhase GetSwitchPhase(ScnSceneInfo scene, ScnObjectInfo obj) =>
        SceneState.TryGetSceneObjectStateOverride(scene.CityName, scene.SceneName, obj.Id, out var state)
            ? new(state.ThreePhaseSwitchPreviousState ?? 0, state.ThreePhaseSwitchCurrentState ?? obj.Parameters[1])
            : new(0, obj.Parameters[1]);

    private sealed record Sequence(IReadOnlyList<ICommand> Commands, int Next, Task<Exception?> Load);
    private Sequence? _sequence;

    // Each load owns a separate completion source. Callbacks can run inline or on
    // workers, complete only once and never touch the running script collection.
    internal Task<Exception?>? WatchScene()
    {
        if (!Host.IsSceneLoading) return null;
        var result = new TaskCompletionSource<Exception?>();
        try
        {
            if (!Host.TryWaitForSceneLoad(() => result.TrySetResult(null), error => result.TrySetResult(error)))
                return null;
        }
        catch (Exception error) { result.TrySetResult(error); }
        return result.Task;
    }

    public void RunSceneCommands(IReadOnlyList<ICommand> commands)
    {
        if (_sequence != null || Host.IsSceneLoading)
            throw new InvalidOperationException("PAL3 is already changing scenes.");
        Run(commands, 0);
    }

    private void Run(IReadOnlyList<ICommand> commands, int first)
    {
        for (int i = first; i < commands.Count; i++)
        {
            Execute(commands[i]);
            if (commands[i] is SceneLoadCommand && WatchScene() is { } load)
            {
                _sequence = new(commands, i + 1, load);
                return;
            }
        }
    }

    private bool AdvanceSequence()
    {
        if (_sequence is not { } next) return true;
        if (!next.Load.IsCompleted) return false;
        _sequence = null;
        if (next.Load.Result is { } error)
        {
            if (IsRestoring) throw error;
            Host.ReportScriptError(error.Message);
            return false;
        }
        Run(next.Commands, next.Next);
        return _sequence == null && !Host.IsSceneLoading;
    }

    public ICommand[] MazeRoute(ScnSceneInfo scene, bool entrance)
    {
        var catalog = Session.Stories;
        int progress = Variables.Get(ScriptConstants.MainStoryVariableId);
        return catalog.ParseMazeRoute(catalog.MazeKey(scene, entrance, progress), Session.Commands);
    }

    public bool CanTravelTo(int region) =>
        (uint)region < (uint)_session.Profile.WorldMap.WorldMapRegions.Length && _regions.GetValueOrDefault(region) == 2;

    void ICommandExecutor<WorldMapEnableRegionCommand>.Execute(WorldMapEnableRegionCommand command) => _regions[command.Region] = command.EnablementFlag;
    void ICommandExecutor<ScenePreLoadingNotification>.Execute(ScenePreLoadingNotification command)
        => CurrentScene = command.NewSceneInfo;

    void ICommandExecutor<ResetGameStateCommand>.Execute(ResetGameStateCommand command)
    {
        CurrentScene = null;
        _sequence = null;
        _regions.Clear();
        _restore = null;
    }

    // CaptureSave interleaves these rules with host-supplied scene, actor and camera state.
    public IEnumerable<ICommand> SaveWorldCommands()
    {
        foreach (var id in Team.GetActorsInTeam()) yield return new TeamAddOrRemoveActorCommand((int)id, 1);
        foreach (var (id, value) in Favor.GetAllActorFavorInfo()) yield return new FavorAddCommand(id, value);
        foreach (var (id, value) in _regions) yield return new WorldMapEnableRegionCommand(id, value);
        yield return new InventoryAddMoneyCommand(Inventory.GetTotalMoney());
        foreach (var (id, count) in Inventory.GetAllItems()) yield return new InventoryAddItemCommand(id, count);
        foreach (var command in SceneState.SaveCommands(_session.Profile)) yield return command;
    }
}
