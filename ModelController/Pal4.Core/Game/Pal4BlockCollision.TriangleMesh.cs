namespace Pal4.Core.Game
{
    using System;
    using System.Collections.Generic;
    using System.Numerics;

    internal sealed partial class Pal4BlockCollision
    {
        private readonly record struct Bounds(Vector3 Min, Vector3 Max)
        {
            public bool Overlaps(in Bounds other) =>
                !(Max.X < other.Min.X || Min.X > other.Max.X ||
                  Max.Y < other.Min.Y || Min.Y > other.Max.Y ||
                  Max.Z < other.Min.Z || Min.Z > other.Max.Z);

            public Bounds Union(in Bounds other) =>
                new(Vector3.Min(Min, other.Min), Vector3.Max(Max, other.Max));
        }

        private readonly struct Segment
        {
            public readonly Vector3 Origin;
            public readonly Vector3 Displacement;
            public readonly Bounds Box;

            public Segment(Vector3 origin, Vector3 displacement)
            {
                Origin = origin;
                Displacement = displacement;
                Vector3 end = origin + displacement;
                Box = new Bounds(Vector3.Min(origin, end), Vector3.Max(origin, end));
            }
        }

        private sealed class TriangleMesh
        {
            private const int LeafSize = 8;

            // Depth-first order makes an entire subtree skippable by jumping to Skip.
            private readonly record struct Node(Bounds Box, int Skip, int Start, int Count);

            private readonly Node[] _nodes;
            private readonly int[] _order;

            public Triangle[] Triangles { get; }

            public TriangleMesh(List<Triangle> triangles)
            {
                Triangles = triangles.ToArray();
                _order = new int[Triangles.Length];
                for (int i = 0; i < _order.Length; i++) _order[i] = i;

                var nodes = new List<Node>();
                if (_order.Length > 0) Build(nodes, new float[_order.Length], 0, _order.Length);
                _nodes = nodes.ToArray();
            }

            public float FindHit(Vector3 origin, Vector3 displacement, bool stopAtFirstHit = false)
            {
                var segment = new Segment(origin, displacement);
                float nearest = float.PositiveInfinity;
                for (int i = 0; i < _nodes.Length;)
                {
                    ref readonly Node node = ref _nodes[i];
                    if (!node.Box.Overlaps(segment.Box))
                    {
                        i = node.Skip;
                        continue;
                    }

                    int end = node.Start + node.Count;
                    for (int j = node.Start; j < end; j++)
                    {
                        ref readonly Triangle triangle = ref Triangles[_order[j]];
                        if (!triangle.TryHit(segment, out float hit)) continue;
                        if (stopAtFirstHit) return hit;
                        if (hit < nearest) nearest = hit;
                    }
                    i++;
                }
                return nearest;
            }

            private void Build(List<Node> nodes, float[] centers, int start, int count)
            {
                Bounds box = Triangles[_order[start]].Box;
                int end = start + count;
                for (int i = start + 1; i < end; i++) box = box.Union(Triangles[_order[i]].Box);

                if (count <= LeafSize)
                {
                    nodes.Add(new Node(box, nodes.Count + 1, start, count));
                    return;
                }

                Vector3 size = box.Max - box.Min;
                int axis = size.X >= size.Y && size.X >= size.Z ? 0 : size.Y >= size.Z ? 1 : 2;
                for (int i = start; i < end; i++)
                {
                    Bounds triangleBox = Triangles[_order[i]].Box;
                    centers[i] = Pal.Compat.MathUtil.V3(triangleBox.Min, axis) * 0.5f + Pal.Compat.MathUtil.V3(triangleBox.Max, axis) * 0.5f;
                }
                Array.Sort(centers, _order, start, count);

                int nodeIndex = nodes.Count;
                nodes.Add(default);
                int leftCount = count / 2;
                Build(nodes, centers, start, leftCount);
                Build(nodes, centers, start + leftCount, count - leftCount);
                nodes[nodeIndex] = new Node(box, nodes.Count, 0, 0);
            }
        }
    }
}
