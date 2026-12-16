using Pal3.Core.Command;

namespace Pal3.Game.Script;

/// <summary>Game services that a running SCE script needs from its host.</summary>
public interface IPal3ScriptHost
{
    void OnUnhandledCommand(ICommand command);
    bool IsSceneLoading { get; }
    // Completion may run inline or on a worker. Only the next Update advances the script.
    bool TryWaitForSceneLoad(Action ready, Action<Exception> failed);
    void ReportScriptError(string message);
}
