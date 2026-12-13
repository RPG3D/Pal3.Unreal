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
        CheckWallSlide();
        Pal5GameData data = Pal5GameData.Load(path);
        if (data.Profile == Pal5Profile.Original) CheckQinghe(data);
        int blocks = 0, old = 0, records = 0, samples = 0;
        int singleMaterial = 0, matching = 0;
        foreach (string file in Directory.EnumerateFiles(Path.Combine(data.Vfs.Root, "Map"), "*",
                     SearchOption.AllDirectories))
        {
            if (!file.EndsWith(".ctr", StringComparison.OrdinalIgnoreCase)) continue;
            var raw = File.ReadAllBytes(file);
            if (raw.Length >= 16 && BitConverter.ToUInt32(raw, 4) == 7) { old++; continue; }
            var ctr = Pal5CtrFile.Read(raw);
            records += ctr.Leaves.Sum(leaf => leaf.Triangles.Length);
            var terrain = Pal5TerrainFile.Read(File.ReadAllBytes(Path.ChangeExtension(file, ".mp")));
            var grid = ctr.SurfaceGrid();
            foreach (var leaf in ctr.Leaves)
            {
                if (leaf.SurfaceCodes.Length == 0) continue;
                var patch = terrain.Patches[leaf.PatchRow * 16 + leaf.PatchColumn];
                int code = -1;
                foreach (int id in patch.TextureTable)
                {
                    if (id < 0) continue;
                    int material = data.Config.TerrainMaterial(id);
                    if (material < 0 || code >= 0 && code != material) { code = -1; break; }
                    code = material;
                }
                if (code < 0) continue;
                singleMaterial++;
                int offset = (int)(leaf.TileZ * 8 * 256 + leaf.TileX * 8);
                bool matches = true;
                for (int row = 0; row < 8; ++row)
                    matches &= !grid.Slice(offset + row * 256, 8).ContainsAnyExcept((byte)code);
                if (matches) matching++;
            }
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
            if (id == 1065) CheckStreet(scene);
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
        Console.WriteLine($"CTR single-material leaf agreement: {matching}/{singleMaterial}");
        Console.WriteLine($"Spatial checks passed: v8={blocks} v7Skipped={old} faceRecords={records} terrainSamples={samples}");
        return 0;
    }

    private static void CheckWallSlide()
    {
        static Triangle3[] Panel(Vector3 a, Vector3 b, float height)
        {
            Vector3 up = Vector3.UnitY * height;
            return [new(a, b, a + up), new(b, b + up, a + up)];
        }
        var wall = Panel(new(0, 0, -50), new(0, 0, 50), 60);
        var mesh = new TriangleMesh(wall);
        Vector2 Move(Vector2 p, Vector2 delta) => mesh.Slide(p, delta, 9, 10, 42, _ => true);
        var front = Move(new(-20, 0), new(100, 0));
        Check(front.X is > -9.1f and <= -9, "thin wall sweep");
        Check(Move(new(20, 0), new(-100, 0)).X >= 9, "two-sided wall");
        Check(Move(front, new(5, 0)) == front, "resting contact");
        Check(Move(new(-5, 0), new(-10, 0)).X == -15, "escape overlap");
        Check(Move(new(-5, 0), new(10, 0)).X <= -5, "do not deepen overlap");
        var slide = Move(new(-20, -20), new(40, 40));
        Check(slide.X <= -9 && slide.Y > 19.9f, "slide across triangle seam");
        Check(Move(new(-20, 58), new(23, 0)).X < 3, "rounded wall end");
        Check(Move(new(-20, 60), new(40, 0)).X == 20, "pass beyond wall end");
        mesh = new TriangleMesh(wall.Concat(Panel(new(-50, 0, 0), new(0, 0, 0), 60)));
        var corner = Move(new(-25, -25), new(60, 60));
        Check(corner.X <= -9 && corner.Y <= -9, "inside corner");
        mesh = new TriangleMesh(Panel(new(0, 0, -50), new(0, 0, 50), 8)
            .Concat(Panel(new(0, 45, -50), new(0, 45, 50), 60)));
        Check(Move(new(-20, 0), new(40, 0)).X == 20, "step and overhead clearance");
    }

    private static void CheckQinghe(Pal5GameData data)
    {
        var actors = new Pal5ScriptContext(data);
        actors.MapChangeNoScript(1, 5);
        actors.NpcCreate(3519, 62, 5065, 5076);
        var elder = actors.Npcs[62];
        Check(Math.Abs(elder.Position.Y - 244.4f) < 0.2f, "bridge vs riverbed");
        actors.NpcMoveTo(62, 5205, 5098, run: false);
        for (int i = 0; i < 90 && !actors.NpcAt(62, 5205, null, 5098); i++)
        {
            actors.Update(1f / 30);
            Check(elder.Position.Y >= 209.9f, "bridge crossing");
        }
        actors.NpcStop(62);
        Check(actors.NpcAt(62, 5205, null, 5098) && Math.Abs(elder.Position.Y - 210) < 0.1f,
            "elder at conversation stop");
        actors.MapChangeNoScript(1, 6);
        var scene = actors.Scene!;
        foreach (int x in new[] { 1550, 1599, 1617, 1750, 1805 })
            Check(Math.Abs(scene.ActorHeightAt(x, 2631) - 131.36f) < 0.2f, $"Tang entrance {x}");
        var planes = scene.Env!.WaterPlanes;
        Check(planes.Length == 2, "Tang water count");
        var plane = planes[0];
        var water = Pal4.Core.Formats.DffReader.Read(data.LoadModel(plane.ModelId, out _)!)[0];
        var root = Pal5DffUtil.Vector(water.Frames[0].Position);
        var frame = Pal5DffUtil.FrameWorld(water.Frames, water.Atomics[0].Frame);
        var transform = frame * plane.Transform(root);
        var vertices = water.Geometries[0].Vertices
            .Select(p => Vector3.Transform(Pal5DffUtil.Vector(p), transform) - plane.Position);
        // Upper bound stored in the original ENV record, independent of this transform.
        Check(Vector3.Distance(vertices.Aggregate(Vector3.Max), new(2248.51f, 75.65f, 2089.24f)) < 0.05f,
            "Tang water extent and slope");
    }

    private static void CheckStreet(Pal5Scene scene)
    {
        // jz_mingzhou_qiang01, a real building barrier on the former shortcut.
        var start = new Vector3(5100, 330, 3450);
        Check(scene.CollisionMesh.Trace(start + Vector3.UnitY * 25, new(5100, 355, 3300), out var wall)
            && (wall.Surface & 65535) == 4, "Mingzhou wall fixture");
        foreach (int hz in new[] { 10, 30, 60, 90, 120 })
        {
            Vector3 p = start;
            for (int i = 0; i < hz; i++) p = scene.MoveAndSlide(p, new Vector2(-30, -100) / hz);
            Check(Math.Abs(p.Z - wall.Position.Z - 9) < 0.1f && Math.Abs(p.X - 5070) < 0.2f,
                $"Mingzhou slide at {hz} Hz: {p}");
            // The first stair rises above an MP patch which stays flat at 330.
            p = new Vector3(5080, 330, 3650);
            for (int i = 0; i < 2 * hz; i++) p = scene.MoveAndSlide(p, new Vector2(-120, 0) / hz);
            Check(Math.Abs(p.X - 4840) < 0.2f && Math.Abs(p.Y - 425) < 2, $"upstairs {hz} Hz: {p}");
            for (int i = 0; i < 2 * hz; i++) p = scene.MoveAndSlide(p, new Vector2(120, 0) / hz);
            Check(Vector3.Distance(p, new(5080, 330, 3650)) < 0.3f, $"downstairs {hz} Hz: {p}");
        }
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
