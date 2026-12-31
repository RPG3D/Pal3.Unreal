using System.Numerics;
using Pal.Rendering;
using Pal.Rendering.NullRhi;
using Pal3.Core.DataReader.Cvd;
using Pal3.Core.Primitives;
using Pal3.Rendering;
using Pal5.Core.Formats;
using Pal5.Rendering;

internal static class MotionChecks
{
    private static CvdFile Clip(bool deform)
    {
        CvdVertex[] Triangle(float offset, float u) =>
        [
            new() { GameBoxPosition = new(offset, 0, 0), GameBoxNormal = new(0, 0, 1), Uv = new(u, .5f) },
            new() { GameBoxPosition = new(20 + offset, 0, 0), GameBoxNormal = new(0, 0, 1) },
            new() { GameBoxPosition = new(offset, 0, 20), GameBoxNormal = new(0, 0, 1) }
        ];
        var mesh = new CvdMeshSection
        {
            Material = new GameBoxMaterial { TextureFileNames = ["gate"] },
            FrameVertices = [Triangle(0, 0), Triangle(deform ? 40 : 0, 1)],
            GameBoxTriangles = [0, 1, 2]
        };
        var part = new CvdGeometryNode
        {
            IsGeometryNode = true, Scale = 1, Children = [],
            Mesh = new CvdMesh { MeshSections = [mesh], AnimationTimeKeys = [0, 2] },
            PositionKeyInfos = [new() { GameBoxPosition = new(20, -60, 40) }]
        };
        return new CvdFile(2, [new CvdGeometryNode { Children = [part] }]);
    }

    public static void Run(Action<bool, string> check)
    {
        var changes = new List<InstanceChange>();
        var bindings = new InstanceBindings<int>((_, c) => changes.Add(c));
        var instances = bindings.Instances;
        bindings.Bind(0);
        var player = new Pal3CvdPlayer(Clip(true));
        player.Bind(instances);
        player.Play(instances);
        instances.Flush();
        var part = player.Sections.Single();
        var first = part.Mesh.Positions[0];
        check(first == new Vector3(1, 2, 3) && part.Mesh.Normals[0] == Vector3.UnitY &&
            part.Mesh.View.CopyIndices(true).SequenceEqual([0, 1, 2]), "CVD axis conversion and winding");
        player.Tick(instances, 1);
        check(instances.Flush() == 1 && part.Mesh.Positions[0] == first + Vector3.UnitX &&
            part.Mesh.Uv[0] == new Vector2(.5f, .5f) &&
            changes.Last().Channels == (MeshChannels.Position | MeshChannels.Uv), "CVD interpolates only changing streams");
        player.Tick(instances, 0);
        check(instances.Flush() == 0, "a paused clip does not submit geometry");
        player.Tick(instances, 10);
        instances.Flush();
        check(!player.Playing && player.Time == 2 && part.Mesh.Positions[0] == first + Vector3.UnitX * 2,
            "opening holds the last key even after a large time step");
        player.Play(instances, reverse: true);
        player.Tick(instances, 3);
        instances.Flush();
        check(!player.Playing && player.Time == 0 && part.Mesh.Positions[0] == first,
            "closing the same mechanism returns to the initial pose");
        var handle = changes.First().Handle;
        instances.SetGeometry(handle, part.Mesh, MeshChannels.Uv);
        instances.SetGeometry(handle, part.Mesh, MeshChannels.Normal);
        check(instances.Flush() == 1 && changes.Last().Channels == (MeshChannels.Normal | MeshChannels.Uv),
            "multiple updates to the same stream buffer merge per instance");
        int published = changes.Count;
        instances.SetGeometry(handle, part.Mesh, MeshChannels.All);
        instances.Destroy(handle);
        check(instances.Flush() == 1 && changes.Count == published &&
            !instances.SetGeometry(handle, part.Mesh, MeshChannels.Uv), "destroy cancels a pending vertex submission");
        bindings.Dispose();
        bindings.Dispose();

        var file = Clip(false);
        var clip = new Pal3CvdPlayer(file);
        var snapshot = RenderMesh.Capture(clip.Sections.Single().Mesh.View);
        var scene = new RenderScene([new(RenderLayer.Object, "gate",
            [new StaticDraw(snapshot, new RenderSurface("gate", "", Vector3.One, 1, false))])]);
        var playback = NullRhi.Execute(scene, frames: 5, fps: 2, advance: (world, frame, dt) =>
        {
            if (frame == 0)
            {
                clip.Bind(world);
                clip.Play(world, loop: true, speed: Pal3CvdPlayer.SceneSpeed);
            }
            clip.Tick(world, dt);
        }).Playback!;
        check(playback.Frames.Skip(1).All(f => f.Uvs == 1 && f.Positions + f.Normals + f.Transforms == 0) &&
            playback.IdleFrames == 0 && snapshot.Vertices[0].Uv.X == 0,
            "UV-only frames affect playback without modifying the captured mesh");
        check(Math.Abs(clip.Time - .4f) < 1e-6f && playback.Frames[1].Fingerprint != playback.Frames[2].Fingerprint,
            "scene rate and UV values participate in the recording");
        var binding = new Pal3CvdBindings<int>(file, _ => 0, (_, _) => { });
        binding.Play(scenery: true);
        binding.Tick(11);
        check(Math.Abs(binding.Time - .2f) < .00001f, "scene loops preserve residual elapsed time");
        binding.Dispose();
        binding.Dispose();

        var rotor = new RotorModel { Pivot = new(0, 2, 0), DegreesPerSecond = 90,
            Keys = [(0, 0), (.5f, -MathF.PI / 4), (2, -MathF.PI)] };
        var motion = new Pal5RotorPlacement(new Pal5Node(), rotor, Matrix4x4.CreateTranslation(3, 0, 1));
        var pivot = new Vector3(3, 2, 1);
        var firstQuarter = Vector3.TransformNormal(Vector3.UnitZ, motion.Sample(.5));
        check(motion.Sample(0).Translation == pivot && motion.Sample(10).Translation == pivot &&
            Vector3.Distance(firstQuarter, Vector3.Normalize(Vector3.UnitY + Vector3.UnitZ)) < 1e-5f,
            "rotor keeps its pivot and follows nonuniform key timing in the authored direction");
        check(Vector3.Distance(Vector3.TransformNormal(Vector3.UnitZ, motion.Sample(2.5)), -firstQuarter) < 1e-5f &&
            motion.Sample(0) == motion.Sample(4), "second half-turn continues through the seam");
        var tilted = new Pal5RotorPlacement(new Pal5Node { Scale = new(1, 2, 3) }, rotor, Matrix4x4.Identity);
        check(!tilted.Spins && tilted.Sample(0) == tilted.Sample(1), "off-axis scaling keeps the static fallback");
        int writes = 0;
        var rotors = new Pal5Rotors<int>((_, _) => writes++);
        rotors.Attach(42, motion);
        rotors.Update(.5);
        rotors.Update(.5);
        rotors.Clear();
        rotors.Update(1);
        check(writes == 2, "rotors submit one change on motion, none when paused or unloaded");
    }
}
