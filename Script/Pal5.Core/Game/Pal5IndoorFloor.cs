namespace Pal5.Core.Game;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Pal4.Core.Formats;
using Pal5.Core.Formats;

/// <summary>Upward-facing support surfaces in RenderWare collision hulls.</summary>
internal sealed class Pal5IndoorFloor
{
    private readonly record struct Face(Vector3 Origin, Vector3 B, Vector3 C, float InverseArea);
    private readonly List<Face> _faces = new();

    public static Pal5IndoorFloor? Load(Pal5GameData data, Pal5NodFile nodes)
    {
        var floor = new Pal5IndoorFloor();
        foreach (var node in nodes.Nodes)
        {
            string? path = data.FindAsset(node.AssetId)?.NormalizedPath;
            if (path == null || (!path.Contains("/shinei/", StringComparison.OrdinalIgnoreCase) &&
                !path.EndsWith("_matou.dff", StringComparison.OrdinalIgnoreCase))) continue;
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
                        floor._faces.Add(new Face(a, b, c, -1f / normal.Y));
                    }
                }
            }
            catch (InvalidDataException error)
            {
                Console.WriteLine($"[PAL5] skipped indoor hull {node.AssetId}: {error.Message}");
            }
        }
        return floor._faces.Count > 0 ? floor : null;
    }

    public float? Sample(float x, float z)
    {
        // A bed or a raised platform may overlap a lower floor at the same XZ.
        float? height = null;
        foreach (var face in _faces)
        {
            float dx = x - face.Origin.X, dz = z - face.Origin.Z;
            float u = (dx * face.C.Z - dz * face.C.X) * face.InverseArea;
            float v = (dz * face.B.X - dx * face.B.Z) * face.InverseArea;
            if (u < -0.00001f || v < -0.00001f || u + v > 1.00001f) continue;
            float y = face.Origin.Y + face.B.Y * u + face.C.Y * v;
            if (float.IsFinite(y) && (!height.HasValue || y > height.Value)) height = y;
        }
        return height;
    }
}
