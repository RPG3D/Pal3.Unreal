using System.Numerics;
using Pal4.Core.Formats;

namespace Pal5.Rendering;

public delegate bool Pal5SocketSampler(int slot, Pal4Animation? clip, float time, out Matrix4x4 transform);

/// <summary>Per-actor Lua RefItems. Slots are the character codes from the DFF [@N] markers.
/// The host owns the native mesh, winding and coordinate conversion.</summary>
public sealed class Pal5Attachments<T>(Pal5SocketSampler sample, Func<uint, T?> create,
    Action<T, Matrix4x4> place, Action<T> release) where T : class
{
    private readonly Dictionary<int, (int Id, T Handle)> _active = new();
    private readonly List<int> _removed = new();
    private readonly HashSet<uint> _failed = new();
    public int Count => _active.Count;

    public void Update(Dictionary<int, int>? items, Pal4Animation? clip, float time)
    {
        foreach (var pair in _active)
            if (items == null || !items.TryGetValue(pair.Key, out int id) || id != pair.Value.Id)
                _removed.Add(pair.Key);
        foreach (int slot in _removed)
        {
            release(_active[slot].Handle);
            _active.Remove(slot);
        }
        _removed.Clear();
        if (items == null) return;

        foreach (var (slot, id) in items)
        {
            uint asset = unchecked((uint)id);
            if (asset == 0 || _failed.Contains(asset) || !sample(slot, clip, time, out var pose)) continue;
            if (!_active.TryGetValue(slot, out var prop))
            {
                var handle = create(asset);
                if (handle == null)
                {
                    _failed.Add(asset);
                    continue;
                }
                _active[slot] = prop = (id, handle);
            }
            place(prop.Handle, pose);
        }
    }

    public void ForEach(Action<T> visit)
    {
        foreach (var item in _active.Values) visit(item.Handle);
    }

    public void Clear()
    {
        ForEach(release);
        _active.Clear();
        _failed.Clear();
        _removed.Clear();
    }
}
