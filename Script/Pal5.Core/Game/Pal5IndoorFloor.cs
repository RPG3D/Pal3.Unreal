namespace Pal5.Core.Game;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Pal.SceneRuntime;
using Pal4.Core.Formats;
using Pal5.Core.Formats;

/// <summary>Upward-facing support surfaces in RenderWare collision hulls.</summary>
internal sealed class Pal5IndoorFloor
{
    private readonly record struct Face(Vector3 Origin, Vector3 B, Vector3 C, float InverseArea);
    private readonly Face[] _faces;
    private readonly StaticBvh _index;
    private const float Epsilon = 0.00001f;

    private Pal5IndoorFloor(List<Face> faces)
    {
        _faces = faces.ToArray();
        _index = new StaticBvh(_faces.Select(face =>
        {
            var box = Bounds3.Between(face.Origin, face.Origin + face.B).Include(face.Origin + face.C);
            // The original barycentric test accepts points just outside an edge.
            // Expand in world space so the BVH never clips that tolerance.
            var margin = 3 * Epsilon * (Vector3.Abs(face.B) + Vector3.Abs(face.C)) + new Vector3(0.001f);
            return new Bounds3(box.Min - margin, box.Max + margin);
        }).ToArray());
    }

    public static Pal5IndoorFloor? Load(Pal5GameData data, Pal5NodFile nodes)
    {
        return ReadHulls(data, nodes.Nodes.Where(node =>
        {
            string? path = data.FindAsset(node.AssetId)?.NormalizedPath;
            return path != null && (path.Contains("/shinei/", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith("_matou.dff", StringComparison.OrdinalIgnoreCase));
        }));
    }

    // Lua can place a building as a movable NPC. Store its hull in model
    // space, so hiding, turning or moving the object needs no rebuild.
    public static Pal5IndoorFloor? LoadLocal(Pal5GameData data, uint assetId) =>
        ReadHulls(data, [new Pal5Node { AssetId = assetId, Scale = Vector3.One }]);

    private static Pal5IndoorFloor? ReadHulls(Pal5GameData data, IEnumerable<Pal5Node> nodes)
    {
        var faces = new List<Face>();
        foreach (var node in nodes)
        {
            try
            {
                var bytes = data.LoadModel(node.AssetId, out _);
                if (bytes == null) continue;
                var clumps = DffReader.Read(bytes);
                Vector3 root = clumps.Count == 1 && clumps[0].Frames.Count > 0
                    ? Pal5DffUtil.Vector(clumps[0].Frames[0].Position) : Vector3.Zero;
                var placement = Pal5DffUtil.NodeMatrix(node.Position, node.Scale, node.RotationDegrees, root);
                foreach (var clump in clumps)
                foreach (var atomic in clump.Atomics)
                {
                    var mesh = clump.Geometries[atomic.Geometry];
                    if (!mesh.UserData.Any(a => a.Strings.Any(n => n.StartsWith("[^]", StringComparison.Ordinal))))
                        continue;
                    var world = Pal5DffUtil.FrameWorld(clump.Frames, atomic.Frame) * placement;
                    var vertices = mesh.Vertices.Select(v => Vector3.Transform(Pal5DffUtil.Vector(v), world)).ToArray();
                    foreach (var (i, j, k, _) in mesh.Triangles)
                    {
                        if (i >= vertices.Length || j >= vertices.Length || k >= vertices.Length) continue;
                        Vector3 a = vertices[i], b = vertices[j] - a, c = vertices[k] - a;
                        var normal = Vector3.Cross(b, c);
                        // Reject vertical walls, steep sides and downward-facing undersides.
                        if (normal.Y <= 0.001f || normal.Y * normal.Y < 0.5f * normal.LengthSquared()) continue;
                        faces.Add(new Face(a, b, c, -1f / normal.Y));
                    }
                }
            }
            catch (InvalidDataException error)
            {
                Console.WriteLine($"[PAL5] skipped support hull {node.AssetId}: {error.Message}");
            }
        }
        return faces.Count > 0 ? new Pal5IndoorFloor(faces) : null;
    }

    public float? Sample(float x, float z, float ceiling = float.PositiveInfinity)
    {
        // A bed or a raised platform may overlap a lower floor at the same XZ.
        float? height = null;
        var column = new Bounds3(new(x, float.MinValue, z), new(x, float.MaxValue, z));
        foreach (int index in _index.Query(column))
        {
            ref readonly var face = ref _faces[index];
            float dx = x - face.Origin.X, dz = z - face.Origin.Z;
            float u = (dx * face.C.Z - dz * face.C.X) * face.InverseArea;
            float v = (dz * face.B.X - dx * face.B.Z) * face.InverseArea;
            if (u < -Epsilon || v < -Epsilon || u + v > 1 + Epsilon) continue;
            float y = face.Origin.Y + face.B.Y * u + face.C.Y * v;
            if (float.IsFinite(y) && y <= ceiling && (!height.HasValue || y > height.Value)) height = y;
        }
        return height;
    }
}
