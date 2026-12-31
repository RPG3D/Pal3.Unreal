using Pal4.Core.Formats;
using Pal4.Core.Game;

namespace Pal4.Rendering;

/// <summary>Names keep the playback clock independent of CPU keys and resident GPU clip IDs.</summary>
public readonly struct Pal4Playback(string? name, float time, string? previous = null,
    float previousTime = 0, float weight = 1)
{
    public string? Name { get; } = name;
    public float Time { get; } = time;
    public string? Previous { get; } = previous;
    public float PreviousTime { get; } = previousTime;
    public float Weight { get; } = weight;

    public AnimationPose Resolve(Func<string, Pal4Animation?> load) =>
        new(Name == null ? null : load(Name), Time, Previous == null ? null : load(Previous), PreviousTime, Weight);
}

/// <summary>One clock per actor. Visibility only gates uploads. Story actions cut on the scripted frame.</summary>
public sealed class Pal4AnimationPlayer
{
    public const float TransitionSeconds = 0.12f;
    private readonly Func<string, float?> _duration;
    private readonly string _idle;
    private Pal4PlayerAction? _action;
    private float _actionTime;
    private string? _locomotion;
    private float _locomotionTime;
    private string? _current;
    private float _time;
    private float _length;
    private bool _scripted;
    private string? _previous;
    private float _previousTime;
    private float _previousLength;
    private float _fade;
    private float _sinceSample;
    private bool _dirty = true;

    public Pal4AnimationPlayer(string idle, Func<string, float?> duration)
    {
        _idle = string.IsNullOrWhiteSpace(idle) ? "C01" : idle;
        _duration = duration;
    }

    public bool Tick(float delta, bool walking, bool running, Pal4PlayerAction? action, bool screenFadeActive,
        bool allowSample, out Pal4Playback sample, float interval = 1f / 30f)
    {
        float dt = !float.IsFinite(delta) || (screenFadeActive && !walking && !running) ? 0 : Math.Max(0, delta);
        if (!ReferenceEquals(_action, action))
        {
            _action = action;
            _actionTime = 0;
            _dirty = true;
        }
        else _actionTime += dt;

        string movement = running ? "C03" : walking ? "C02" : _idle;
        bool changed = _locomotion != movement;
        if (changed)
        {
            _locomotion = movement;
            _locomotionTime = 0;
        }
        else _locomotionTime += dt;

        string? name = movement;
        float time = _locomotionTime;
        float? length = action != null ? _duration(action.Animation) : null;
        bool scripted = action != null && length is > 0 &&
            (action.RepeatCount <= 0 || _actionTime < length.Value * action.RepeatCount);
        if (scripted)
        {
            name = action!.Animation;
            time = _actionTime;
        }
        else
        {
            length = _duration(movement);
            if (length == null && running)
            {
                name = "C02";
                length = _duration(name);
            }
            if (length == null && name != _idle)
            {
                name = _idle;
                length = _duration(name);
            }
            if (length == null) name = null;
            // A missing run clip can resolve to the walk already in progress.
            if (changed && !_scripted && name == _current) time = _locomotionTime = _time + dt;
        }

        if (_current != name || _scripted != scripted)
        {
            // On a quick reversal swap the two contributing clips without jumping to a full pose.
            bool reverse = _previous != null && _previous == name && !scripted;
            if (reverse) time = _locomotionTime = _previousTime;
            _previous = !scripted && !_scripted && _length > 0 && length is > 0 ? _current : null;
            _previousTime = _time;
            _previousLength = _length;
            _fade = reverse ? TransitionSeconds - _fade : 0;
            _dirty = true;
        }
        else if (_previous != null)
        {
            _previousTime = (_previousTime + dt) % _previousLength;
            _fade += dt;
            if (_fade >= TransitionSeconds) _previous = null;
        }
        _current = name;
        _scripted = scripted;
        _length = length ?? 0;
        _time = _length <= 0 ? 0 : scripted && action!.RepeatCount < 0 ? Math.Min(time, _length) : time % _length;
        _sinceSample += dt;
        sample = default;
        if (!allowSample || (!_dirty && _sinceSample < Math.Max(.001f, interval))) return false;
        _dirty = false;
        _sinceSample = 0;
        sample = _previous == null ? new(name, _time)
            : new(name, _time, _previous, _previousTime, _fade / TransitionSeconds);
        return true;
    }
}
