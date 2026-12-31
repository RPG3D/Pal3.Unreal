using Pal3.Core.Command;
using Pal3.Core.Command.SceCommands;
using Pal3.Core.Contract.Constants;
using Pal3.Game.Command.Extensions;
using Pal3.Game.Scene;
using Pal3.Game.Script;
using Pal3.Game.State;
using Pal3.Runtime;

namespace Pal3.Game.Dev;

/// <summary>Connect the title room to the current scene loader. UI belongs to Pal3.Frontend.</summary>
public sealed class TitleScene : IDisposable, ICommandExecutor<GameSwitchToMainMenuCommand>,
    ICommandExecutor<ScenePostLoadingNotification>, ICommandExecutor<ScriptFinishedRunningNotification>,
    ICommandExecutor<ScriptFailedToRunNotification>
{
    private readonly Pal3Session _session;
    private readonly SceneManager _scenes;
    private readonly GameStateManager _state;
    private readonly ScriptManager _scripts;
    private readonly SaveManager _saves;
    private readonly Action<ICommand> _execute;
    private uint? _roomScript;

    public TitleScene(Pal3Session session, SceneManager scenes, GameStateManager state,
        ScriptManager scripts, SaveManager saves, Action<ICommand> execute)
    {
        _session = session;
        _scenes = scenes;
        _state = state;
        _scripts = scripts;
        _saves = saves;
        _execute = execute;
        session.Executors.Register(this);
    }

    public void Show()
    {
        _roomScript = null;
        var title = _session.Title;
        title.Begin(_execute);
        _scenes.LoadTitleScene(title.City, title.Room);
        _state.TryGoToState(GameState.UI);
    }

    public void Leave()
    {
        _roomScript = null;
        _session.Title.Stop();
    }

    public void Update(float dt) => _session.Title.Update(dt, _execute);

    public void Execute(GameSwitchToMainMenuCommand command)
    {
        Show();
        Pal3Boot.ReturnToSaveMenu();
    }

    public void Execute(ScenePostLoadingNotification command)
    {
        var title = _session.Title;
        if (!title.Active)
        {
            if (!_saves.IsRestoring) _saves.IsAutoSaveEnabled = true;
            return;
        }
        if (!title.WaitingForRoom || !command.NewSceneInfo.Is(title.City, title.Room)) return;

        // The short PAL3A room script may finish before ScenePostLoading arrives.
        if (command.SceneScriptId != ScriptConstants.InvalidScriptId && _scripts.IsScriptScheduled(command.SceneScriptId))
            _roomScript = command.SceneScriptId;
        else title.RoomReady(_execute);
    }

    public void Execute(ScriptFinishedRunningNotification command)
    {
        if (_roomScript != command.ScriptId) return;
        _roomScript = null;
        _session.Title.RoomReady(_execute);
    }

    public void Execute(ScriptFailedToRunNotification command)
    {
        if (_roomScript == command.ScriptId) Leave();
    }

    public void Dispose()
    {
        _session.Title.Stop();
        _session.Executors.UnRegister(this);
    }
}
