using System.Globalization;
using System.Numerics;
using Pal.SceneRuntime;
using Pal5.Core.Formats;
using Pal5.Core.Game;

namespace Pal5.Cli;

internal static class Pal5SpatialChecks
{
    public static int Trace(string path, string[] args)
    {
        if (args.Length != 7) throw new ArgumentException("trace <mapId> x y z x2 y2 z2");
        float Read(int i) => float.Parse(args[i], CultureInfo.InvariantCulture);
        var from = new Vector3(Read(1), Read(2), Read(3));
        var to = new Vector3(Read(4), Read(5), Read(6));
        var scene = Pal5Scene.Load(Pal5GameData.Load(path), int.Parse(args[0], CultureInfo.InvariantCulture));
        var mesh = scene.CollisionMesh;
        Console.WriteLine($"{scene.Name} explicit CTR triangles={mesh.Count}");
        Console.WriteLine(mesh.Trace(from, to, out var hit)
            ? $"hit={hit.Position} normal={hit.Normal} fraction={hit.Fraction} kind={hit.Surface & 65535} tag={hit.Surface >> 16}"
            : "miss");
        return 0;
    }

    public static int Run(string path)
    {
        CheckIndex();
        Pal5GameData data = Pal5GameData.Load(path);
        int blocks = 0, old = 0, records = 0, samples = 0;
        foreach (string file in Directory.EnumerateFiles(Path.Combine(data.Vfs.Root, "Map"), "*",
                     SearchOption.AllDirectories))
        {
            if (!file.EndsWith(".ctr", StringComparison.OrdinalIgnoreCase)) continue;
            var raw = File.ReadAllBytes(file);
            if (raw.Length >= 16 && BitConverter.ToUInt32(raw, 4) == 7) { old++; continue; }
            var ctr = Pal5CtrFile.Read(raw);
            records += ctr.Leaves.Sum(leaf => leaf.Triangles.Length);
            blocks++;
        }
        Check(blocks > 0 && records > 0, "missing CTR data");

        int[] maps = data.Profile == Pal5Profile.Prequel ? [112, 1065, 9999] : [24, 14, 101];
        foreach (int id in maps)
        {
            var scene = Pal5Scene.Load(data, id);
            Check(scene.PatchCount > 0 && scene.Blocks.All(b => b.Ctr != null), $"map {id} incomplete");
            // Isolate the terrain so indoor platforms cannot mask a seam mismatch.
            var terrainOnly = new Pal5Scene { Blocks = scene.Blocks };
            var patches = scene.Blocks.SelectMany(b => b.Terrain.Patches).ToArray();
            foreach (var patch in patches)
            {
                const float size = Pal5TerrainFile.PatchWorldSize;
                Test(patch.MinX, patch.MinZ);
                Test(patch.MinX + size, patch.MinZ + size);
                Test(patch.MinX + size / 2, patch.MinZ + size / 2);
                Test(MathF.BitDecrement(patch.MinX), MathF.BitIncrement(patch.MinZ));
            }
            void Test(float x, float z)
            {
                float? expected = null;
                foreach (var b in scene.Blocks)
                    if ((expected = b.Terrain.HeightAt(x, z)) != null) break;
                bool found = terrainOnly.TryHeightAt(x, z, out var actual);
                Check(found == expected.HasValue && (!found || actual == expected), $"terrain {id} at {x},{z}");
                samples++;
            }

            var faces = scene.Blocks.SelectMany(b => b.Ctr!.ExplicitFaces()).Distinct().ToArray();
            var mesh = scene.CollisionMesh;
            Check(mesh.Count == faces.Length && faces.Length > 0, $"map {id} face count");
            if (id == 101)
            {
                // Independent coordinates from the indoor DFF regression.
                foreach (var (x, z, height) in new[] { (895, 801, 8.59f), (860, 788, 22.90f),
                             (2392, 860, 15.04f), (2428, 1147, 33.25f) })
                    Check(mesh.Trace(new(x, 200, z), new(x, -10, z), out var floor) &&
                          Math.Abs(floor.Position.Y - height) < 0.1f &&
                          Math.Abs(scene.HeightAt(x, z) - height) < 0.1f, $"CTR vs DFF at {x},{z}");
            }
            int hits = 0;
            for (int i = 0; i < faces.Length; i += Math.Max(1, faces.Length / 96))
            {
                var f = faces[i];
                var center = (f.A + f.B + f.C) / 3;
                var normal = Vector3.Cross(f.B - f.A, f.C - f.A);
                if (normal.LengthSquared() < 1e-6f) continue;
                var span = Vector3.Normalize(normal) * 50;
                var start = center + span;
                var end = center - span;
                float best = float.PositiveInfinity;
                foreach (var candidate in faces)
                    if (candidate.Intersect(start, end - start, out float t)) best = Math.Min(best, t);
                bool found = mesh.Trace(start, end, out var hit);
                Check(found == float.IsFinite(best) && (!found || hit.Fraction == best), $"trace {id} face {i}");
                if (found) hits++;
            }
            Check(hits > 0, $"map {id} no hits");
            Console.WriteLine($"{id} {scene.Name} patches={patches.Length} uniqueFaces={faces.Length} probesHit={hits}");
        }
        Console.WriteLine($"Spatial checks passed: v8={blocks} v7Skipped={old} faceRecords={records} terrainSamples={samples}");
        return 0;
    }

    private static void CheckIndex()
    {
        Check(CellCoord.At(-0.01f, -320, 320) == new CellCoord(-1, -1), "negative coordinates");
        var left = new Pal5TerrainPatch { MinX = -315, MinZ = -1 };
        var right = new Pal5TerrainPatch { MinX = 5, MinZ = -1 };
        var grid = new PatchGrid<Pal5TerrainPatch>([right, left], 320, p => new(p.MinX, p.MinZ));
        Check(grid.Find(5, 3) == right && grid.Find(4, 3) == left && grid.Find(326, 3) == null, "closed seam and gap");
        Check(!new TriangleMesh([]).Trace(Vector3.Zero, Vector3.One, out _), "empty tree");
        var mesh = new TriangleMesh(Enumerable.Range(1, 40).Select(y =>
            new Triangle3(new(0, y, 0), new(0, y, 2), new(2, y, 0), (uint)y)));
        Check(mesh.Trace(new(0.5f, 25.5f, 0.5f), new(0.5f, 0, 0.5f), out var hit) &&
            hit.Surface == 25 && hit.Position.Y == 25, "nearest floor below origin");
        Check(mesh.Trace(new(0.5f, 24, 0.5f), new(0.5f, 25, 0.5f), out hit) &&
            hit.Surface == 25, "ignore start, include endpoint");
        Check(!mesh.Trace(new(5, 60, 5), new(5, 0, 5), out _), "outside bounds");
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException($"Spatial check failed: {message}");
    }
}
