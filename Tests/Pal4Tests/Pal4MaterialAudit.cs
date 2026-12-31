using System.Buffers.Binary;
using Pal4.Core.Archive;
using Pal4.Core.Formats;
using Pal4.Core.Game;
using Pal4.Rendering;

// Opt-in corpus diagnostics. Counts describe the installed edition, not test baselines.
internal sealed class Pal4MaterialAudit
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private readonly SortedDictionary<string, int> _counts = new(StringComparer.Ordinal);

    private void Count(string name, int amount = 1) => _counts[name] = _counts.GetValueOrDefault(name) + amount;

    public static int Run()
    {
        string? root = Environment.GetEnvironmentVariable("PAL4_DATA_PATH");
        if (string.IsNullOrWhiteSpace(root))
        {
            Console.Error.WriteLine("Set PAL4_DATA_PATH to the PAL4 installation or its gamedata directory.");
            return 2;
        }
        if (Directory.Exists(Path.Combine(root, "gamedata"))) root = Path.Combine(root, "gamedata");
        var audit = new Pal4MaterialAudit();
        var blocks = new List<(string Archive, string Path)>();
        foreach (var file in Directory.GetFiles(Path.Combine(root, "PALWorld"), "*.cpk").Order(Names))
        {
            using var archive = Pal4CpkArchive.Open(file);
            audit.Count("World archives");
            foreach (var entry in archive.Entries.Where(e => e.IsFile && !e.IsDeleted))
            {
                string path = entry.FullPath;
                if (path.EndsWith(".bsp", StringComparison.OrdinalIgnoreCase))
                    blocks.Add((file, path));
                else if (path.EndsWith(".uva", StringComparison.OrdinalIgnoreCase))
                    audit.InspectDictionary(archive, entry, Path.GetFileName(file));
            }
        }
        if (blocks.Count == 0) throw new InvalidDataException("No PAL4 worlds found");
        audit.Count("World BSPs", blocks.Count);
        using (var ui = Pal4CpkArchive.Open(Path.Combine(root, "ui.cpk")))
        {
            foreach (var path in new[] { "uiWorld/zjm/ZJM_water.uva", "uiWorld/zjm/ZJM_trans.uva" })
                if (ui.FindByPath(path) is { IsFile: true, IsDeleted: false } entry)
                    audit.InspectDictionary(ui, entry, "ui.cpk");
        }

        foreach (var group in blocks.GroupBy(x => x.Path, Names).OrderBy(g => g.Key, Names))
            audit.InspectBlocks(group.Key, group.Select(x => x.Archive).ToArray());

        foreach (var (name, count) in audit._counts) Console.WriteLine($"{name} = {count}");
        return 0;
    }

    private void InspectDictionary(Pal4CpkArchive archive, Pal4CpkEntry entry, string file)
    {
        var path = entry.FullPath;
        var layer = file == "ui.cpk" ? "Title" :
            path.EndsWith("_water.uva", StringComparison.OrdinalIgnoreCase) ? "Water" :
            path.EndsWith("_sky.uva", StringComparison.OrdinalIgnoreCase) ? "Sky" :
            path.EndsWith("_clipNA.uva", StringComparison.OrdinalIgnoreCase) ? "ClipNA" : "Other";
        byte[] bytes = archive.ReadAllBytes(entry);
        var clips = UvaFile.Read(bytes);
        Count($"{layer} dictionaries");
        Count($"{layer} clips", clips.Count);
        if (archive.FindByPath(path[..^4] + ".dff") is { IsFile: true, IsDeleted: false } dff)
        {
            var sections = Pal4WorldAssets.BuildDffSections(DffReader.Read(archive.ReadAllBytes(dff)));
            Count($"{layer} matched sections", sections.Count(s => clips.Any(c => Names.Equals(c.Name, s.Material.Name))));
        }

        // Check the apparent key count and timestamp layout independently of the
        // runtime sampler. Unknown layouts must stay visible in the report.
        var chunks = RwbsReader.ReadChildren(bytes, 0, bytes.Length).Where(c => c.Type == 0x2B)
            .SelectMany(dict => RwbsReader.ReadChildren(bytes, dict)).Where(c => c.Type == 0x1B).ToArray();
        if (chunks.Length != clips.Count) throw new InvalidDataException($"Unexpected UVA nesting in {file}/{path}");
        foreach (var (chunk, clip) in chunks.Zip(clips))
        {
            var body = bytes.AsSpan(chunk.PayloadOffset, chunk.PayloadLength);
            int keys = BinaryPrimitives.ReadInt32LittleEndian(body[8..]);
            const int start = 88, stride = 32;
            float duration = BinaryPrimitives.ReadSingleLittleEndian(body[16..]);
            bool valid = keys >= 2 && body.Length == start + (long)keys * stride;
            float previous = -1;
            for (int i = 0; valid && i < keys; i++)
            {
                float time = BinaryPrimitives.ReadSingleLittleEndian(body[(start + i * stride)..]);
                valid = float.IsFinite(time) && (i == 0 ? time == 0 : time > previous);
                previous = time;
            }
            valid &= previous == duration;
            Count(valid ? $"UVA {keys} keys" : "UVA unknown layout");
            if (!valid || keys != 2) Console.WriteLine($"UVA {file}/{path} keys={keys} timestampsValid={valid}");
            if (!valid) continue;
            // A final hold key can make the last two frames identical. Probe the
            // first interval, where the original motion should still be visible.
            var key0 = body[start..];
            var key1 = key0[stride..];
            float time0 = BinaryPrimitives.ReadSingleLittleEndian(key1) * 0.5f;
            float u = (BinaryPrimitives.ReadSingleLittleEndian(key0[20..]) + BinaryPrimitives.ReadSingleLittleEndian(key1[20..])) / 2;
            float v = (BinaryPrimitives.ReadSingleLittleEndian(key0[24..]) + BinaryPrimitives.ReadSingleLittleEndian(key1[24..])) / 2;
            var sampled = clip.Sample(time0);
            if (Math.Abs(sampled.OffsetX - u) > 0.0001f || Math.Abs(sampled.OffsetY - v) > 0.0001f)
            {
                Count("UVA mismatches on first interval");
                Console.WriteLine($"SAMPLE {file}/{path} t={time0} expected=({u},{v}) actual=({sampled.OffsetX},{sampled.OffsetY})");
            }
        }
    }

    private void InspectBlocks(string path, string[] files)
    {
        // A path such as 1/1.bsp can occur in many archives. Keep the first
        // payload for each key only while examining that group.
        var first = new Dictionary<string, byte[]?>(Names);
        var different = new HashSet<string>(Names);
        var pixels = new HashSet<string>(Names);
        foreach (string file in files)
        {
            using var assets = Pal4WorldAssets.Open(file, path) ?? throw new InvalidDataException($"{file}/{path}");
            var streams = assets.ReadWaterSections() ?? [];
            var lakes = assets.ReadWaterSurfaceSections() ?? [];
            if (streams.Count + lakes.Count > 0) InspectWater(assets, Path.GetFileName(file), streams, lakes);
            if (files.Length == 1) continue;

            var sections = assets.BuildSections().Concat(assets.ReadBackgrounds().SelectMany(b => b.Sections))
                .Concat(streams).Concat(lakes);
            var keys = sections.SelectMany(s => new[] { ("diff", s.Material.Diffuse), ("lm", s.Material.Lightmap) });
            foreach (var (slot, name) in keys.Distinct())
            {
                if (string.IsNullOrEmpty(name)) continue;
                var key = $"{slot}:{name}";
                if (pixels.Contains(key)) continue;
                var data = assets.ReadTextureData(name);
                if (first.TryAdd(key, data)) continue;
                var other = first[key];
                if (data.AsSpan().SequenceEqual(other)) continue;
                different.Add(key);
                if (!data.AsSpan().StartsWith("DDS "u8)) continue;
                if (!other.AsSpan().StartsWith("DDS "u8))
                {
                    first[key] = data;
                    continue;
                }
                var a = DdsReader.Read(data);
                var b = DdsReader.Read(other);
                if (a.Width != b.Width || a.Height != b.Height || !a.Pixels.AsSpan().SequenceEqual(b.Pixels))
                    pixels.Add(key);
            }
        }
        if (files.Length == 1) return;
        Count("Repeated BSP paths");
        Count("BSPs with repeated paths", files.Length);
        Count("Paths with different payloads", different.Count > 0 ? 1 : 0);
        Count("Texture keys with different payloads", different.Count);
        Count("Texture keys with different decoded DDS images", pixels.Count);
        Console.WriteLine($"CACHE {path} archives={files.Length} different={different.Count} differentDDS={pixels.Count}");
    }

    private void InspectWater(Pal4WorldAssets assets, string file, IReadOnlyList<BspDrawSection> streams,
        IReadOnlyList<BspDrawSection> lakes)
    {
        Count("Water blocks", streams.Count > 0 ? 1 : 0);
        Count("Lake blocks", lakes.Count > 0 ? 1 : 0);
        Count("Water sections", streams.Count);
        Count("Lake sections", lakes.Count);
        var clips = assets.ReadWaterUva() is { } bytes ? UvaFile.Read(bytes) : [];
        var draws = streams.Select(s => (s.Material, Lake: false)).Concat(lakes.Select(s => (s.Material, Lake: true)))
            .Select(d => (Surface: Pal4StaticWorld.Surface(d.Material, assets.Lighting, false), d.Lake,
                Clip: d.Lake ? null : clips.LastOrDefault(c => Names.Equals(c.Name, d.Material.Name)))).ToArray();
        Count("Water V scrolls", draws.Count(d => d.Clip is { } c && c.Key0.OffsetY != c.Key1.OffsetY));
        foreach (var group in draws.GroupBy(d => d.Surface))
        {
            if (group.Select(d => (d.Lake, d.Clip)).Distinct().Count() == 1) continue;
            Count("Ambiguous overlay surfaces");
            Console.WriteLine($"SURFACE {file}/{assets.Path} {group.Key.Diffuse} draws={group.Count()}");
        }

        var flip = draws.Where(d => d.Clip == null && Names.Equals(d.Surface.Diffuse, "W0001")).ToArray();
        if (flip.Length == 0) return;
        Count("W0001 stream sections", flip.Count(d => !d.Lake));
        Count("W0001 lake sections", flip.Count(d => d.Lake));
        Count("W0001 blocks without lake", flip.All(d => !d.Lake) ? 1 : 0);
        int frames = Enumerable.Range(1, 30).Count(i => assets.ReadTextureData($"W{i:0000}") is { Length: > 0 });
        Count($"W0001 blocks with {frames} frames");
    }
}
