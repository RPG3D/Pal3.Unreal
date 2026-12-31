namespace Pal.Rendering;

public readonly record struct UvTransform(float ScaleX, float ScaleY, float OffsetX, float OffsetY)
{
    // Conjugate the authored transform by v -> 1 - v, including non-unit scale.
    public UvTransform FlippedV() => this with { OffsetY = 1 - ScaleY - OffsetY };
}

/// <summary>Track identity is local to the source dictionary, independent of diffuse texture sharing.</summary>
public sealed class UvTrack(float duration, Func<double, UvTransform> sample)
{
    public float Duration { get; } = duration > 0 && float.IsFinite(duration)
        ? duration : throw new ArgumentOutOfRangeException(nameof(duration));
    public UvTransform Sample(double seconds) => sample(seconds);
}

/// <summary>Per-scene bindings. The host owns all handles. Seek selects frames directly, even after a stall.</summary>
public sealed class MaterialTimeline<TMaterial, TTexture>(
    Action<TMaterial, UvTransform> setUv, Action<TMaterial, TTexture> setTexture) where TMaterial : class
{
    private readonly Dictionary<TMaterial, Binding> _uv = new();
    private readonly Dictionary<TMaterial, Sequence> _sequences = new();
    public int UvCount => _uv.Count;
    public int SequenceCount => _sequences.Count;
    public double Seconds { get; private set; }

    public void Bind(TMaterial material, UvTrack? track)
    {
        if (track == null) return;
        if (_uv.TryGetValue(material, out var existing))
        {
            if (existing.Track != track) throw new InvalidOperationException("Conflicting UV tracks on one material");
            return;
        }
        var key = track.Sample(Seconds);
        _uv.Add(material, new Binding(track, key));
        setUv(material, key);
    }

    public void BindFrames(TMaterial material, IReadOnlyList<TTexture> frames, float fps)
    {
        if (frames.Count < 2) return;
        if (!float.IsFinite(fps) || fps <= 0) throw new ArgumentOutOfRangeException(nameof(fps));
        if (_sequences.TryAdd(material, new Sequence(frames, fps))) Apply(material, _sequences[material]);
    }

    public void Advance(float delta)
    {
        if (float.IsFinite(delta) && delta > 0) Seek(Seconds + delta);
    }

    public void Seek(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds == Seconds) return;
        Seconds = seconds;
        foreach (var pair in _uv)
        {
            var binding = pair.Value;
            var key = binding.Track.Sample(seconds);
            if (binding.Last == key) continue;
            setUv(pair.Key, key);
            binding.Last = key;
        }
        foreach (var pair in _sequences) Apply(pair.Key, pair.Value);
    }

    private void Apply(TMaterial material, Sequence sequence)
    {
        int count = sequence.Frames.Count;
        int index = (int)(Math.Floor(Seconds * sequence.Fps) % count);
        if (index < 0) index += count;
        if (index == sequence.Last) return;
        setTexture(material, sequence.Frames[index]);
        sequence.Last = index;
    }

    public void Clear()
    {
        _uv.Clear();
        _sequences.Clear();
        Seconds = 0;
    }

    private sealed class Binding(UvTrack track, UvTransform last)
    {
        public readonly UvTrack Track = track;
        public UvTransform Last = last;
    }

    private sealed class Sequence(IReadOnlyList<TTexture> frames, float fps)
    {
        public readonly IReadOnlyList<TTexture> Frames = frames;
        public readonly float Fps = fps;
        public int Last = -1;
    }
}
