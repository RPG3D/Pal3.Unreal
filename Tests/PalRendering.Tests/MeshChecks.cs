using System.Numerics;
using Pal.Rendering;
using Pal.Rendering.NullRhi;
using Pal3.Core.DataReader.Pol;
using Pal3.Core.Primitives;
using Pal3.Rendering;
using Pal5.Core.Game;
using Pal5.Rendering;

internal static class MeshChecks
{
    public static void Run(Action<bool, string> check)
    {
        var pol = new PolMesh
        {
            VertexFvfFlag = GameBoxVertexType.Diffuse,
            VertexInfo = new PolVertexInfo
            {
                GameBoxPositions = [new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)],
                GameBoxNormals = [new(0,0,1), new(0,0,1), new(0,0,1)],
                Uvs = [[new(.1f, .2f), default, default], [new(.3f, .4f), default, default]],
                DiffuseColors = [new(255, 0, 0, 128), default, default]
            },
            Textures = [new PolTexture
            {
                Material = new GameBoxMaterial { TextureFileNames = ["shadow", "rock"] },
                GameBoxTriangles = [0, 1, 2]
            }]
        };
        var source = new Pal3PolSection(pol, 1, 0, name => name == "shadow");
        var mesh = RenderMesh.Capture(source);
        check(source.Valid && source.Diffuse == "rock" && source.Lightmap == "shadow" &&
            mesh.Vertices[0].Uv == new Vector2(.3f, .4f) && mesh.Vertices[0].LightmapUv == new Vector2(.1f, .2f),
            "POL sections map diffuse and shadow channels");
        check(mesh.Colors[0] == new Vector4(1, 0, 0, 128f / 255) && mesh.Indices.SequenceEqual([0, 2, 1]) &&
            source.CopyIndices(true).SequenceEqual([0, 1, 2]), "POL preserves color and canonical winding");
        pol.Textures[0].GameBoxTriangles[1] = -1;
        check(!new Pal3PolSection(pol, 1, 0, _ => false).Valid && mesh.Indices.SequenceEqual([0, 2, 1]),
            "bad live indices do not change captured buffers");

        var dff = new Pal5StaticSection
        {
            Positions = [Vector3.Zero, Vector3.UnitX, Vector3.UnitZ],
            Normals = [Vector3.UnitY, Vector3.UnitY, Vector3.UnitY],
            Uv = [new(.1f, .25f), Vector2.Zero, Vector2.One],
            Alpha = [64], Tint = [Vector3.UnitY], Triangles = [0,1,2]
        };
        var view = new Pal5MeshView(dff, Matrix4x4.CreateScale(-2, 1, 1), true);
        check(view.Vertex(1, default, false).Position.X == -2 && view.Vertex(0, default, true).Uv.Y == .75f &&
            view.Indices.SequenceEqual([0, 2, 1]) && view.CopyIndices(true).SequenceEqual([0, 1, 2]) &&
            dff.Triangles.SequenceEqual([0, 1, 2]), "mirrored DFF uses one winding adjustment per basis");
        check(view.Color(0) == new Vector4(0, 1, 0, 64f / 255) && view.Color(1) == Vector4.One,
            "optional DFF colors fall back per vertex");
        check(Pal5MaterialRules.IsWaterCard("FX_PUBU07", false, true) &&
            !Pal5MaterialRules.IsWaterCard("FX_PUBU07", false, false) &&
            !Pal5MaterialRules.IsWaterCard("shuiche", true, false) &&
            Pal5MaterialRules.FlowSpeed(Vector2.Zero, "pubu") == Vector2.Zero,
            "transparent water tokens and authored zero-speed tracks are respected");

        var surface = new RenderSurface("a", "", Vector3.One, 1, false);
        RenderScene Scene(RenderSurface second) => new([
            new(RenderLayer.World, "first", [new StaticDraw(mesh, surface)]),
            new(RenderLayer.Object, "second", [new StaticDraw(mesh, second)])]);
        var scene = Scene(surface);
        int reads = 0;
        RgbaTexture Read(string _) { reads++; return new RgbaTexture(1, 1, [1, 2, 3, 4], false); }
        var first = NullRhi.Execute(scene, 1, readTexture: Read);
        check(first is { Draws: 2, Meshes: 1, Surfaces: 1, Triangles: 2, CompletedLayers: 2, Ticks: 2,
            Textures: 1, TextureBytes: 4, LiveAfterUnload: 0 } && reads == 1, "headless backend deduplicates borrowed resources");
        var next = NullRhi.Execute(scene, 16, readTexture: Read);
        check(next.Ticks == 1 && next.Matches(first) && reads == 2,
            "a new map re-uploads the image and yields a budget-independent fingerprint");
        check(!first.Matches(next with { Vertices = 17 }) &&
            !first.Matches(next with { Bounds = [1, 1, 1, 2, 2, 2] }) &&
            !first.Matches(next with { MissingTextures = ["missing"] }),
            "baseline checks include counters, bounds and missing names");
        check(NullRhi.Execute(scene, cancelAfter: 1, readTexture: Read) is
            { Draws: 1, Cancelled: true, CompletedLayers: 1, Textures: 1, LiveAfterUnload: 0 } &&
            NullRhi.Execute(scene, cancelAfter: 0, readTexture: Read) is { Draws: 0, Cancelled: true, Bounds: null },
            "cancellation releases partial uploads and works before the first draw");
        check(NullRhi.Execute(Scene(surface with { Flow = Vector2.UnitX }), readTexture: Read).Fingerprint != first.Fingerprint &&
            NullRhi.Execute(scene, readTexture: _ => new RgbaTexture(1, 1, [1, 2, 3, 5], false)).Fingerprint != first.Fingerprint,
            "both material and pixel changes affect the frame fingerprint");
        int misses = 0;
        var missing = NullRhi.Execute(scene, readTexture: _ => { misses++; return null; });
        check(misses == 1 && missing.MissingTextures.SequenceEqual(["a"]) && missing.LiveAfterUnload == 0,
            "failed textures are reported once per scene");
    }
}
