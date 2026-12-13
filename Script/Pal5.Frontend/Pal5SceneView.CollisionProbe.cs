namespace ManagedSharpDemo;

using System.Globalization;
using System.Numerics;
using Pal5.Core.Game;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeAssets;

internal sealed partial class Pal5SceneView
{
    // Diagnostic only. Build a temporary query-only body from original CTR
    // faces, query it synchronously, and remove it before gameplay resumes.
    public string ProbeCollision(Pal5Scene scene, string argument)
    {
        var parts = argument.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
        Span<float> values = stackalloc float[6];
        const string usage = "usage: ctr-probe x y z x2 y2 z2";
        if (parts.Length != values.Length) return usage;
        for (int i = 0; i < values.Length; ++i)
            if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i])
                || !float.IsFinite(values[i])) return usage;
        var from = new Vector3(values[0], values[1], values[2]);
        var to = new Vector3(values[3], values[4], values[5]);
        if (from == to) return usage;

        var points = new List<FVector>();
        var indices = new List<int>();
        var ids = new Dictionary<Vector3, int>();
        foreach (var face in scene.Blocks.SelectMany(b => b.Ctr?.ExplicitFaces() ?? []).Distinct())
        {
            Add(face.A);
            Add(face.B);
            Add(face.C);
        }
        if (indices.Count == 0) return "no explicit CTR faces";

        var body = URuntimeStaticMeshLibrary.AttachQueryMesh(_owner, points, indices);
        if (body == null) return "failed to build query mesh";
        try
        {
            var start = Pal5ToUnreal(from.X, from.Y, from.Z);
            var end = Pal5ToUnreal(to.X, to.Y, to.Z);
            bool found = body.LineTraceComponent(start, end, true, false, false,
                out var location, out _, out _, out _);
            bool reference = scene.CollisionMesh.Trace(from, to, out var hit);
            var point = new Vector3((float)-location.Y, (float)location.Z, (float)location.X);
            string comparison = found && reference
                ? $"point={point} delta={Vector3.Distance(point, hit.Position):F4}" : "";
            return $"triangles={indices.Count / 3} chaos={found} bvh={reference} {comparison}";
        }
        finally
        {
            body.DestroyComponent(_owner);
        }

        void Add(Vector3 p)
        {
            if (!ids.TryGetValue(p, out int i))
            {
                ids.Add(p, i = points.Count);
                points.Add(Pal5ToUnreal(p.X, p.Y, p.Z));
            }
            indices.Add(i);
        }
    }
}
