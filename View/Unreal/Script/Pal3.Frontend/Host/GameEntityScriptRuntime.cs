using global::Pal3.Presentation;

namespace Engine.Core.Implementation;

/// <summary>Only tick components that need a frame. Attach/detach happen on the game thread.</summary>
public static class GameEntityScriptRuntime
{
    private static readonly List<TickableGameEntityScript> Active = [];
    private static readonly List<TickableGameEntityScript> Pending = [];
    private static bool _compact;

    public static int ActiveScriptCount => Active.Count + Pending.Count;
    public static void ResetForNewSession()
    {
        Active.Clear();
        Pending.Clear();
        _compact = false;
    }

    public static void Activate(GameEntityScript script)
    {
        if (script is TickableGameEntityScript tick && script.IsAttached) Pending.Add(tick);
    }

    public static void Deactivate(GameEntityScript script)
    {
        if (script is TickableGameEntityScript) _compact = true;
        try { script.DetachFromGameEntity(); }
        catch (Exception error) { Debug.LogError($"Disabling {script.GetType().Name}: {error}"); }
    }

    public static void BeginFrame(float deltaTime)
    {
        // Work registered by a coroutine or an update first runs on the next frame.
        Active.AddRange(Pending);
        Pending.Clear();
        CoroutineScheduler.Tick(deltaTime);
    }

    public static void Update(float deltaTime) => RunScripts(deltaTime, late: false);

    public static void LateUpdate(float deltaTime)
    {
        RunScripts(deltaTime, late: true);
        if (_compact)
        {
            Active.RemoveAll(static script => !script.IsAttached);
            _compact = false;
        }
    }

    private static void RunScripts(float deltaTime, bool late)
    {
        foreach (var script in Active)
        {
            if (!script.IsRunning) continue;
            try
            {
                if (late) script.LateTick(deltaTime);
                else script.Tick(deltaTime);
            }
            catch (Exception error) { Debug.LogError($"Ticking {script.GetType().Name}: {error}"); }
        }
    }
}
