namespace Pal.UI;

/// <summary>One queue per session. Hosts pause the clock by skipping Tick while hidden.</summary>
public sealed class TipQueue
{
    private const double Duration = 2.5;
    private const double FadeSeconds = 0.5;
    private readonly Queue<string> _waiting = new();
    private double _remaining;

    public string? Current { get; private set; }
    public float Opacity => (float)Math.Clamp(_remaining / FadeSeconds, 0, 1);

    public void Enqueue(string message)
    {
        if (!string.IsNullOrWhiteSpace(message)) _waiting.Enqueue(message);
    }

    // Signal a new item even if its text matches the previous reward.
    public bool Tick(float deltaTime)
    {
        if (Current != null)
        {
            _remaining -= Math.Max(0f, deltaTime);
            if (_remaining > 0) return false;
        }
        if (Current == null && _waiting.Count == 0) return false;
        Current = _waiting.TryDequeue(out var next) ? next : null;
        _remaining = Current != null ? Duration : 0;
        return true;
    }

    public void Clear()
    {
        _waiting.Clear();
        Current = null;
        _remaining = 0;
    }
}
