using System.Numerics;
using Pal.Rendering;
using Pal4.Core.Formats;
using Pal4.Core.Game;
using Pal4.Rendering;

internal static class PalRenderChecks
{
    private sealed class Recorder : IRenderBackend
    {
        public readonly List<StaticDraw> Draws = [];
        public readonly List<int> Boundaries = [];
        public void Submit(in StaticDraw draw) => Draws.Add(draw);
        public void EndLayer() => Boundaries.Add(Draws.Count);
    }

    private static bool Invalid(Action action)
    {
        try { action(); return false; }
        catch (InvalidDataException) { return true; }
    }

    private static void CheckTextureRows(Action<bool, string> check)
    {
        static bool Rejected(int width, int height, byte[] bytes)
        {
            try { _ = new RgbaTexture(width, height, bytes, false); return false; }
            catch (ArgumentException) { return true; }
        }
        check(Rejected(0, 1, []) && Rejected(int.MaxValue, int.MaxValue, []) &&
            Rejected(2, 2, new byte[15]) && Rejected(2, 2, new byte[20]),
            "RGBA rejects invalid sizes, incomplete pixels and extra bytes");

        byte[] source = Enumerable.Range(0, 24).Select(i => (byte)i).ToArray();
        var image = new RgbaTexture(2, 3, source, mipmaps: true, linear: true);
        var inverted = image.PixelsFor(TextureOrigin.BottomLeft);
        check(image.Mipmaps && image.Linear && ReferenceEquals(image.PixelsFor(TextureOrigin.TopLeft), source) &&
            inverted.SequenceEqual(source[16..].Concat(source[8..16]).Concat(source[..8])) && source[0] == 0,
            "RGBA changes row order without changing channels, color intent or the source buffer");
        var bottomUp = new RgbaTexture(2, 3, inverted, false, TextureOrigin.BottomLeft);
        check(ReferenceEquals(inverted, bottomUp.PixelsFor(TextureOrigin.BottomLeft)) &&
            bottomUp.PixelsFor(TextureOrigin.TopLeft).SequenceEqual(source),
            "RGBA top-down and bottom-up conversions are inverses");
        var slice = new ArraySegment<byte>(source, 4, 16);
        var rented = new RgbaTexture(2, 2, slice, false);
        check(rented.RowsFor(TextureOrigin.TopLeft).Equals(slice) &&
            rented.PixelsFor(TextureOrigin.TopLeft).SequenceEqual(source[4..20]) &&
            rented.PixelsFor(TextureOrigin.BottomLeft).SequenceEqual(source[12..20].Concat(source[4..12])),
            "RGBA borrowed buffers respect offset and length in both orientations");
    }

    public static void Run(Action<bool,string> check)
    {
        CheckTextureRows(check);
        RenderVertex Vertex(float x, float y) => new(new Vector3(x,y,2),new Vector3(0,3,0),
            new Vector2(.2f,.3f),new Vector2(-1,2));
        RenderVertex[] input = [Vertex(-1,0), Vertex(3,1), Vertex(2,-2)];
        check(Invalid(() => new RenderMesh([],[])) && Invalid(() => new RenderMesh(input,[0,1])) &&
              Invalid(() => new RenderMesh(input,[0,-1,1])) && Invalid(() => new RenderMesh(input,[0,1,3])),
              "render rejects empty, partial and out-of-range triangles");
        check(Invalid(() => new RenderMesh([Vertex(float.NaN,1)],[0,0,0])), "render rejects non-finite positions");
        var mesh = new RenderMesh(input,[0,1,2]);
        check(mesh.Min == new Vector3(-1,-2,2) && mesh.Max == new Vector3(3,1,2) &&
              mesh.Vertices[0].Normal == Vector3.UnitY,"render bounds and unit normals");
        var bad = new RenderVertex(Vector3.Zero,default,new Vector2(float.NaN, .8f),new Vector2(.6f,float.PositiveInfinity)).Sanitize();
        check(bad.Normal == Vector3.UnitY && bad.Uv == new Vector2(0,.8f) && bad.LightmapUv == new Vector2(.6f,0),
            "render handles degenerate normals and sanitizes UVs per component");
        var surface = Pal4StaticWorld.Surface(new("SHUI01","L0"), new(new Vector3(.9f,.7f,.1f),.6f), false);
        var sky = Pal4StaticWorld.Surface(new("sky","unused"),BspLightmapSettings.Default,true);
        check(surface.Resolve(false,false) == SurfaceMode.Opaque && surface.Resolve(true,false) == SurfaceMode.Cutout &&
            surface.Resolve(true,true) == SurfaceMode.Translucent && sky.Resolve(true,true) == SurfaceMode.Sky &&
            sky.Lightmap == "" && sky.LightmapInset(64,64) == default && surface.LightmapInset(0,64) == default,
            "render uses texture metadata, never a water filename heuristic");
        var inset = surface.LightmapInset(8,4);
        var view = new Pal4MeshView(mesh);
        var regular = view.Vertex(0,inset,false);
        var flipped = view.Vertex(0,inset,true);
        check(regular.LightmapUv == new Vector2(.0625f,.875f) && flipped.LightmapUv == new Vector2(.0625f,.125f) &&
            flipped.Uv == new Vector2(.2f,.7f) && regular.Uv == new Vector2(.2f,.3f), "half texel inset precedes V flip");
        check(view.CopyIndices(true).SequenceEqual([0,2,1]) && view.Indices.SequenceEqual([0,1,2]),"backend winding is isolated");
        var section = new BspDrawSection(new("mesh",""));
        section.Vertices.Add(new(new Vec3f(1,2,3),new Vec3f(0,1,0),default,default));
        section.Vertices.Add(new(new Vec3f(1,0,3),default,default,default));
        section.Vertices.Add(new(new Vec3f(2,0,3),default,default,default));
        section.Indices.AddRange([0,1,2]);
        var mirrored = new Pal4MeshView(section,Matrix4x4.CreateScale(-1,1,1));
        check(mirrored.Indices.SequenceEqual([0,2,1]) && mirrored.CopyIndices(true).SequenceEqual([0,1,2]) &&
              mirrored.Vertex(0,default,false).Position == new Vector3(-1,2,3), "local reflection composes with host winding");

        var scene = new RenderScene([
            new RenderBatch(RenderLayer.World,"block",[new StaticDraw(mesh,surface),new StaticDraw(mesh,surface)]),
            new RenderBatch(RenderLayer.Sky,"sky",[new StaticDraw(mesh,sky)])]);
        var sink = new Recorder();
        using (var interrupted = scene.BeginUpload(sink,true))
        {
            check(interrupted.Step() && interrupted.Done == 1 && interrupted.Total == 5, "one scheduled draw uses one step");
            interrupted.Dispose();
            check(!interrupted.Step() && sink.Draws.Count == 1 && sink.Boundaries.Count == 0,"cancel never flushes a partial layer");
        }
        var run = new Recorder();
        using var upload = scene.BeginUpload(run,true);
        while (upload.Step()) { }
        check(upload.Complete && !upload.Step() && run.Boundaries.SequenceEqual([2,3]) &&
            run.Draws.Select(d => d.Id).SequenceEqual([0,1,2]) && run.Draws[2].Layer == RenderLayer.Sky &&
            run.Draws.All(d => ReferenceEquals(d.Mesh, mesh)),
            "render keeps ordering, instance identity and mesh reuse after restart");
        int attempts = 0;
        using var failing = scene.BeginUpload(_ => { if (++attempts == 1) throw new InvalidDataException(); });
        check(Invalid(() => failing.Step()) && failing.Step() && failing.Step() && !failing.Step() && attempts == 3,
            "a failed draw cannot strand the upload cursor");

        string? root = Environment.GetEnvironmentVariable("PAL4_DATA_PATH");
        if (string.IsNullOrWhiteSpace(root)) return;
        if (Directory.Exists(Path.Combine(root,"gamedata"))) root = Path.Combine(root,"gamedata");
        foreach (var (archive,block) in new[]{ ("q03","XN03Y"), ("q01","Q01"), ("q08","Q08"), ("q03","XN03Y") })
        {
            using var assets = Pal4WorldAssets.Open(Path.Combine(root,"PALWorld",archive+".cpk"),$"{block}/{block}.bsp")
                ?? throw new InvalidDataException("Missing PAL4 fixture " + block);
            var plan = Pal4StaticWorld.Prepare(assets,true);
            var expected = assets.BuildSections().ToList();
            var boundaries = new List<int> {expected.Count};
            bool hasSky = false;
            foreach (var layer in assets.ReadBackgrounds())
            {
                hasSky |= layer.IsSky;
                expected.AddRange(layer.Sections);
                if (layer.Sections.Count > 0) boundaries.Add(expected.Count);
            }
            var record = new Recorder();
            using var cursor = plan.Scene.BeginUpload(record);
            while (cursor.Step()) { }
            check(cursor.Done == expected.Count && plan.HasSky == hasSky && plan.Fog == assets.ReadFog() &&
                record.Boundaries.SequenceEqual(boundaries), $"{block} layer order, counts, sky and fog");
            int repaired = 0;
            // The original uploaders sanitize each UV coordinate separately.
            // Q08 includes non-finite diffuse UVs with valid lightmap UVs.
            float Uv(float value)
            {
                if (float.IsFinite(value)) return value;
                repaired++;
                return 0;
            }
            bool same = expected.Count == record.Draws.Count;
            for (int i = 0; same && i < expected.Count; ++i)
            {
                var src = expected[i];
                var dst = record.Draws[i];
                same = dst.Id == i && dst.Surface.Diffuse == src.Material.Diffuse &&
                    dst.Surface.Lightmap == (dst.Surface.Sky ? "" : src.Material.Lightmap) &&
                    dst.Surface.Tint == assets.Lighting.Tint && dst.Surface.Brightness == assets.Lighting.Brightness &&
                    dst.Mesh.IndexList.SequenceEqual(src.Indices) && dst.Mesh.Vertices.Length == src.Vertices.Count;
                if (!same) Console.WriteLine($"MISMATCH section {i}: {src.Material} {dst.Surface}");
                for (int v=0; same && v<src.Vertices.Count; ++v)
                {
                    var before = src.Vertices[v];
                    var after = dst.Mesh.Vertices[v];
                    var normal = new Vector3(before.Normal.X, before.Normal.Y, before.Normal.Z);
                    normal = float.IsFinite(normal.LengthSquared()) && normal.LengthSquared() >= 1e-8f
                        ? Vector3.Normalize(normal) : Vector3.UnitY;
                    same = new Vector3(before.Position.X, before.Position.Y, before.Position.Z) == after.Position &&
                        new Vector2(Uv(before.Uv0.X), Uv(before.Uv0.Y)) == after.Uv &&
                        new Vector2(Uv(before.Uv1.X), Uv(before.Uv1.Y)) == after.LightmapUv &&
                        normal == after.Normal;
                    if (!same) Console.WriteLine($"MISMATCH section {i} vertex {v}: {before} -> {after}");
                }
            }
            check(same,$"{block} {plan.Scene.DrawCount} static sections, {plan.Scene.VertexCount} vertices, {plan.Scene.TriangleCount} triangles match upload rules ({repaired} sanitized UV components)");
            if (hasSky)
            {
                var hidden = Pal4StaticWorld.Prepare(assets,false,hideSky:true);
                check(hidden.HasSky && !hidden.Fog.Enabled && hidden.Scene.Batches.All(b => b.Layer != RenderLayer.Sky),
                    $"{block} hiding sky preserves authored metadata and can omit fog");
            }
        }
    }
}
