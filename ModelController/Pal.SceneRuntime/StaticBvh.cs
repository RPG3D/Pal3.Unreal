namespace Pal.SceneRuntime;

using System.Numerics;

public readonly record struct Bounds3(Vector3 Min, Vector3 Max)
{
    public static Bounds3 Between(Vector3 a, Vector3 b) => new(Vector3.Min(a, b), Vector3.Max(a, b));

    public Bounds3 Include(Vector3 point) => new(Vector3.Min(Min, point), Vector3.Max(Max, point));

    public bool Overlaps(in Bounds3 other) =>
        Min.X <= other.Max.X && Max.X >= other.Min.X &&
        Min.Y <= other.Max.Y && Max.Y >= other.Min.Y &&
        Min.Z <= other.Max.Z && Max.Z >= other.Min.Z;
}

/// <summary>
/// Static broad phase. Query returns candidate indices into the original array.
/// Callers perform the exact surface, segment or overlap test.
/// </summary>
public sealed class StaticBvh
{
    // Same stackless, depth-first layout as PAL4's TriangleMesh. A missed
    // node jumps past both children, with no per-query allocations.
    private readonly record struct Node(Bounds3 Box, int Skip, int Start, int Count);
    private readonly Node[] _nodes;
    private readonly int[] _order;

    public StaticBvh(IReadOnlyList<Bounds3> bounds)
    {
        _order = Enumerable.Range(0, bounds.Count).ToArray();
        var nodes = new List<Node>();
        var centers = new float[bounds.Count];
        if (bounds.Count != 0) Build(0, bounds.Count);
        _nodes = nodes.ToArray();

        void Build(int start, int count)
        {
            Bounds3 box = bounds[_order[start]];
            int end = start + count;
            for (int i = start + 1; i < end; i++)
            {
                var b = bounds[_order[i]];
                box = box.Include(b.Min).Include(b.Max);
            }
            if (count <= 8)
            {
                nodes.Add(new Node(box, nodes.Count + 1, start, count));
                return;
            }

            Vector3 size = box.Max - box.Min;
            int axis = size.X >= size.Y && size.X >= size.Z ? 0 : size.Y > size.Z ? 1 : 2;
            for (int i = start; i < end; i++)
            {
                var b = bounds[_order[i]];
                centers[i] = (axis == 0 ? b.Min.X : axis == 1 ? b.Min.Y : b.Min.Z) * 0.5f +
                             (axis == 0 ? b.Max.X : axis == 1 ? b.Max.Y : b.Max.Z) * 0.5f;
            }
            Array.Sort(centers, _order, start, count);
            int index = nodes.Count;
            nodes.Add(default);
            int left = count / 2;
            Build(start, left);
            Build(start + left, count - left);
            nodes[index] = new Node(box, nodes.Count, 0, 0);
        }
    }

    public Candidates Query(Bounds3 bounds) => new(this, bounds);

    public struct Candidates
    {
        private readonly StaticBvh _tree;
        private readonly Bounds3 _bounds;
        private int _node, _next, _end;

        internal Candidates(StaticBvh tree, Bounds3 bounds)
        {
            _tree = tree;
            _bounds = bounds;
        }

        public readonly Candidates GetEnumerator() => this;
        public readonly int Current => _tree._order[_next - 1];

        public bool MoveNext()
        {
            while (_next == _end)
            {
                if (_node >= _tree._nodes.Length) return false;
                ref readonly Node node = ref _tree._nodes[_node];
                if (!node.Box.Overlaps(_bounds))
                {
                    _node = node.Skip;
                    continue;
                }
                _node++;
                _next = node.Start;
                _end = _next + node.Count;
            }
            _next++;
            return true;
        }
    }
}
