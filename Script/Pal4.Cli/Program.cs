namespace Pal4.Cli
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Numerics;
    using Pal4.Core.Archive;
    using Pal4.Core.AngelScript;
    using Pal4.Core.Formats;
    using Pal4.Core.Game;
    using Pal4.Core.UI;

    public static class Program
    {
        public static int Main(string[] args)
        {
            if (args.Length == 0)
            {
                PrintUsage();
                return 1;
            }

            string command = args[0].ToLowerInvariant();
            try
            {
                switch (command)
                {
                    case "list":
                        return List(args);
                    case "extract":
                        return Extract(args);
                    case "verify":
                        return Verify(args);
                    case "run":
                        return RunScene(args);
                    case "strings":
                        return DumpStrings(args);
                    case "smoke":
                        return Smoke(args);
                    case "evf":
                        return DumpEvf(args);
                    case "play":
                        return PlayFirstSegment(args);
                    case "rwbs":
                        return DumpRwbs(args);
                    case "dff":
                        return DumpDff(args);
                    case "bsp":
                        return DumpBsp(args);
                    case "raw":
                        return DumpRaw(args);
                    case "ddsstats":
                        return DdsStats(args);
                    case "matstats":
                        return MaterialStats(args);
                    case "story":
                        return Story(args);
                    case "save":
                        return SaveEntry(args);
                    case "startmenu":
                        return StartMenu(args);
                    case "uva":
                        return DumpUva(args);
                    default:
                        PrintUsage();
                        return 1;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"error: {ex.Message}");
                if (Environment.GetEnvironmentVariable("PAL4_DEBUG") == "1")
                {
                    Console.Error.WriteLine(ex);
                }

                return 2;
            }
        }

        private static void PrintUsage()
        {
            Console.WriteLine("Pal4.Cli — PAL4 script tooling");
            Console.WriteLine();
            Console.WriteLine("  list <script.cpk>");
            Console.WriteLine("  extract <script.cpk> <outputDir>");
            Console.WriteLine("  verify <script.cpk>             parse every .csb and print stats");
            Console.WriteLine("  run <script.cpk> <scene> <block> [frames] [--trace]");
            Console.WriteLine("  strings <script.cpk> <module> [count]");
            Console.WriteLine("  smoke <script.cpk> [frames] [--set-global slot=value]");
            Console.WriteLine("  evf <scenedata.cpk> <scene> <block>");
            Console.WriteLine("  play <script.cpk> <scenedata.cpk> [maxFramesPerStep] [--walk]");
            Console.WriteLine("  rwbs <cpk> <entryPath> [depth]");
            Console.WriteLine("  dff <cpk> <entryPath>");
            Console.WriteLine("  bsp <world.cpk> <entryPath> [--textures]");
            Console.WriteLine("  raw <cpk> <entryPath> <offset> <length>");
            Console.WriteLine("  ddsstats <cpk> [pathFilter]     summarize DDS header formats");
            Console.WriteLine("  matstats <cpk> [pathFilter]     summarize DFF material/alpha textures");
            Console.WriteLine("  story <script.cpk> list");
            Console.WriteLine("  story <script.cpk> <id> [frames] [--scenedata <cpk>] [--trace]");
            Console.WriteLine("  save <cpk> <entryPath> <outputFile>");
            Console.WriteLine("  startmenu <ui.cpk> [width height] [--json out.json]");
            Console.WriteLine("  uva <cpk> <entryPath>");
            Console.WriteLine();
            Console.WriteLine("Env: PAL4_DEBUG=1 prints exception details.");
        }

        private static int List(string[] args)
        {
            if (args.Length < 2)
            {
                Console.Error.WriteLine("usage: list <script.cpk>");
                return 1;
            }

            using Pal4CpkArchive archive = Pal4CpkArchive.Open(args[1]);
            Console.WriteLine($"# {archive.Path} ({archive.FileCount} entries)");
            foreach (Pal4CpkEntry entry in archive.Entries)
            {
                Console.WriteLine(
                    $"{entry.FullPath}	crc={entry.Crc:x8}	father={entry.FatherCrc:x8}	flag=0x{entry.Flag:x8}	packed={entry.PackedSize}");
            }

            return 0;
        }

        private static int Extract(string[] args)
        {
            if (args.Length < 3)
            {
                Console.Error.WriteLine("usage: extract <script.cpk> <outputDir>");
                return 1;
            }

            using Pal4CpkArchive archive = Pal4CpkArchive.Open(args[1]);
            Directory.CreateDirectory(args[2]);

            int written = 0;
            foreach (Pal4CpkEntry entry in archive.Entries)
            {
                if (entry.IsDirectory || string.IsNullOrEmpty(entry.Name))
                {
                    continue;
                }

                byte[] data = archive.ReadAllBytes(entry);
                string name = entry.Name.Replace('\\', '/');
                int slash = name.LastIndexOf('/');
                if (slash >= 0)
                {
                    name = name.Substring(slash + 1);
                }

                string outPath = Path.Combine(args[2], name);
                File.WriteAllBytes(outPath, data);
                Console.WriteLine($"{name}\t{data.Length}");
                written++;
            }

            Console.WriteLine($"# wrote {written} files to {args[2]}");
            return 0;
        }

        private static int Verify(string[] args)
        {
            if (args.Length < 2)
            {
                Console.Error.WriteLine("usage: verify <script.cpk>");
                return 1;
            }

            using Pal4CpkArchive archive = Pal4CpkArchive.Open(args[1]);
            int modules = 0;
            int failed = 0;
            long totalFunctions = 0;
            long totalStrings = 0;

            foreach (Pal4CpkEntry entry in archive.Entries)
            {
                string name = entry.Name.Replace('\\', '/');
                int slash = name.LastIndexOf('/');
                string leaf = slash >= 0 ? name.Substring(slash + 1) : name;
                if (!leaf.EndsWith(".csb", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                modules++;
                byte[] data = archive.ReadAllBytes(entry);
                try
                {
                    AsModule module = AsModuleReader.Read(data);
                    totalFunctions += module.Functions.Count;
                    totalStrings += module.Strings.Count;
                    Console.WriteLine(
                        $"{leaf}\t{data.Length} bytes\tfns={module.Functions.Count}\tstrings={module.Strings.Count}\tnamed_globals={module.NamedGlobals.Count}");
                }
                catch (Exception ex)
                {
                    failed++;
                    Console.Error.WriteLine($"{leaf}\tFAILED: {ex.Message}");
                }
            }

            Console.WriteLine(
                $"# modules={modules} failed={failed} functions={totalFunctions} strings={totalStrings}");
            return failed == 0 ? 0 : 3;
        }

        private static int DumpStrings(string[] args)
        {
            if (args.Length < 3)
            {
                Console.Error.WriteLine("usage: strings <script.cpk> <module> [count]");
                return 1;
            }

            int count = args.Length >= 4 && int.TryParse(args[3], out int parsed) ? parsed : 64;
            using Pal4ScriptLibrary library = new Pal4ScriptLibrary(args[1]);
            AsModule? module = library.GetModule(args[2]);
            if (module == null)
            {
                Console.Error.WriteLine($"module '{args[2]}' not found");
                return 3;
            }

            Console.WriteLine(
                $"# {args[2]}: fns={module.Functions.Count} strings={module.Strings.Count} " +
                $"named_globals={module.NamedGlobals.Count}");
            for (int i = 0; i < module.Functions.Count; i++)
            {
                Console.WriteLine($"[fn {i}] {module.Functions[i].Name}");
            }

            Console.WriteLine("---- strings ----");
            for (int i = 0; i < module.Strings.Count && i < count; i++)
            {
                Console.WriteLine($"[{i}] {module.Strings[i]}");
            }

            return 0;
        }

        private static int Smoke(string[] args)
        {
            if (args.Length < 2)
            {
                Console.Error.WriteLine("usage: smoke <script.cpk> [frames] [--set-global slot=value]");
                return 1;
            }

            int frames = 120;
            bool allInit = false;
            List<(int Slot, uint Value)> globals = new List<(int, uint)>();
            for (int i = 2; i < args.Length; i++)
            {
                if (args[i] == "--all-init")
                {
                    allInit = true;
                    continue;
                }

                if (args[i] == "--set-global" && i + 1 < args.Length)
                {
                    string[] parts = args[++i].Split('=');
                    if (parts.Length == 2 && int.TryParse(parts[0], out int slot) &&
                        uint.TryParse(parts[1], out uint value))
                    {
                        globals.Add((slot, value));
                    }
                }
                else if (int.TryParse(args[i], out int parsed))
                {
                    frames = parsed;
                }
            }

            using Pal4ScriptLibrary library = new Pal4ScriptLibrary(args[1]);
            int scenes = 0;
            int withEntry = 0;
            int faults = 0;
            int aborts = 0;
            int stubs = 0;
            List<string> problems = new List<string>();

            foreach (Pal4CpkEntry entry in library.Entries)
            {
                string name = entry.Name.Replace('\\', '/');
                int slash = name.LastIndexOf('/');
                string leaf = slash >= 0 ? name.Substring(slash + 1) : name;
                if (!leaf.EndsWith(".csb", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string scene = leaf.Substring(0, leaf.Length - 4);
                AsModule? module = library.GetModule(scene);
                if (module == null)
                {
                    continue;
                }

                scenes++;
                string? entryFunction = null;
                foreach (AsFunction function in module.Functions)
                {
                    if (function.Name.EndsWith("_1_init", StringComparison.Ordinal))
                    {
                        entryFunction = function.Name;
                        break;
                    }
                }

                if (entryFunction == null)
                {
                    foreach (AsFunction function in module.Functions)
                    {
                        if (function.Name.EndsWith("_init", StringComparison.Ordinal))
                        {
                            entryFunction = function.Name;
                            break;
                        }
                    }
                }

                if (entryFunction == null)
                {
                    problems.Add($"{scene}: no *_init");
                    continue;
                }

                List<string> entryFunctions = new List<string>();
                if (allInit)
                {
                    foreach (AsFunction function in module.Functions)
                    {
                        if (function.Name.EndsWith("_init", StringComparison.Ordinal))
                        {
                            entryFunctions.Add(function.Name);
                        }
                    }
                }
                else
                {
                    entryFunctions.Add(entryFunction);
                }

                foreach (string entryName in entryFunctions)
                {
                    withEntry++;
                    List<string> messages = new List<string>();
                    Pal4GameSession game = new Pal4GameSession(library);
                    game.Log += message => messages.Add(message);
                    foreach ((int slot, uint value) in globals)
                    {
                        game.SetSharedGlobal(slot, value);
                    }

                    game.StartFunction(scene, entryName);
                    game.Run(frames);
                    faults += game.FaultCount;
                    aborts += game.AbortCount;
                    stubs += game.StubbedHostCalls;
                    if (game.FaultCount > 0 || game.AbortCount > 0)
                    {
                        string detail = messages.Find(m => m.Contains("fault") || m.Contains("aborting")) ??
                                        "unknown";
                        problems.Add($"{scene}/{entryName}: faults={game.FaultCount} aborts={game.AbortCount} :: {detail}");
                    }
                }
            }

            Console.WriteLine(
                $"# smoke scenes={scenes} entries={withEntry} frames={frames} faults={faults} aborts={aborts} stubs={stubs}");
            foreach (string problem in problems)
            {
                Console.WriteLine("  " + problem);
            }

            return faults == 0 && aborts == 0 ? 0 : 4;
        }

        private static int PlayFirstSegment(string[] args)
        {
            if (args.Length < 3)
            {
                Console.Error.WriteLine("usage: play <script.cpk> <scenedata.cpk> [maxFramesPerStep] [--walk]");
                return 1;
            }

            int budget = args.Length >= 4 && int.TryParse(args[3], out int parsed) ? parsed : 20000;
            bool trace = Array.IndexOf(args, "--trace") >= 0;
            bool walk = Array.IndexOf(args, "--walk") >= 0;

            using Pal4ScriptLibrary library = new Pal4ScriptLibrary(args[1]);
            using Pal4SceneData sceneData = new Pal4SceneData(args[2]);

            Pal4GameSession game = new Pal4GameSession(library)
            {
                SceneData = sceneData,
            };
            game.Log += message => Console.WriteLine(message);
            game.TraceHostCalls = trace;

            // New-game story state: 10300 is the plot point M01_1_init
            // branches on to play the opening cutscene (func2001).
            game.SetSharedGlobal(0, 10300);

            int lastDialogs = 0;
            bool RunStep(string label, Func<bool> start, int expectedDialogs, uint expectedPlot)
            {
                if (!start())
                {
                    Console.WriteLine($"[play] {label}: FAILED to start");
                    return false;
                }

                int frames = game.RunUntilIdle(budget);
                int dialogs = game.DialogCount - lastDialogs;
                lastDialogs = game.DialogCount;
                Console.WriteLine(
                    $"[play] {label}: frames={frames} dialogs+={dialogs} total={game.DialogCount} " +
                    $"scene={game.Scene}/{game.Block} global0={game.GetSharedGlobal(0)} " +
                    $"canWalk={game.CanWalk} stubs={game.StubbedHostCalls} " +
                    $"faults={game.FaultCount} aborts={game.AbortCount}");
                return game.CanWalk &&
                    game.FaultCount == 0 && game.AbortCount == 0 &&
                    dialogs == expectedDialogs && game.GetSharedGlobal(0) == expectedPlot &&
                    game.Scene == "M01" && game.Block == "1";
            }

            Console.WriteLine("=== step 1: new game, M01/1 opening cutscene ===");
            if (!RunStep("M01/1 init", () => game.StartScene("M01", "1"), 12, 10400))
            {
                return 3;
            }

            Console.WriteLine("=== step 2: pig-demon chase (ev_M01_1_6 -> func2002) ===");
            if (!RunStep("ev_M01_1_6", () => walk
                ? WalkIntoTrigger(game, sceneData, "ev_M01_1_6", Array.Empty<Vector2>())
                : game.FireTrigger("ev_M01_1_6"), 20, 10600))
            {
                return 4;
            }

            Console.WriteLine("=== step 3: cave entrance story (ev_M01_1_7 -> func2003) ===");
            // Authored collision makes the cave approach bend around the canyon.
            Vector2[] caveWaypoints = { new(-34, 1216), new(714, 270) };
            if (!RunStep("ev_M01_1_7", () => walk
                ? WalkIntoTrigger(game, sceneData, "ev_M01_1_7", caveWaypoints)
                : game.FireTrigger("ev_M01_1_7"), 156, 11100))
            {
                return 4;
            }

            string[] expectedTransitions = { "M01/1 -> Q01/Q01", "Q01/Q01 -> M01/1" };
            if (!game.Transitions.SequenceEqual(expectedTransitions))
            {
                Console.WriteLine("[play] unexpected scene transitions");
                return 5;
            }

            if (walk)
            {
                Vector3 before = game.PlayerPosition;
                if (!game.TryWalkPlayer(new Vector2(5, 0)) || game.Vm.IsRunning || before == game.PlayerPosition)
                {
                    Console.WriteLine($"[walk] could not move after returning to {game.Scene}/{game.Block} at {before}");
                    return 5;
                }

                Console.WriteLine($"[walk] control restored in {game.Scene}/{game.Block}: {before} -> {game.PlayerPosition}");
            }

            Console.WriteLine();
            Console.WriteLine("=== summary ===");
            Console.WriteLine(
                $"dialogs={game.DialogCount} scene={game.Scene}/{game.Block} " +
                $"global0={game.GetSharedGlobal(0)} stubs={game.StubbedHostCalls} " +
                $"faults={game.FaultCount} aborts={game.AbortCount}");
            foreach (string transition in game.Transitions)
            {
                Console.WriteLine($"transition: {transition}");
            }

            return game.FaultCount == 0 && game.AbortCount == 0 ? 0 : 5;
        }

        private static bool WalkIntoTrigger(
            Pal4GameSession game, Pal4SceneData sceneData, string triggerName, IReadOnlyList<Vector2> waypoints)
        {
            EvfEvent? trigger = sceneData.FindTrigger("M01", "1", triggerName);
            if (trigger == null || trigger.Vertices.Count == 0)
            {
                return false;
            }

            var target = new Vector2(trigger.Vertices.Average(vertex => vertex.Center.X),
                trigger.Vertices.Average(vertex => vertex.Center.Z));
            Vector2 approach = waypoints.Count == 0
                ? new Vector2(game.PlayerPosition.X, game.PlayerPosition.Z)
                : waypoints[^1];
            // Walk through the EVF plane; its upper and lower edges may not align.
            if (target != approach)
            {
                target += Vector2.Normalize(target - approach) * 20f;
            }

            const float frameSeconds = 1f / 60f;
            const float stepDistance = 260f * frameSeconds;
            int steps = 0;
            foreach (Vector2 goal in waypoints.Append(target))
            {
                while (steps < 2400)
                {
                    Vector3 position = game.PlayerPosition;
                    Vector2 offset = goal - new Vector2(position.X, position.Z);
                    float distance = offset.Length();
                    if (distance < 0.01f)
                    {
                        break;
                    }

                    if (!game.TryWalkPlayer(offset * (Math.Min(stepDistance, distance) / distance)))
                    {
                        Console.WriteLine($"[walk] stopped at {position}, heading for {goal}");
                        return false;
                    }

                    steps++;
                    if (game.Vm.IsRunning)
                    {
                        Console.WriteLine($"[walk] crossed an EVF volume after {steps} steps at {game.PlayerPosition}");
                        return game.Vm.CurrentFunctionName == trigger.Function.Function;
                    }

                    game.Tick(frameSeconds);
                }
            }

            return false;
        }

        private static int DumpRaw(string[] args)
        {
            if (args.Length < 5)
            {
                Console.Error.WriteLine("usage: raw <cpk> <entryPath> <offset> <length>");
                return 1;
            }

            using Pal4CpkArchive archive = Pal4CpkArchive.Open(args[1]);
            Pal4CpkEntry? entry = archive.FindByPath(args[2]) ?? archive.Find(args[2]);
            if (entry == null)
            {
                Console.Error.WriteLine($"entry '{args[2]}' not found");
                return 3;
            }

            byte[] data = archive.ReadAllBytes(entry);
            int offset = Convert.ToInt32(args[3], 16);
            int length = Convert.ToInt32(args[4]);
            for (int i = 0; i < length; i += 16)
            {
                int at = offset + i;
                if (at >= data.Length) break;
                int n = Math.Min(16, data.Length - at);
                Console.Write($"{at:x6}  ");
                for (int b = 0; b < 16; b++)
                {
                    Console.Write(b < n ? $"{data[at + b]:x2} " : "   ");
                }
                Console.Write(" ");
                for (int b = 0; b < n; b++)
                {
                    byte v = data[at + b];
                    Console.Write(v >= 32 && v < 127 ? (char)v : '.');
                }
                Console.WriteLine();
            }

            return 0;
        }

        private static int SaveEntry(string[] args)
        {
            if (args.Length < 4)
            {
                Console.Error.WriteLine("usage: save <cpk> <entryPath> <outputFile>");
                return 1;
            }

            using Pal4CpkArchive archive = Pal4CpkArchive.Open(args[1]);
            Pal4CpkEntry? entry = archive.FindByPath(args[2]) ?? archive.Find(args[2]);
            if (entry == null)
            {
                Console.Error.WriteLine($"entry '{args[2]}' not found");
                return 3;
            }

            byte[] data = archive.ReadAllBytes(entry);
            string? directory = Path.GetDirectoryName(args[3]);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllBytes(args[3], data);
            Console.WriteLine($"{entry.FullPath}\t{data.Length} -> {args[3]}");
            return 0;
        }

        private static int StartMenu(string[] args)
        {
            if (args.Length < 2)
            {
                Console.Error.WriteLine("usage: startmenu <ui.cpk> [width height] [--json out.json]");
                return 1;
            }

            double width = 1280;
            double height = 720;
            int numeric = 0;
            string? jsonPath = null;
            for (int i = 2; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--json", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    jsonPath = args[++i];
                }
                else if (double.TryParse(args[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                {
                    if (numeric == 0) width = value;
                    else if (numeric == 1) height = value;
                    numeric++;
                }
            }

            using Pal4CpkArchive archive = Pal4CpkArchive.Open(args[1]);
            Pal4StartMenuLayout layout = Pal4StartMenuLayout.Build(archive, width, height);
            foreach (Pal4MenuImagePlacement image in layout.Images)
            {
                Console.WriteLine(
                    $"image\t{image.ElementId}\t{image.Set}/{image.Image}\t" +
                    $"screen=({image.X:0},{image.Y:0},{image.Width:0},{image.Height:0})\t" +
                    $"atlas=({image.AtlasX},{image.AtlasY},{image.AtlasWidth},{image.AtlasHeight})");
            }

            foreach ((string set, string path) in layout.AtlasPaths)
            {
                Console.WriteLine($"atlas\t{set}\t{path}");
            }

            foreach (Pal4MenuButtonPlacement button in layout.Buttons)
            {
                Console.WriteLine(
                    $"button\t{button.Id}\tnormal={button.Normal.Set}/{button.Normal.Image}\t" +
                    $"hover={button.Hover?.Set}/{button.Hover?.Image}\t" +
                    $"pressed={button.Pressed?.Set}/{button.Pressed?.Image}");
            }

            Console.WriteLine(
                $"story\t{layout.StoryButton.Id}\t" +
                $"logical=({layout.StoryButton.X:0},{layout.StoryButton.Y:0}," +
                $"{layout.StoryButton.Width:0},{layout.StoryButton.Height:0})\tanchor=bottom_left");
            Console.WriteLine(
                $"# buttons={string.Join(",", layout.Buttons.Select(button => button.Id))} " +
                $"images={layout.Images.Count} scale={layout.Scale:0.###} " +
                "fit=uniform anchors=edges strips=stretched");
            if (jsonPath != null)
            {
                File.WriteAllText(jsonPath, layout.Json);
                Console.WriteLine($"# json -> {jsonPath}");
            }

            return 0;
        }

        private static int DumpUva(string[] args)
        {
            if (args.Length < 3)
            {
                Console.Error.WriteLine("usage: uva <cpk> <entryPath>");
                return 1;
            }

            using Pal4CpkArchive archive = Pal4CpkArchive.Open(args[1]);
            Pal4CpkEntry? entry = archive.FindByPath(args[2]) ?? archive.Find(args[2]);
            if (entry == null)
            {
                Console.Error.WriteLine($"entry '{args[2]}' not found");
                return 3;
            }

            IReadOnlyList<Pal4UvAnimation> animations = UvaFile.Read(archive.ReadAllBytes(entry));
            foreach (Pal4UvAnimation animation in animations)
            {
                Console.WriteLine(
                    $"anim\t{animation.Name}\tduration={animation.Duration:0.###}\t" +
                    $"kf0=({animation.Key0.ScaleX:0.###},{animation.Key0.ScaleY:0.###}," +
                    $"{animation.Key0.OffsetX:0.###},{animation.Key0.OffsetY:0.###})\t" +
                    $"kf1=({animation.Key1.ScaleX:0.###},{animation.Key1.ScaleY:0.###}," +
                    $"{animation.Key1.OffsetX:0.###},{animation.Key1.OffsetY:0.###})");
            }

            Console.WriteLine($"# animations={animations.Count}");
            return 0;
        }

        private static int DdsStats(string[] args)
        {
            if (args.Length < 2)
            {
                Console.Error.WriteLine("usage: ddsstats <cpk> [pathFilter]");
                return 1;
            }

            string filter = args.Length > 2 ? args[2] : string.Empty;
            using Pal4CpkArchive archive = Pal4CpkArchive.Open(args[1]);
            SortedDictionary<string, int> formats = new(StringComparer.OrdinalIgnoreCase);
            List<string> decodeFailures = new();
            int failedDecodes = 0;
            int total = 0;
            int cutouts = 0;
            foreach (Pal4CpkEntry entry in archive.Entries)
            {
                if (!entry.IsFile || entry.IsDeleted) continue;
                if (!entry.FullPath.EndsWith(".dds", StringComparison.OrdinalIgnoreCase)) continue;
                if (filter.Length > 0 && !entry.FullPath.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;

                byte[] data = archive.ReadAllBytes(entry);
                string format = DescribeDds(data);
                formats[format] = formats.GetValueOrDefault(format) + 1;
                total++;
                try
                {
                    if (DdsReader.Read(data).UsesAlphaCutout) cutouts++;
                }
                catch (InvalidDataException error)
                {
                    failedDecodes++;
                    if (decodeFailures.Count < 8) decodeFailures.Add($"{entry.FullPath}: {error.Message}");
                }
            }

            foreach ((string format, int count) in formats)
            {
                Console.WriteLine($"{format}\t{count}");
            }

            foreach (string failure in decodeFailures)
            {
                Console.WriteLine($"decode-failed\t{failure}");
            }

            Console.WriteLine($"# dds={total} formats={formats.Count} cutouts={cutouts} " +
                              $"decodeFailures={failedDecodes}");
            return 0;
        }

        private static string DescribeDds(ReadOnlySpan<byte> data)
        {
            if (data.Length < 128 || !data[..4].SequenceEqual("DDS "u8)) return "invalid";
            uint caps2 = BinaryPrimitives.ReadUInt32LittleEndian(data[112..]);
            if ((caps2 & 0x200) != 0) return "cubemap";
            if ((caps2 & 0x200000) != 0) return "volume";

            uint pixelFlags = BinaryPrimitives.ReadUInt32LittleEndian(data[80..]);
            if ((pixelFlags & 0x4) != 0)
            {
                return System.Text.Encoding.ASCII.GetString(data.Slice(84, 4)).TrimEnd('\0');
            }

            uint bits = BinaryPrimitives.ReadUInt32LittleEndian(data[88..]);
            uint red = BinaryPrimitives.ReadUInt32LittleEndian(data[92..]);
            uint green = BinaryPrimitives.ReadUInt32LittleEndian(data[96..]);
            uint blue = BinaryPrimitives.ReadUInt32LittleEndian(data[100..]);
            uint alpha = BinaryPrimitives.ReadUInt32LittleEndian(data[104..]);
            return $"rgb{bits}/r{red:x}/g{green:x}/b{blue:x}/a{alpha:x}";
        }

        private static int MaterialStats(string[] args)
        {
            if (args.Length < 2)
            {
                Console.Error.WriteLine("usage: matstats <cpk> [pathFilter]");
                return 1;
            }

            string filter = args.Length > 2 ? args[2] : string.Empty;
            using Pal4CpkArchive archive = Pal4CpkArchive.Open(args[1]);
            int dffs = 0;
            int materials = 0;
            int withAlpha = 0;
            SortedSet<string> alphaNames = new(StringComparer.OrdinalIgnoreCase);
            List<string> examples = new();
            foreach (Pal4CpkEntry entry in archive.Entries)
            {
                if (!entry.IsFile || entry.IsDeleted) continue;
                if (!entry.FullPath.EndsWith(".dff", StringComparison.OrdinalIgnoreCase)) continue;
                if (filter.Length > 0 && !entry.FullPath.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;

                dffs++;
                IReadOnlyList<DffClump> clumps = DffReader.Read(archive.ReadAllBytes(entry));
                foreach (DffClump clump in clumps)
                {
                    foreach (DffGeometry geometry in clump.Geometries)
                    {
                        foreach (DffMaterial material in geometry.Materials)
                        {
                            materials++;
                            if (string.IsNullOrEmpty(material.AlphaTextureName)) continue;
                            withAlpha++;
                            alphaNames.Add(material.AlphaTextureName);
                            if (examples.Count < 10)
                            {
                                examples.Add(
                                    $"{entry.FullPath}: tex='{material.TextureName}' alpha='{material.AlphaTextureName}'");
                            }
                        }
                    }
                }
            }

            int resolvable = alphaNames.Count(name => archive.Find(name) is { IsFile: true, IsDeleted: false });
            foreach (string example in examples)
            {
                Console.WriteLine(example);
            }

            Console.WriteLine($"# dffs={dffs} materials={materials} withAlpha={withAlpha} " +
                              $"uniqueAlpha={alphaNames.Count} resolvable={resolvable}");
            return 0;
        }

        private static int Story(string[] args)
        {
            if (args.Length < 3)
            {
                Console.Error.WriteLine(
                    "usage: story <script.cpk> list | story <script.cpk> <id> [frames] [--scenedata <cpk>] [--trace]");
                return 1;
            }

            if (string.Equals(args[2], "list", StringComparison.OrdinalIgnoreCase))
            {
                foreach (Pal4StoryPoint point in Pal4StoryPoints.All)
                {
                    Console.WriteLine(
                        $"{point.Id}\t{point.Label}\t{point.Scene}/{point.Block}\tprogress={point.Progress}");
                }

                return 0;
            }

            Pal4StoryPoint? selected = Pal4StoryPoints.Find(args[2]);
            if (selected == null)
            {
                Console.Error.WriteLine($"story point '{args[2]}' not found");
                return 3;
            }

            int frames = 4000;
            string? sceneCpk = null;
            bool trace = false;
            for (int i = 3; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--trace", StringComparison.OrdinalIgnoreCase))
                {
                    trace = true;
                }
                else if (string.Equals(args[i], "--scenedata", StringComparison.OrdinalIgnoreCase) &&
                         i + 1 < args.Length)
                {
                    sceneCpk = args[++i];
                }
                else if (int.TryParse(args[i], out int parsed))
                {
                    frames = parsed;
                }
            }

            using Pal4ScriptLibrary library = new(args[1]);
            using Pal4SceneData? sceneData = sceneCpk == null ? null : new Pal4SceneData(sceneCpk);
            Pal4GameSession game = new(library)
            {
                SceneData = sceneData,
            };
            game.Log += Console.WriteLine;
            game.TraceHostCalls = trace;

            if (!game.StartAtStoryPoint(selected))
            {
                Console.Error.WriteLine($"story point '{selected.Id}' failed to start");
                return 4;
            }

            game.Run(frames);
            Console.WriteLine(
                $"# story {selected.Id} frames={frames} scene={game.Scene}/{game.Block} " +
                $"global0={game.GetSharedGlobal(0)} dialogs={game.DialogCount} canWalk={game.CanWalk} " +
                $"stubs={game.StubbedHostCalls} faults={game.FaultCount} aborts={game.AbortCount}");
            return game.FaultCount == 0 && game.AbortCount == 0 ? 0 : 5;
        }

        private static int DumpDff(string[] args)
        {
            if (args.Length < 3)
            {
                Console.Error.WriteLine("usage: dff <cpk> <entryPath>");
                return 1;
            }

            using Pal4CpkArchive archive = Pal4CpkArchive.Open(args[1]);
            Pal4CpkEntry? entry = archive.FindByPath(args[2]) ?? archive.Find(args[2]);
            if (entry == null)
            {
                Console.Error.WriteLine($"entry '{args[2]}' not found");
                return 3;
            }

            byte[] data = archive.ReadAllBytes(entry);
            IReadOnlyList<DffClump> clumps = DffReader.Read(data);
            Console.WriteLine($"# {entry.FullPath} ({data.Length} bytes, {clumps.Count} clumps)");
            for (int clumpIndex = 0; clumpIndex < clumps.Count; clumpIndex++)
            {
                DffClump clump = clumps[clumpIndex];
                Console.WriteLine(
                    $"[clump {clumpIndex}] frames={clump.Frames.Count} geometries={clump.Geometries.Count} atomics={clump.Atomics.Count}");
                foreach (DffAtomic atomic in clump.Atomics)
                {
                    Console.WriteLine($"    atomic frame={atomic.Frame} geometry={atomic.Geometry}");
                }

                for (int i = 0; i < clump.Geometries.Count; i++)
                {
                    DffGeometry g = clump.Geometries[i];
                    Console.WriteLine(
                        $"[geo {i}] flags=0x{g.Flags:x8} verts={g.VertexCount} tris={g.TriangleCount} " +
                        $"uv={g.TexCoords.Count} pos={g.Vertices.Count} normals={g.Normals.Count} mats={g.Materials.Count}");
                    foreach (DffMaterial m in g.Materials)
                    {
                        Console.WriteLine($"    material tex='{m.TextureName}' alpha='{m.AlphaTextureName}' user='{m.UserDataName}' color=0x{m.Color:x8}");
                    }

                    if (g.Vertices.Count > 0)
                    {
                        Console.WriteLine($"    v0={g.Vertices[0]}");
                    }
                }
            }

            return 0;
        }

        private static int DumpBsp(string[] args)
        {
            if (args.Length < 3)
            {
                Console.Error.WriteLine("usage: bsp <world.cpk> <entryPath> [--textures]");
                return 1;
            }

            using Pal4WorldAssets? assets = Pal4WorldAssets.Open(args[1], args[2]);
            if (assets == null)
            {
                Console.Error.WriteLine($"entry '{args[2]}' not found");
                return 3;
            }

            BspWorld world = assets.World;
            BspLightmapSettings lightmap = assets.Lighting;
            Console.WriteLine(
                $"# {assets.Path} planes={world.PlaneCount} sectors={world.Sectors.Count} " +
                $"verts={world.Sectors.Sum(sector => sector.Vertices.Length)} " +
                $"tris={world.Sectors.Sum(sector => sector.Triangles.Length)} " +
                $"mats={world.Materials.Count} lightmaps={world.Materials.Count(material => material.LightmapName.Length > 0)}");
            Console.WriteLine($"uv={string.Join(',', world.Sectors.Select(sector => sector.TexCoords.Length).Distinct())} " +
                $"tint={lightmap.Tint} intensity={lightmap.Intensity}");
            return Array.IndexOf(args, "--textures") >= 0 ? VerifyBspTextures(assets) : 0;
        }

        private static int VerifyBspTextures(Pal4WorldAssets assets)
        {
            IReadOnlyList<BspDrawSection> sections = assets.BuildSections();
            int expectedTriangles = assets.World.Sectors.Sum(sector => sector.Triangles.Length);
            int actualTriangles = sections.Sum(section => section.Indices.Count / 3);
            if (actualTriangles != expectedTriangles ||
                sections.Any(section => section.Indices.Any(i => (uint)i >= section.Vertices.Count)))
            {
                throw new InvalidDataException($"BSP material sections include invalid geometry ({actualTriangles}/{expectedTriangles} triangles)");
            }

            string[] diffuse = sections.Select(section => section.Material.Diffuse)
                .Where(name => name.Length > 0).Distinct().ToArray();
            string[] lightmaps = sections.Select(section => section.Material.Lightmap)
                .Where(name => name.Length > 0).Distinct().ToArray();
            int failures = 0;
            int alphaCutouts = 0;
            int pngTextures = 0;
            long bytes = 0;
            void Decode(string name, bool isLightmap)
            {
                try
                {
                    byte[] data = assets.ReadTextureData(name) ?? throw new InvalidDataException("missing in BSP block");
                    if (data.AsSpan().StartsWith("DDS "u8))
                    {
                        DdsImage image = DdsReader.Read(data);
                        if (!isLightmap && image.UsesAlphaCutout) alphaCutouts++;
                        bytes += image.Pixels.LongLength;
                        return;
                    }

                    if (data.Length < 33 || BinaryPrimitives.ReadUInt64BigEndian(data) != 0x89504E470D0A1A0AUL ||
                        !data.AsSpan(12, 4).SequenceEqual("IHDR"u8))
                    {
                        throw new InvalidDataException("expected a DDS or PNG texture");
                    }
                    uint width = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(16));
                    uint height = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(20));
                    if (width is 0 or > 16384 || height is 0 or > 16384)
                    {
                        throw new InvalidDataException("invalid PNG dimensions");
                    }
                    pngTextures++;
                    bytes += (long)width * height * 4;
                }
                catch (Exception error) when (error is InvalidDataException or IOException)
                {
                    Console.Error.WriteLine($"{name}: {error.Message}");
                    failures++;
                }
            }

            foreach (string name in diffuse) Decode(name, isLightmap: false);
            foreach (string name in lightmaps) Decode(name, isLightmap: true);
            Console.WriteLine($"sections={sections.Count} tris={actualTriangles} " +
                $"diffuse={diffuse.Length} lightmaps={lightmaps.Length} alphaCutouts={alphaCutouts} rgbaBytes={bytes} pngTextures={pngTextures} failures={failures}");
            return failures == 0 ? 0 : 4;
        }

        private static int DumpRwbs(string[] args)
        {
            if (args.Length < 3)
            {
                Console.Error.WriteLine("usage: rwbs <cpk> <entryPath> [depth]");
                return 1;
            }

            int depth = args.Length >= 4 && int.TryParse(args[3], out int parsed) ? parsed : 4;
            using Pal4CpkArchive archive = Pal4CpkArchive.Open(args[1]);
            Pal4CpkEntry? entry = archive.FindByPath(args[2]) ?? archive.Find(args[2]);
            if (entry == null)
            {
                Console.Error.WriteLine($"entry '{args[2]}' not found");
                return 3;
            }

            byte[] data = archive.ReadAllBytes(entry);
            Console.WriteLine($"# {entry.FullPath} ({data.Length} bytes)");
            RwbsChunk? root = null;
            try
            {
                root = RwbsReader.ReadChunk(data, 0);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"not RWBS: {error.Message}");
                return 4;
            }

            void Walk(RwbsChunk chunk, int level)
            {
                Console.WriteLine(new string(' ', level * 2) + chunk);
                if (level >= depth ||
                    chunk.Type is not (3 or 6 or 7 or 8 or 9 or 0xa or 0xb or 0xe or 0xf or 0x10 or 0x14 or 0x1a))
                {
                    return;
                }

                foreach (RwbsChunk child in RwbsReader.ReadChildren(data, chunk))
                {
                    Walk(child, level + 1);
                }
            }

            Walk(root!, 0);
            return 0;
        }

        private static int DumpEvf(string[] args)
        {
            if (args.Length < 4)
            {
                Console.Error.WriteLine("usage: evf <scenedata.cpk> <scene> <block>");
                return 1;
            }

            using Pal4SceneData data = new Pal4SceneData(args[1]);
            IReadOnlyList<EvfEvent>? events = data.GetTriggers(args[2], args[3]);
            if (events == null)
            {
                Console.Error.WriteLine($"{args[2]}/{args[3]}: no EVF");
                return 3;
            }

            Console.WriteLine($"# {args[2]}/{args[3]}: {events.Count} events");
            foreach (EvfEvent ev in events)
            {
                Console.WriteLine($"{ev.Name} -> {ev.Function.Scene}/{ev.Function.Block}:{ev.Function.Function} " +
                    $"corners=[{string.Join(", ", ev.Vertices.Select(vertex => vertex.Center))}]");
            }

            return 0;
        }

        private static int RunScene(string[] args)
        {
            if (args.Length < 4)
            {
                Console.Error.WriteLine("usage: run <script.cpk> <scene> <block> [frames] [--trace]");
                return 1;
            }

            string cpk = args[1];
            string scene = args[2];
            string block = args[3];

            int frames = 600;
            bool trace = false;
            bool traceInstructions = false;
            string? functionName = null;
            List<(int Slot, uint Value)> globals = new List<(int, uint)>();
            for (int i = 4; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--fn", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    functionName = args[++i];
                }
                else if (string.Equals(args[i], "--set-global", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    string[] parts = args[++i].Split('=');
                    if (parts.Length == 2 && int.TryParse(parts[0], out int slot) &&
                        uint.TryParse(parts[1], out uint value))
                    {
                        globals.Add((slot, value));
                    }
                }
                else if (string.Equals(args[i], "--trace", StringComparison.OrdinalIgnoreCase))
                {
                    trace = true;
                }
                else if (string.Equals(args[i], "--trace-inst", StringComparison.OrdinalIgnoreCase))
                {
                    traceInstructions = true;
                }
                else if (int.TryParse(args[i], out int parsed))
                {
                    frames = parsed;
                }
            }

            using Pal4ScriptLibrary library = new Pal4ScriptLibrary(cpk);
            Pal4GameSession game = new Pal4GameSession(library)
            {
                TraceHostCalls = trace,
                TraceInstructions = traceInstructions,
            };

            game.Log += message => Console.WriteLine(message);
            game.TraceHostCalls = trace;

            foreach ((int slot, uint value) in globals)
            {
                game.SetSharedGlobal(slot, value);
            }

            bool started = functionName == null
                ? game.StartScene(scene, block)
                : game.StartFunction(scene, functionName);
            if (!started)
            {
                return 3;
            }

            for (int i = 0; i < frames && game.Vm.IsRunning; i++)
            {
                game.Tick(1f / 60f);
                if ((i + 1) % 60 == 0)
                {
                    Console.WriteLine(
                        $"[tick {i + 1}] fn={game.Vm.CurrentFunctionName} sp={game.Vm.Sp} " +
                        $"scene={game.Scene}/{game.Block} player=({game.PlayerPosition.X:0.##},{game.PlayerPosition.Y:0.##},{game.PlayerPosition.Z:0.##}) " +
                        $"dialogs={game.DialogCount} stubs={game.StubbedHostCalls}");
                }
            }

            Console.WriteLine(
                $"# done ticks={game.Ticks} running={game.Vm.IsRunning} fn={game.Vm.CurrentFunctionName} " +
                $"scene={game.Scene}/{game.Block} dialogs={game.DialogCount} stubs={game.StubbedHostCalls} " +
                $"global0={game.GetSharedGlobal(0)} faults={game.FaultCount} aborts={game.AbortCount}");
            foreach (string transition in game.Transitions)
            {
                Console.WriteLine($"# transition {transition}");
            }

            return 0;
        }
    }
}
