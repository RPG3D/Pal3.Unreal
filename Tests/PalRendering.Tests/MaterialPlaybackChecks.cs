using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using Pal.Rendering;
using Pal.Rendering.NullRhi;
using Pal4.Core.Formats;
using Pal4.Core.Game;
using Pal4.Rendering;

internal static class MaterialPlaybackChecks
{
    public static void Run(Action<bool, string> check)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var bytes = new byte[12 + 88 + 3 * 32];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, 0x1b);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length - 12);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12 + 8), 3);
        void Put(int offset, float value) => BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(12 + offset), value);
        Put(16, 3);
        for (int i = 0; i < 3; i++)
        {
            int start = 88 + 32 * i;
            Put(start, i == 2 ? 3 : i);
            Put(start + 8, 1);
            Put(start + 12, 2);
            Put(start + 20, i == 0 ? 0 : -1);
            Put(start + 24, i == 0 ? 0 : .5f);
        }
        var clip = UvaFile.Read(bytes).Single();
        check(clip.KeyCount == 3 && clip.Sample(.5).OffsetX == -.5f && clip.Sample(2).OffsetX == -1 &&
            clip.Sample(-.2).OffsetX == -1 && clip.Sample(3) == clip.Key0, "UVA segmented scroll, hold, rewind and loop");
        Put(88 + 32, 0);
        bool invalid = false;
        try { UvaFile.Read(bytes); } catch (InvalidDataException) { invalid = true; }
        check(invalid, "Reject duplicate UVA timestamps");

        var surface = new RenderSurface("W0001", "", Vector3.One, 1, false);
        static UvTrack Scroll(float rate) => new(3, time => new(1, 2, 0, (float)(time % 3) * rate));
        var a = surface with { UvAnimation = Scroll(.5f) };
        var b = surface with { UvAnimation = Scroll(.75f) };
        check(a != b && (surface with { Technique = "lake" }) != (surface with { Technique = "water" }),
            "Animation identity and water pass isolate material caches");
        var materials = new Dictionary<object, UvTransform>();
        var swaps = new List<int>();
        var timeline = new MaterialTimeline<object, int>((m, key) => materials[m] = key, (_, frame) => swaps.Add(frame));
        object first = new(), second = new();
        timeline.Bind(first, a.UvAnimation);
        timeline.Bind(first, a.UvAnimation);
        timeline.Bind(second, b.UvAnimation);
        timeline.BindFrames(new(), [1], 20);
        timeline.BindFrames(new(), [1, 3, 4], 20);
        timeline.Advance(.25f);
        timeline.Advance(0);
        timeline.Advance(float.NaN);
        check(materials[first].OffsetY == .125f && materials[second].OffsetY == .1875f &&
            materials[first].FlippedV().OffsetY == -1.125f, "Independent UV parameters and flipped V with non-unit scale");
        timeline.Seek(.26);
        timeline.Seek(0);
        check(swaps.SequenceEqual([1, 4, 1]), "Sparse frames seek directly and skip redundant writes");
        timeline.Clear();
        timeline.Advance(.5f);
        check(timeline.UvCount == 0 && timeline.SequenceCount == 0 && swaps.Count == 3, "Map teardown drops bindings");

        static RenderVertex Vertex(Vector3 p) => new(p, Vector3.UnitZ, default, default);
        var mesh = new RenderMesh([Vertex(default), Vertex(Vector3.UnitX), Vertex(Vector3.UnitY)], [0, 1, 2]);
        FrameReport Render(RenderSurface s) => NullRhi.Execute(
            new RenderScene([new RenderBatch(RenderLayer.Sky, "sky", [new StaticDraw(mesh, s)])]));
        check(!Render(a).Matches(Render(b)) && Render(a).Matches(Render(a with { UvAnimation = Scroll(.5f) })),
            "NullRHI detects UV motion by value, independent of object identity");
    }

    public static void Installed(Action<bool, string> check)
    {
        string root = Environment.GetEnvironmentVariable("PAL4_DATA_PATH")!;
        if (Directory.Exists(Path.Combine(root, "gamedata"))) root = Path.Combine(root, "gamedata");
        foreach (var map in new[] { "Q01", "Q06Q", "Q09" })
        {
            using var assets = Pal4WorldAssets.Open(Path.Combine(root, "PALWorld", map[..3] + ".cpk"),
                $"{map}/{map}.bsp") ?? throw new FileNotFoundException(map);
            var water = Pal4MaterialMotion.Water(assets, msg => throw new InvalidDataException(msg));
            if (map == "Q01")
            {
                var offsets = water.Where(w => w.Surface.Diffuse == "PB03")
                    .Select(w => w.Surface.UvAnimation!.Sample(.25).OffsetY).Order().ToArray();
                check(offsets.Length == 2 && Math.Abs(offsets[0] + .21) < .0001 && Math.Abs(offsets[1] + .1125) < .0001,
                    "Q01 waterfall shares texture but has independent scroll rates");
            }
            else
            {
                var surfaces = water.Where(w => w.Flipbook).Select(w => w.Surface).Distinct().ToArray();
                check(surfaces.Length == (map == "Q06Q" ? 2 : 1), $"{map} water sequence bindings");
            }
        }
    }
}
