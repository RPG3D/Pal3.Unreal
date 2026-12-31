using System.Numerics;
using Pal.Rendering;
using Pal.Rendering.NullRhi;
using Pal5.Core.Formats;
using Pal5.Core.Game;
using Pal5.Rendering;

internal static class TerrainChecks
{
    public static void Run(Action<bool, string> check)
    {
        var patch = new Pal5TerrainPatch();
        check(!Pal5TerrainMesh.Visible(patch), "skip empty patch at origin");
        Array.Fill(patch.Heights, -4000);
        check(Pal5TerrainMesh.BelowWorld(patch), "skip void patches");
        for (int i = 0; i < 289; ++i)
        {
            patch.Heights[i] = i % 17 * 20 + i / 17 * 40;
            patch.Normals[i] = Vector3.UnitY;
            patch.BakedColors[i] = 0xff804020;
        }
        var view = new Pal5TerrainMesh(patch, 3);
        var v = view.Vertex(34 + 4, default, false);
        check(v.Position == new Vector3(80, 160, 40) && v.Normal == Vector3.UnitY &&
            v.Uv == new Vector2(.375f,.75f) && v.LightmapUv == new Vector2(.25f,.125f), "terrain axes and tiled coordinates");
        var flipped = view.Vertex(38, default, true);
        check(flipped.Uv.Y == .25f && flipped.LightmapUv == v.LightmapUv,
            "tile V flips independently of the ALP mask");
        var baked = new Pal5TerrainMesh(patch, 3, baked:true, smooth:true, colors:false);
        check(!baked.HasColors && baked.Vertex(38,default,false).Uv == v.LightmapUv &&
            Vector3.Distance(baked.Normal(0), Vector3.Normalize(new Vector3(-1,1,-2))) < .00001f &&
            baked.Normal(0) == baked.Normal(288), "baked fallback UV and boundary normals");
        check(view.Vertex(0,default,false).LightmapUv.X == .5f/512 &&
            view.Vertex(288,default,false).LightmapUv.Y == 1 - .5f/512 &&
            view.Color(0) == new Vector4(128/255f,64/255f,32/255f,1), "inset and baked RGB");
        var forward = view.CopyIndices(false);
        var reverse = view.CopyIndices(true);
        check(forward.Length == 1536 && forward.Take(6).SequenceEqual([0,17,1,1,17,18]) &&
            reverse.Take(6).SequenceEqual([0,1,17,1,18,17]), "two triangles per terrain cell");
        forward[1] = -1;
        check(Pal5TerrainMesh.Indices[1] == 17, "terrain index copies cannot mutate the shared template");

        var empty = Pal5TerrainWeights.Build([-1,7,-1,-1],null);
        check(empty.Bytes.Take(4).SequenceEqual(new byte[]{0,255,0,0}), "first valid layer owns empty texels");
        var planes = Enumerable.Range(0,4).Select(_ => new byte[4096]).ToArray();
        planes[0][0] = 64;
        planes[1][0] = 127;
        planes[2][0] = 255;
        planes[3][0] = 33;
        var alpha = new Pal5AlpPatch { Planes = planes };
        var weights = Pal5TerrainWeights.Build([1,-1,3,4],alpha);
        check(weights.Bytes.Take(4).SequenceEqual(new byte[]{255,0,137,33}) &&
            weights.Bytes[4] == 255, "ALP channels, inactive layers, RGB gamma and linear alpha");
        check(weights.Equals(Pal5TerrainWeights.Build([1,-1,3,4],alpha)) && !weights.Equals(empty),
            "identical masks share cache keys");
        var geometry = RenderMesh.Capture(view);
        var material = new RenderSurface("", "", Vector3.One, 1, false);
        FrameReport Probe(RenderBlend blend) => NullRhi.Execute(new RenderScene([
            new RenderBatch(RenderLayer.World, "terrain", [new StaticDraw(geometry, material with { Blend = blend })])]),
            readTexture: name => new RgbaTexture(1, 1, [1,2,3,255], false));
        var mix = new RenderBlend("mask","grass","sand","rock","grass");
        var first = Probe(mix);
        check(first.Textures == 4 && first.LiveAfterUnload == 0 &&
            first.Fingerprint != Probe(mix with { Red = "sand", Green = "grass" }).Fingerprint,
            "NullRHI fingerprints layer order and uploads shared textures once");
    }

    public static void Installed(Action<bool, string> check)
    {
        foreach (var (variable,id) in new[] { ("PAL5_DATA",24), ("PAL5Q_DATA",9999) })
        {
            var data = Pal5GameData.Load(Environment.GetEnvironmentVariable(variable)
                ?? throw new InvalidOperationException("Missing " + variable));
            var scene = Pal5Scene.Load(data, id);
            int patches = 0;
            var masks = new HashSet<Pal5TerrainWeights>();
            foreach (var block in scene.Blocks)
            foreach (var patch in block.Terrain.Patches)
            {
                if (!Pal5TerrainMesh.Visible(patch)) continue;
                ++patches;
                var geometry = new Pal5TerrainMesh(patch,block.Terrain.LayerRepeat);
                for (int i = 0; i < 289; i++)
                {
                    var vertex = geometry.Vertex(i,default,false);
                    var tile = geometry.Vertex(i,default,true);
                    var expected = new Vector3(patch.MinX + i%17 * 20, patch.Heights[i], patch.MinZ + i/17 * 20);
                    if (vertex.Position != expected || vertex.Normal != patch.Normals[i] ||
                        tile.LightmapUv != vertex.LightmapUv || tile.Uv.Y != 1 - vertex.Uv.Y)
                        throw new InvalidDataException($"Terrain vertex mismatch {id}/{patches}/{i}");
                }
                var layers = Pal5TerrainWeights.Layers(block,patch);
                var weights = Pal5TerrainWeights.Build(block,patch,layers);
                masks.Add(weights);
                var source = block.Alpha?.Patch(patch.BlockColumn,patch.BlockRow);
                int fallback = Math.Max(0, Array.FindIndex(layers, layer => layer >= 0));
                for (int pixel = 0; pixel < 4096; pixel++)
                {
                    int Raw(int slot) => layers[slot] < 0 || source is not { Planes.Length: >= 4 }
                        ? 0 : source.Planes[slot == 3 ? 3 : 2 - slot][pixel];
                    bool blank = (Raw(0) | Raw(1) | Raw(2) | Raw(3)) == 0;
                    for (int channel = 0; channel < 4; channel++)
                    {
                        int expected = blank && channel == fallback ? 255 : Raw(channel);
                        if (channel != 3 && expected > 0)
                            expected = (int)Math.Round(255 * (1.055 * Math.Pow(expected / 255.0, 1 / 2.4) - .055));
                        if (weights.Bytes[pixel * 4 + channel] != expected)
                            throw new InvalidDataException($"Terrain mask mismatch {id}/{patches}/{pixel}/{channel}");
                    }
                }
            }
            check(patches > 0, $"{variable} map {id}: {patches} patches, {masks.Count} unique masks");
        }
    }
}
