using System.Numerics;
using System.Text.Json;

namespace PalUiFramework;

internal sealed class UiClip
{
    internal enum Ease { Linear, Step, InCubic, OutCubic, InOutCubic, InOutSine }

    internal sealed class Track
    {
        internal readonly string Id, Property;
        internal readonly float[] Times;
        internal readonly UiValue[] Values;
        private readonly Ease _ease;

        internal Track(JsonElement track, float duration)
        {
            Id = track.GetProperty("target").GetString() ?? "";
            Property = track.GetProperty("property").GetString() ?? "";
            var keys = track.GetProperty("keys");
            if (keys.GetArrayLength() == 0 || Property.Length == 0) throw new JsonException($"Empty track {Id}.{Property}");
            string ease = UiJson.GetString(track, "ease", "Linear");
            if (!Enum.TryParse(ease, out _ease) || !Enum.IsDefined(typeof(Ease), _ease))
                throw new JsonException($"Invalid easing {ease} on {Id}.{Property}");
            Times = new float[keys.GetArrayLength()];
            Values = new UiValue[Times.Length];
            int width = Property switch
            {
                UiChannel.Translation or UiChannel.Scale or UiChannel.Pivot or UiChannel.Shear => 2,
                UiChannel.Color or UiChannel.Fill => 4,
                UiChannel.Progress or UiChannel.Opacity or UiChannel.Angle => 1,
                UiChannel.Visible => -1,
                _ => 0
            };
            for (int i = 0; i < Times.Length; ++i)
            {
                var key = keys[i];
                if (key.GetArrayLength() != 2) throw new JsonException($"Invalid key {Id}.{Property}[{i}]");
                Times[i] = key[0].GetSingle();
                if (!float.IsFinite(Times[i]) || Times[i] < 0 || Times[i] > duration || (i > 0 && Times[i] <= Times[i - 1]))
                    throw new JsonException($"Invalid time {Id}.{Property}[{i}]");
                var value = key[1];
                int size = value.ValueKind switch
                {
                    JsonValueKind.Number => 1,
                    JsonValueKind.Array => value.GetArrayLength(),
                    JsonValueKind.String => -1,
                    JsonValueKind.True or JsonValueKind.False => -2,
                    _ => 0
                };
                if (width == 0) width = size;
                if (size != width || size is not (-2 or -1 or 1 or 2 or 4) ||
                    (size == 1 && value.ValueKind != JsonValueKind.Number))
                    throw new JsonException($"Invalid value {Id}.{Property}[{i}]");
                if (size < 0)
                {
                    _ease = Ease.Step;
                    string name = size == -1 ? value.GetString()! : value.GetBoolean().ToString();
                    if (Property == UiChannel.Visible && name is not ("Visible" or "Hidden" or "Collapsed" or "SelfHitTestInvisible" or "HitTestInvisible"))
                        throw new JsonException($"Invalid visibility: {name}");
                    Values[i] = new UiValue(name);
                }
                else
                {
                    var v = size switch
                    {
                        1 => new Vector4(value.GetSingle(), 0, 0, 0),
                        2 => new Vector4(value[0].GetSingle(), value[1].GetSingle(), 0, 0),
                        _ => new Vector4(value[0].GetSingle(), value[1].GetSingle(), value[2].GetSingle(), value[3].GetSingle())
                    };
                    if (!float.IsFinite(v.X) || !float.IsFinite(v.Y) || !float.IsFinite(v.Z) || !float.IsFinite(v.W))
                        throw new JsonException($"Non-finite key {Id}.{Property}[{i}]");
                    Values[i] = new UiValue(v, size);
                }
            }
        }

        internal UiValue Sample(float t)
        {
            int index = Array.BinarySearch(Times, t);
            if (index >= 0) return Values[index];
            int right = ~index;
            if (right == 0) return Values[0];
            int left = right - 1;
            if (right == Times.Length || _ease == Ease.Step) return Values[left];
            float x = (t - Times[left]) / (Times[right] - Times[left]);
            float inv = 1 - x;
            x = _ease switch
            {
                Ease.InCubic => x * x * x,
                Ease.OutCubic => 1 - inv * inv * inv,
                Ease.InOutCubic => x < .5f ? 4 * x * x * x : 1 - 4 * inv * inv * inv,
                Ease.InOutSine => .5f - .5f * MathF.Cos(MathF.PI * x),
                _ => x
            };
            return new UiValue(Vector4.Lerp(Values[left].Data, Values[right].Data, x), Values[left].Width);
        }
    }

    internal readonly Track[] Tracks;
    internal readonly float Duration;
    internal readonly bool Loop;

    private UiClip(JsonElement json, Dictionary<string, UiNode> ids)
    {
        Duration = json.GetProperty("duration").GetSingle();
        Loop = UiJson.GetBool(json, "loop", false);
        var tracks = json.GetProperty("tracks");
        if (Duration <= 0 || !float.IsFinite(Duration) || tracks.GetArrayLength() == 0)
            throw new JsonException("Invalid animation duration or empty tracks");
        Tracks = new Track[tracks.GetArrayLength()];
        var seen = new HashSet<(string, string)>();
        for (int i = 0; i < Tracks.Length; i++)
        {
            var track = new Track(tracks[i], Duration);
            if (!ids.ContainsKey(track.Id) || !seen.Add((track.Id, track.Property)))
                throw new JsonException($"Missing target or duplicate track {track.Id}.{track.Property}");
            Tracks[i] = track;
        }
    }

    internal static IReadOnlyDictionary<string, UiClip> Parse(JsonElement json, Dictionary<string, UiNode> ids)
    {
        var clips = new Dictionary<string, UiClip>(StringComparer.OrdinalIgnoreCase);
        if (json.TryGetProperty("animations", out var definitions))
            foreach (var entry in definitions.EnumerateObject())
                if (entry.Name.Length == 0 || !clips.TryAdd(entry.Name, new UiClip(entry.Value, ids)))
                    throw new JsonException($"Invalid or duplicate animation {entry.Name}");
        return clips;
    }
}

/// <summary>One clock per document. A newer clip takes only the channels that overlap.</summary>
public sealed class UiPlayer
{
    private sealed class Playback
    {
        public readonly UiClip Clip;
        public readonly Dictionary<(string, string), UiValue> Initial = new();
        public double Time;
        public bool Paused, Loop;
        public float Speed;

        public Playback(UiClip clip) => Clip = clip;
    }

    private readonly UiDocument _view;
    private readonly Dictionary<string, Playback> _active = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _ended = new();
    private bool _closed;
    public event Action<string>? Finished;
    internal UiPlayer(UiDocument view) => _view = view;
    public bool IsActive(string name) => _active.ContainsKey(name);
    public bool IsPlaying(string name) => _active.TryGetValue(name, out var p) && !p.Paused;
    public bool Play(string name, bool loop = false, float speed = 1) => Start(name, loop, speed, 0, false);

    private bool Start(string name, bool loop, float speed, float time, bool paused)
    {
        if (_closed || !float.IsFinite(speed) || speed <= 0 || !_view.Layout.Clips.TryGetValue(name, out var clip))
            return false;
        _active.TryGetValue(name, out var previous);
        var next = new Playback(clip) { Time = Math.Clamp(time, 0, clip.Duration), Loop = loop || clip.Loop, Speed = speed, Paused = paused };
        // Capture all values before taking ownership. Unsupported channels leave existing clips untouched.
        foreach (var t in clip.Tracks)
        {
            var key = (t.Id, t.Property);
            if ((previous == null || !previous.Initial.TryGetValue(key, out var initial)) &&
                !_view.Capture(t.Id, t.Property, t.Values[0].Width, out initial)) return false;
            next.Initial.Add(key, initial);
        }
        foreach (var pair in _active)
        {
            foreach (var key in next.Initial.Keys) pair.Value.Initial.Remove(key);
            if (pair.Value.Initial.Count == 0) _ended.Add(pair.Key);
        }
        foreach (string old in _ended) _active.Remove(old);
        _ended.Clear();
        _active[name] = next;
        Apply(next);
        return true;
    }

    private void Apply(Playback p, bool restore = false)
    {
        foreach (var t in p.Clip.Tracks)
        {
            if (!p.Initial.TryGetValue((t.Id, t.Property), out var initial)) continue;
            _view.Set(t.Id, t.Property, restore ? initial : t.Sample((float)p.Time));
        }
    }

    public bool Pause(string name) => SetPaused(name, true);
    public bool Resume(string name) => SetPaused(name, false);
    private bool SetPaused(string name, bool paused)
    {
        if (!_active.TryGetValue(name, out var p)) return false;
        p.Paused = paused;
        return true;
    }

    public bool Seek(string name, float seconds)
    {
        if (!float.IsFinite(seconds)) return false;
        if (!_active.TryGetValue(name, out var p)) return Start(name, false, 1, seconds, true);
        p.Time = Math.Clamp(seconds, 0, p.Clip.Duration);
        Apply(p);
        return true;
    }

    public bool Stop(string name, bool restore = false)
    {
        if (!_active.Remove(name, out var p)) return false;
        if (restore) Apply(p, true);
        return true;
    }

    public bool Finish(string name)
    {
        if (!_active.Remove(name, out var p)) return false;
        p.Time = p.Clip.Duration;
        Apply(p);
        Finished?.Invoke(name);
        return true;
    }

    public void Tick(double delta)
    {
        if (_active.Count == 0 || delta <= 0 || !double.IsFinite(delta)) return;
        foreach (var pair in _active)
        {
            var p = pair.Value;
            if (p.Paused) continue;
            p.Time += delta * p.Speed;
            if (p.Time >= p.Clip.Duration)
            {
                if (p.Loop) p.Time %= p.Clip.Duration;
                else { p.Time = p.Clip.Duration; _ended.Add(pair.Key); }
            }
            Apply(p);
        }
        if (_ended.Count == 0) return;
        // Completion may dispose the document or start another clip.
        var names = _ended.ToArray();
        _ended.Clear();
        foreach (string name in names) _active.Remove(name);
        foreach (string name in names) Finished?.Invoke(name);
    }

    internal void Clear()
    {
        _closed = true;
        _active.Clear();
        _ended.Clear();
        Finished = null;
    }
}
