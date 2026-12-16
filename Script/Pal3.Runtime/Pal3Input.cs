using System.Numerics;

namespace Pal3.Runtime;

/// <summary>One session's input, in game units. The host polls devices and supplies actions.</summary>
public sealed class Pal3Input
{
    public Vector2 Movement { get; private set; }
    public float CameraTurn { get; private set; }
    public float CameraScroll { get; private set; }
    public bool Suspended { get; set; }

    public event Action? MovementStopped;
    public event Action? Interact;
    public event Action? Continue;
    public event Action? SkipVideo;
    public event Action? ToggleWorldMap;
    public event Action? SwitchNext;
    public event Action? SwitchPrevious;

    public void SetMovement(Vector2 direction, bool stopOnRelease)
    {
        if (Suspended) direction = Vector2.Zero;
        bool released = Movement != Vector2.Zero && direction == Vector2.Zero;
        Movement = direction;
        if (released && stopOnRelease && !Suspended) MovementStopped?.Invoke();
    }

    public void SetCamera(float turn, float scroll)
    {
        CameraTurn = Suspended ? 0 : turn;
        CameraScroll = Suspended ? 0 : scroll;
    }

    public void RequestInteraction() { if (!Suspended) Interact?.Invoke(); }
    public void RequestContinue() { if (!Suspended) Continue?.Invoke(); }
    public void RequestVideoSkip() { if (!Suspended) SkipVideo?.Invoke(); }
    public void RequestWorldMap() { if (!Suspended) ToggleWorldMap?.Invoke(); }
    public void SwitchActor(bool next)
    {
        if (!Suspended) (next ? SwitchNext : SwitchPrevious)?.Invoke();
    }
}
