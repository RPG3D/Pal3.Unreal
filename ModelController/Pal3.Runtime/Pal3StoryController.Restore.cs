using Pal3.Core.DataReader.Scn;
using Pal3.Core.Contract.Enums;
using System.Numerics;
using Pal3.Core.Contract.Constants;
using Pal3.Runtime.Navigation;
using Pal3.Core.Command;
using Pal3.Core.Command.SceCommands;
using Pal3.Game.Command.Extensions;

namespace Pal3.Runtime;

public readonly record struct Pal3SaveActor(int Id, ScnNpcInfo Info, bool Active, int Layer,
    Vector3 Position, float FacingDegrees, uint ScriptId);

public sealed partial class Pal3StoryController
{
    /// <summary>Hosts convert their transforms to scene space. Save the player
    /// first and restore only stationary NPC poses after the scene scripts.</summary>
    public List<ICommand> CaptureSave(IEnumerable<Pal3SaveActor> actors)
    {
        int playerId = Player.GetPlayerActorId();
        Pal3SaveActor? player = null;
        var overrides = new List<ICommand>();
        foreach (var actor in actors)
        {
            if (actor.Id == playerId) { player = actor; continue; }
            if (actor.Active != (actor.Info.InitActive == 1))
                overrides.Add(new ActorActivateCommand(actor.Id, actor.Active ? 1 : 0));
            if (!actor.Active) continue;
            if (actor.Info.InitBehaviour is ActorBehaviourType.None or ActorBehaviourType.Hold)
            {
                if (actor.Layer != actor.Info.LayerIndex)
                    overrides.Add(new ActorSetNavLayerCommand(actor.Id, actor.Layer));
                overrides.Add(new ActorSetWorldPositionCommand(actor.Id, actor.Position.X, actor.Position.Z));
                overrides.Add(new ActorSetYPositionCommand(actor.Id, SceneUnits.ToGameBox(actor.Position).Y));
                overrides.Add(new ActorSetFacingCommand(actor.Id, (int)MathF.Round(actor.FacingDegrees)));
            }
            if (actor.ScriptId != actor.Info.ScriptId)
                overrides.Add(new ActorSetScriptCommand(actor.Id, (int)actor.ScriptId));
        }
        if (player is not { } current) throw new InvalidOperationException("当前场景没有可保存的主角。");
        return CaptureSave(current.Position, current.Layer, (int)MathF.Round(current.FacingDegrees),
            actorOverrides: overrides);
    }

    /// <summary>Capture the command stream without binding save files to a host API.
    /// Positions use scene metres. Optional camera angles use the existing v1 convention.</summary>
    public List<ICommand> CaptureSave(Vector3 position, int layer, int yaw = 0, bool minimal = false,
        string? music = null, int screenEffect = -1, CameraSetInitialStateOnNextSceneLoadCommand? camera = null,
        IEnumerable<ICommand>? actorOverrides = null)
    {
        Pal.Compat.MathUtil.ThrowIfDisposed(_disposed, this);
        var scene = CurrentScene ?? throw new InvalidOperationException("No active scene.");
        int player = Player.GetPlayerActorId();
        var result = new List<ICommand> { new ResetGameStateCommand() };
        if (minimal)
            result.Add(new ScriptVarSetValueCommand(ScriptConstants.MainStoryVariableId, Variables.Get(ScriptConstants.MainStoryVariableId)));
        else
            foreach (var (key, value) in Variables) result.Add(new ScriptVarSetValueCommand(key, value));
        if (!string.IsNullOrEmpty(music)) result.Add(new PlayScriptMusicCommand(music, 0));
        result.AddRange(SaveWorldCommands());
        if (screenEffect != -1) result.Add(new EffectSetScreenEffectCommand(screenEffect));
        if (camera != null) result.Add(camera);
        result.AddRange([
            new SceneLoadCommand(scene.CityName, scene.SceneName),
            new ActorActivateCommand(player, 1),
            new ActorEnablePlayerControlCommand(player),
            new PlayerEnableInputCommand(1),
            new ActorSetNavLayerCommand(player, layer),
            new ActorSetWorldPositionCommand(player, position.X, position.Z),
            new ActorSetYPositionCommand(player, SceneUnits.ToGameBox(position).Y),
            new ActorSetFacingCommand(player, yaw)
        ]);
        if (actorOverrides != null) result.AddRange(actorOverrides);
        if (Tasks != null) result.AddRange(Tasks.SaveCommands());
        result.Add(new CameraFadeInCommand());
        return result;
    }

    private sealed record RestoreJob(SceneLoadCommand Scene, ICommand[] Deferred,
        Action<ActorSetWorldPositionCommand> Place, Action<Exception?> Finished)
    {
        public Guid Lock { get; } = Guid.NewGuid();
    }

    private RestoreJob? _restore;
    public bool IsRestoring => _restore != null;

    /// <summary>Replay a v1 save. The host validates resources before reset and places actors
    /// within a tile after the entry scripts finish. All completion work runs on Update.</summary>
    public void Restore(string text, Action<SceneLoadCommand> prepare,
        Action<ActorSetWorldPositionCommand> place, Action<Exception?> finished)
    {
        Pal.Compat.MathUtil.ThrowIfDisposed(_disposed, this);
        if (IsRestoring || Host.IsSceneLoading) throw new InvalidOperationException("A scene is already loading.");
        var (commands, scene) = Session.Commands.ParseSave(text);
        prepare(scene);
        Execute(commands[0]);
        var job = _restore = new(scene, commands.Where(Deferred).ToArray(), place, finished);
        State.AddGamePlayStateLocker(job.Lock);
        try
        {
            Execute(new PlayerEnableInputCommand(0));
            RunSceneCommands(commands.Skip(1).Where(c => !Deferred(c) && c is not PlayerEnableInputCommand)
                .Select(FromSave).ToArray());
        }
        catch (Exception error)
        {
            EndRestore(error);
            throw;
        }
    }

    private static bool Deferred(ICommand command) =>
        command is ActorActivateCommand or ActorSetNavLayerCommand or ActorSetWorldPositionCommand or
            ActorSetYPositionCommand or ActorSetFacingCommand or ActorSetScriptCommand or CameraFadeInCommand;

    // UE v1 saves contain native camera angles, not the scene command's pitch/roll.
    private static ICommand FromSave(ICommand command) =>
        command is CameraSetInitialStateOnNextSceneLoadCommand c
            ? new CameraSetInitialStateOnNextSceneLoadCommand(-c.XEulerAngle, c.YEulerAngle, -c.ZEulerAngle, c.InitTransformOption)
            : command;

    private void FinishRestore()
    {
        var job = _restore!;
        if (CurrentScene is not { } current || !current.Is(job.Scene.SceneCityName, job.Scene.SceneName))
            throw new InvalidOperationException("The scene entry script left the saved scene.");
        foreach (var command in job.Deferred) Execute(command);
        foreach (var position in job.Deferred.OfType<ActorSetWorldPositionCommand>()) job.Place(position);
        State.RemoveGamePlayStateLocker(job.Lock);
        Execute(new PlayerEnableInputCommand(1));
        EndRestore(null);
    }

    private void EndRestore(Exception? error)
    {
        var job = _restore!;
        _restore = null;
        if (error != null) State.RemoveGamePlayStateLocker(job.Lock);
        job.Finished(error);
    }
}
