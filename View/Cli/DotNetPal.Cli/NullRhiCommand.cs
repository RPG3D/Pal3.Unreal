using System.Globalization;
using System.Text.Json;
using Pal.Rendering;
using Pal.Rendering.NullRhi;

namespace DotNetPal.Cli;

internal static class NullRhiCommand
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private sealed record Result(string Scene, FrameReport Frame);
    private sealed record Report(int Version, string Game, bool ReadTextures, List<Result> Runs);

    private const string Help = """
        DotNetPal CLI nullrhi [demo|pal3|pal3a|pal4|pal5|pal5q] [options]
          --scene ID          repeat for a sequence of scenes
                              pal3: m01/1, archive.cpk/block/model.pol or .cvd
                              pal4: q01/Q01 or archive.cpk/block/world.bsp
                              pal5: numeric map id, static DFF objects
          --data PATH         local installation (or the game's environment variable)
          --textures          decode diffuse and lightmap images, track missing names
          --vegetation        include PAL5/PAL5Q grass and canopies (implies --environment)
          --environment       capture PAL4 or PAL5/PAL5Q lighting, sky and fog
          --terrain           include PAL5/PAL5Q terrain patches, layer textures and masks
          --strict            require all requested textures (implies --textures)
          --budget N          draws per simulated tick (default 64)
          --frames N          play N instance frames after upload, starting at t=0
                              includes scene CVDs, PAL4 props and PAL5 rotors
          --fps N             playback rate, default 60 (requires --frames)
          --camera X,Y,Z      orbit an anchor in rendering units at 30 deg/s (requires --frames)
          --aspect W:H        camera viewport aspect, default 16:9
          --cancel-after N    stop each upload after N draws (including zero)
          --repeat N          repeat the scene sequence and compare with the first pass
          --json FILE         write a machine-readable report, or use - for stdout
          --expect FILE       compare scene order and fingerprints with a saved report
        With no arguments, run the built-in synthetic scene. No graphics device is used.
        """;

    public static int Run(string[] args)
    {
        if (args.Contains("--help") || args.Contains("-h")) { Console.WriteLine(Help); return 0; }
        try
        {
            int i = 0;
            var game = args.Length > 0 && !args[0].StartsWith('-') ? args[i++].ToLowerInvariant() : "demo";
            string? data = null, output = null, expected = null;
            var scenes = new List<string>();
            int budget = 64, repeat = 1, frames = 0;
            int? fps = null;
            string? anchor = null, aspect = null;
            int? cancel = null;
            bool textures = false, strict = false, terrain = false, vegetation = false, environment = false;
            while (i < args.Length)
            {
                string option = args[i++];
                string Value() => i < args.Length && !args[i].StartsWith("--", StringComparison.Ordinal)
                    ? args[i++] : throw new ArgumentException($"Missing value for {option}");
                int Number(int minimum) => int.TryParse(Value(), NumberStyles.None, CultureInfo.InvariantCulture,
                    out int number) && number >= minimum ? number : throw new ArgumentException($"Invalid {option}");
                switch (option)
                {
                    case "--scene": scenes.Add(Value()); break;
                    case "--data": data = Value(); break;
                    case "--textures": textures = true; break;
                    case "--vegetation": vegetation = environment = true; break;
                    case "--environment": environment = true; break;
                    case "--terrain": terrain = true; break;
                    case "--strict": textures = strict = true; break;
                    case "--budget": budget = Number(1); break;
                    case "--repeat": repeat = Number(1); break;
                    case "--frames": frames = Number(1); break;
                    case "--camera": anchor = Value(); break;
                    case "--aspect": aspect = Value(); break;
                    case "--fps": fps = Number(1); break;
                    case "--cancel-after": cancel = Number(0); break;
                    case "--json": output = Value(); break;
                    case "--expect": expected = Value(); break;
                    default: throw new ArgumentException($"Unknown option {option}");
                }
            }
            var camera = CameraProbe.Parse(anchor, aspect);
            if (camera != null && frames == 0) throw new ArgumentException("--camera requires --frames");
            if (fps != null && frames == 0) throw new ArgumentException("--fps requires --frames");
            if (game == "demo" && scenes.Count == 0) scenes.Add("triangle");
            if (scenes.Count == 0) throw new ArgumentException("Specify at least one --scene ID");
            if (expected != null && output != null && Path.GetFullPath(expected).Equals(Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Use different files for --expect and --json");
            var baseline = expected == null ? null : JsonSerializer.Deserialize<Report>(File.ReadAllText(expected), Json)
                ?? throw new InvalidDataException("Empty baseline");
            if (baseline != null && (baseline.Version != 1 || baseline.Game != game ||
                baseline.ReadTextures != textures || baseline.Runs == null || baseline.Runs.Count != (long)scenes.Count * repeat))
                throw new InvalidDataException("Baseline must use the same schema, game, texture mode and run count");

            var report = new Report(1, game, textures, []);
            if (terrain && game is not ("pal5" or "pal5q"))
                throw new ArgumentException("--terrain requires pal5 or pal5q");
            if (vegetation && game is not ("pal5" or "pal5q"))
                throw new ArgumentException("--vegetation requires pal5 or pal5q");
            if (environment && game is not ("pal4" or "pal5" or "pal5q"))
                throw new ArgumentException("--environment requires pal4, pal5 or pal5q");
            var open = SceneSources.For(game, data, frames > 0, camera, terrain, vegetation, environment);
            bool failed = false;
            for (int pass = 0; pass < repeat; pass++)
            foreach (var id in scenes)
            {
                using var source = open(id);
                if (source.Scene.DrawCount == 0) throw new InvalidDataException($"No static geometry in {id}");
                var frame = NullRhi.Execute(source.Scene, budget, cancel, textures ? source.Texture : null,
                    frames, fps ?? 60, source.Advance, source.Camera, camera?.Aspect ?? CameraFrame.Wide, source.Environment);
                int index = report.Runs.Count;
                // Upload budget changes scheduling only. Compare the rest of the
                // logical report including statistics and resource accounting.
                void Compare(Result other, string reference)
                {
                    if (other.Scene == id && other.Frame.Matches(frame)) return;
                    string detail = other.Scene != id ? $"expected scene {other.Scene}" : "resource submission";
                    if (other.Scene == id && other.Frame.Environment != frame.Environment)
                        detail = "scene environment";
                    else if (other.Scene == id && other.Frame.VegetationDraws != frame.VegetationDraws)
                        detail = "vegetation draw count";
                    else if (other.Scene == id && other.Frame.Fingerprint == frame.Fingerprint &&
                        frame.Playback is { } current && other.Frame.Playback is { } previous)
                    {
                        detail = "playback settings or unload counters";
                        if (current.Fps == previous.Fps)
                        {
                            int n = 0;
                            while (n < current.Frames.Length && n < previous.Frames.Length &&
                                   current.Frames[n] == previous.Frames[n]) n++;
                            if (n < current.Frames.Length || n < previous.Frames.Length)
                                detail = $"first different frame {n}";
                        }
                    }
                    Console.Error.WriteLine($"Run {index + 1} differs from {reference} for {game}/{id} ({detail})");
                    failed = true;
                }
                if (pass > 0) Compare(report.Runs[index % scenes.Count], "first pass");
                if (baseline != null) Compare(baseline.Runs[index], "baseline");
                report.Runs.Add(new Result(id, frame));
                if (output != "-") Console.WriteLine($"{game}/{id} draws={frame.Draws}/{frame.PlannedDraws} " +
                    $"vertices={frame.Vertices} triangles={frame.Triangles} ticks={frame.Ticks} " +
                    $"textures={frame.Textures} missing={frame.MissingTextures.Length} " +
                    $"cancelled={frame.Cancelled} live={frame.LiveAfterUnload} hash={frame.Fingerprint}");
                if (output != "-" && frame.Environment is { } light)
                    Console.WriteLine($"  vegetationDraws={frame.VegetationDraws} sun={light.DirectStrength:F3} " +
                        $"sky={light.Sky} fog={light.FogTarget} range={light.FogStart:F1}-{light.FogEnd:F1}");
                if (output != "-" && frame.Playback is { } playback)
                    Console.WriteLine($"  frames={playback.Frames.Length} fps={playback.Fps} idle={playback.IdleFrames} " +
                        $"transforms={playback.Frames.Sum(f => (long)f.Transforms)} visibility={playback.Frames.Sum(f => (long)f.Visibility)} " +
                        $"positions={playback.Frames.Sum(f => (long)f.Positions)} normals={playback.Frames.Sum(f => (long)f.Normals)} " +
                        $"uvs={playback.Frames.Sum(f => (long)f.Uvs)} unloaded={playback.Unloaded} live={playback.LiveAfterUnload}");
                if (output != "-" && frame.Playback?.Frames[^1].Camera is { } last)
                    Console.WriteLine($"  camera aspect={last.Aspect:F3} vFov={last.VerticalFov:F3} hFov={last.HorizontalFov:F3}");
                if (strict && frame.MissingTextures.Length > 0)
                {
                    Console.Error.WriteLine($"Unresolved textures in {id}: {string.Join(", ", frame.MissingTextures.Take(5))}");
                    failed = true;
                }
            }
            if (output == "-") Console.WriteLine(JsonSerializer.Serialize(report, Json));
            else if (output != null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
                File.WriteAllText(output, JsonSerializer.Serialize(report, Json) + Environment.NewLine);
            }
            return failed ? 1 : 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("nullrhi: " + error.Message);
            return error is ArgumentException ? 2 : 1;
        }
    }
}
