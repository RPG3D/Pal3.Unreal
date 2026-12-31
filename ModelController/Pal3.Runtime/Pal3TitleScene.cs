using Pal3.Core;
using Pal3.Core.Command;
using Pal3.Core.Command.SceCommands;
using Pal3.Game.Command.Extensions;

namespace Pal3.Runtime;

/// <summary>Original title room and orbit. The host signals readiness after the room script finishes.</summary>
public sealed class Pal3TitleScene(Pal3Profile profile)
{
    public string City => profile.IsPal3A ? "q02" : "q01";
    public string Room => profile.IsPal3A ? "qn08y" : "yn09a";
    public bool Active { get; private set; }
    public bool WaitingForRoom { get; private set; }
    private bool _returning;
    private float _delay;

    public void Begin(Action<ICommand> execute)
    {
        Active = WaitingForRoom = true;
        _returning = false;
        _delay = 0;
        execute(new PlayScriptMusicCommand(profile.ThemeMusic, -1));
    }

    public void RoomReady(Action<ICommand> execute)
    {
        if (!WaitingForRoom) return;
        WaitingForRoom = false;
        if (!profile.IsPal3A)
        {
            execute(new SceneActivateObjectCommand(14, 0));
            execute(new SceneActivateObjectCommand(15, 0));
        }
        execute(new PlayerEnableInputCommand(0));
        execute(new CameraFollowPlayerCommand(0));
        // The room preload selects a lens preset. Apply the title lens after that reset.
        execute(new CameraSetFieldOfViewCommand(profile.IsPal3A ? 16f : 14f));
        execute(profile.IsPal3A
            ? new CameraSetTransformCommand(-21.69f, -22.48f, 688, 182.87f, 263.07f, 531.61f)
            : new CameraSetTransformCommand(-33.24f, -19.48f, 688, 308.31f, 240.44f, 480.61f));
        execute(new CameraFadeInCommand());
    }

    public void Update(float dt, Action<ICommand> execute)
    {
        if (!Active || WaitingForRoom) return;
        _delay -= dt;
        if (_delay > 0) return;
        var (yaw, pitch) = (profile.IsPal3A, _returning) switch
        {
            (false, false) => (-46.67f, -30.73f),
            (false, true) => (-33.24f, -19.48f),
            (true, false) => (-39.99f, -27.73f),
            (true, true) => (-21.69f, -22.48f)
        };
        const float duration = 20;
        execute(new CameraOrbitHorizontalCommand(yaw, pitch, 688, duration, 1, 0));
        _delay = duration + 3;
        _returning = !_returning;
    }

    public void Stop() => Active = WaitingForRoom = false;
}
