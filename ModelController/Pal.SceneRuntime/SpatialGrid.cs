namespace Pal.SceneRuntime;

using System.Numerics;

/// <summary>World XZ coordinates. Floor keeps negative positions in the correct cell.</summary>
public readonly record struct CellCoord(int X, int Z)
{
    public static CellCoord At(float x, float z, float size)
    {
        if (!(size > 0) || !float.IsFinite(size)) throw new ArgumentOutOfRangeException(nameof(size));
        return new((int)MathF.Floor(x / size), (int)MathF.Floor(z / size));
    }
}

/// <summary>Immutable lookup for equal-sized square patches, including gaps and overlapping edges.</summary>
public sealed class PatchGrid<T> where T : class
{
    private readonly record struct Entry(Vector2 Min, Vector2 Max, T Patch);
    private readonly Dictionary<CellCoord, List<Entry>> _cells = new();
    private readonly float _size;

    public PatchGrid(IEnumerable<T> patches, float size, Func<T, Vector2> origin)
    {
        if (!(size > 0) || !float.IsFinite(size)) throw new ArgumentOutOfRangeException(nameof(size));
        _size = size;
        foreach (var patch in patches)
        {
            Vector2 min = origin(patch);
            Vector2 max = min + new Vector2(size);
            if (!float.IsFinite(min.X) || !float.IsFinite(min.Y) ||
                !float.IsFinite(max.X) || !float.IsFinite(max.Y)) continue;

            // Bounds are closed. On a seam, both patches are candidates and
            // the first in source order wins, even for non-aligned origins.
            var first = CellCoord.At(min.X, min.Y, size);
            var last = CellCoord.At(max.X, max.Y, size);
            for (long z = first.Z; z <= last.Z; z++)
            for (long x = first.X; x <= last.X; x++)
            {
                var key = new CellCoord((int)x, (int)z);
                if (!_cells.TryGetValue(key, out var bucket))
                    _cells.Add(key, bucket = new List<Entry>(4));
                bucket.Add(new Entry(min, max, patch));
            }
        }
    }

    public T? Find(float x, float z)
    {
        if (_cells.TryGetValue(CellCoord.At(x, z, _size), out var bucket))
            foreach (var item in bucket)
                if (x >= item.Min.X && z >= item.Min.Y && x <= item.Max.X && z <= item.Max.Y)
                    return item.Patch;
        return null;
    }
}
