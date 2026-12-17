using System.Globalization;
using System.Numerics;
using Pal4.Core.Formats;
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
        CheckFollowCamera();
        CheckEffectSampling();
        CheckWallSlide();
        Pal5GameData data = Pal5GameData.Load(path);
        if (data.Profile == Pal5Profile.Original)
        {
            CheckQinghe(data);
            CheckDecks(data);
            CheckPalaceMesh(data);
            var butterflies = Pal5ButterflyGroup.Build(data, Pal5Scene.Load(data, 14).Nod.Nodes);
            var group = butterflies.First(g => g.GuideCount > 0);
            bool animated = false;
            for (int i = 0; i < group.Count; ++i)
            {
                var start = group.Sample(i, 0);
                var later = group.Sample(i, .35f);
                Check(start.WorldVertex(0) == group.Sample(i, 0).WorldVertex(0), "deterministic wing pose");
                animated |= start.Guided && start.Offset != later.Offset && start.WorldVertex(0) != later.WorldVertex(0);
            }
            Check(animated, "Cangmu butterfly guide motion");
        }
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
        // The 142-unit route takes 3.55 s at the retail walk speed of 40.
        for (int i = 0; i < 120 && !actors.NpcAt(62, 5205, null, 5098); i++)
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

    private static void CheckEffectSampling()
    {
        var root = new Pal5EffectDefinition { Duration = 3 };
        var child = new Pal5EffectDefinition();
        root.Components.Add(new() { Kind = 3, Id = 2, Delay = .25f, Offset = Vector3.UnitZ });
        root.Components.Add(root.Components[0]);
        child.Components.Add(new() { Kind = 3, Id = 1 });
        child.Components.Add(new()
        {
            Kind = 1, Id = 99, Delay = .25f, Life = 5, InitialColor = Vector4.One,
            InitialScale = Vector3.One, ScaleStatic = true,
            FinalKeyframe = new() { Time = 2, Position = new(0, 2, 0) },
            Keyframes = { new() { Time = 1, Color = Vector4.Zero, Position = Vector3.UnitY } }
        });
        var effect = new Pal5EffectTimeline(1, id => id == 1 ? root : child);
        Check(effect.Entries.Count == 2 && effect.End == 3, "repeated siblings, cycle and parent lifetime");
        Check(!effect.TrySample(0, default, 0, 1, out _), "nested delay");
        effect.Advance(1);
        Check(effect.TrySample(0, new(10, 0, 0), 90, 2, out var pose) &&
              Vector3.Distance(pose.Position, new(12, 1, 0)) < .001f && pose.Tint == new Vector4(.5f) &&
              pose.Scale == new Vector3(2) && pose.Rotation.Z == 90, "keyframe and parent pose");
        Check(!effect.Advance(2) && !effect.TrySample(1, default, 0, 1, out _), "effect expires");
        var weather = new Pal5Weather();
        weather.Reset(1, 999);
        Check(weather.Count == 800 && weather.Advance(0, 1) && weather[0].Y == 900 &&
              !weather.Advance(.01f, 1), "rain recycling and cadence");
        weather.Reset(2, 1);
        Check(weather.Advance(0, 1) && weather[0].Y == -306, "snow restart");
        weather.Reset(0, 1);
        Check(weather.Count == 0 && !weather.Advance(1, 1), "clear weather");
        var node = new Pal5Node { Id = 100, Scale = new(2) };
        var spray = new Pal5Spray(Matrix4x4.Identity, Vector3.One, 2, 3, 1, 5, 0, 1, 4, 8, 1, "spray");
        var batch = Pal5Spray.Sample(node, [spray], Matrix4x4.Identity).ToArray();
        Check(batch.Length == 2 && batch[0].Speed == 10 && batch[0] != batch[1] &&
              batch.SequenceEqual(Pal5Spray.Sample(node, [spray], Matrix4x4.Identity)), "seeded spray");
    }

    private static void CheckFollowCamera()
    {
        var camera = new Pal5FollowCamera();
        var scene = new Pal5Scene();
        camera.AddCanopy(new(0, 24, 50), 8);
        camera.BuildIndex();
        Vector3 Resolve(float x)
        {
            Vector3 eye = new(x, 24, 100), look = new(x, 24, 0);
            camera.ResolveCamera(new(x, 0, 0), scene, 0.1f, ref eye, ref look);
            return eye;
        }
        var near = Resolve(0);
        Check(Math.Abs(camera.ClearArm - 0.34f) < 0.001f && near.Z is > 34 and < 100, "canopy retract");
        Check(Resolve(100).Z == near.Z, "obstruction hold");
        for (int i = 0; i < 10; i++) Resolve(100);
        Check(camera.CameraArm > near.Z / 100 && camera.CameraArm < 1, "slow camera return");
        camera.Clear();
        Check(Resolve(0).Z == 100, "clear camera on scene change");
    }

    private static void CheckPalaceMesh(Pal5GameData data)
    {
        byte[] bytes = data.LoadModel(3029, out string path) ?? throw new InvalidDataException("Missing ruined palace");
        int triangles = 0;
        foreach (var clump in DffReader.Read(bytes))
        foreach (var atomic in clump.Atomics)
        {
            var geometry = clump.Geometries[atomic.Geometry];
            if (geometry.TexCoords.Count == 0) continue;
            var transform = Pal5DffUtil.FrameWorld(clump.Frames, atomic.Frame);
            int expected = geometry.Triangles.Count(t => t.Material < geometry.Materials.Count);
            var parts = Pal5StaticGeometry.BuildSections(bytes, geometry, transform, new()).ToList();
            Check(parts.Sum(p => p.Triangles.Length) == 3 * expected, $"triangle coverage {path}");
            foreach (var part in parts)
            {
                Check(part.Positions.Length == part.Normals.Length && part.Normals.All(n => float.IsFinite(n.LengthSquared())),
                    $"nonfinite normal {path} geometry {atomic.Geometry}");
                triangles += part.Triangles.Length / 3;
            }
        }
        Check(triangles >= 34254, "ruined palace geometry missing");
    }

    private static void CheckDecks(Pal5GameData data)
    {
        (int Map, float X, float Z, float Y)[] probes =
        [
            (47, 3425, 510, 2824.95f), (50, 4855, 983, 3383.8f),
            (41, 2931, 1595, 682.41f), (45, 2522, 2773, 53.54f),
            (23, 4390, 565, 657.58f), (13, 3090, 1653, 1323.08f),
            (17, 2988, 2761, 731.68f), (17, 2823, 2022, 1925.53f)
        ];
        foreach (var (map, x, z, y) in probes)
        {
            var scene = Pal5Scene.Load(data, map);
            float actual = scene.ActorHeightAt(x, z);
            Check(scene.WalkGrid == null && Math.Abs(actual - y) < 1, $"CTR deck {map}: {actual}");
            Check(scene.ActorHeightAt(x, z, scene.HeightAt(x, z)) < y - 10, $"step jumped onto deck {map}");
        }
        Check(Pal5ActorModel.YawOffsetDegrees(data.RoleIndex.Find(510)!.NormalizedPath) == 180 &&
              Pal5ActorModel.YawOffsetDegrees("other/010.dff") == 0, "guard model orientation");
        // m002_6: presentation offsets must never leak into Lua facing vectors.
        var actors = new Pal5ScriptContext(data);
        actors.NpcCreate(3010, 64, 3720, 2761);
        actors.NpcCreate(3013, 65, 3675, 2757);
        actors.NpcCreate(3014, 66, 3726, 2726);
        actors.NpcCreate(3010, 74, 3749, 2746);
        actors.NpcCreate(3010, 76, 3689, 2728);
        actors.NpcCreate(3010, 77, 3666, 2732);
        foreach (var (a, b) in new[] { (64, 65), (66, 77), (74, 76) })
        {
            actors.NpcTurnToNpc(a, b);
            actors.NpcTurnToNpc(b, a);
            for (int i = 0; i < 31; i++) actors.Update(1f / 30);
            var delta = actors.Npcs[b].Position - actors.Npcs[a].Position;
            var axis = Vector2.Normalize(new(delta.X, delta.Z));
            Check(Vector2.Dot(axis, actors.Npcs[a].Facing) > 0.999f &&
                  Vector2.Dot(axis, actors.Npcs[b].Facing) < -0.999f, $"guard turn {a}/{b}");
        }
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
