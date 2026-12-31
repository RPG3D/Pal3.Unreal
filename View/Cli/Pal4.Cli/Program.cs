namespace Pal4.Cli
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Numerics;
    using System.Text.RegularExpressions;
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
                    case "markup":
                        return Markup(args);
                    case "strrefs":
                        return StringRefs(args);
                    case "disasm":
                        return Disassemble(args);
                    case "effect":
                        return DumpEffect(args);
                    case "hostrefs":
                        return HostRefs(args);
                    case "smoke":
                        return Smoke(args);
                    case "evf":
                        return DumpEvf(args);
                    case "play":
                        return PlayFirstSegment(args);
                    case "serve":
                        return AutomationServer.Run(args);
                    case "rwbs":
                        return DumpRwbs(args);
                    case "dff":
                        return DumpDff(args);
                    case "dffbox":
                        return DumpDffBoxes(args);
                    case "dffcolors":
                        return DumpDffColors(args);
                    case "bsp":
                        return DumpBsp(args);
                    case "raw":
                        return DumpRaw(args);
                    case "cpkget":
                        return ExtractCpkEntry(args);
                    case "cpkls":
                        return ListCpkEntries(args);
                    case "ddsstats":
                        return DdsStats(args);
                    case "matstats":
                        return MaterialStats(args);
                    case "pwy":
                        return DumpPathway(args);
                    case "gob":
                        return DumpGob(args);
                    case "gobscan":
                        return ScanGob(args);
                    case "npc":
                        return DumpNpc(args);
                    case "jump":
                        return ProbeJump(args);
                    case "floor":
                        return FloorScan(args);
                    case "locate":
                        return LocateBlock(args);
                    case "story":
                        return Story(args);
                    case "save":
                        return SaveEntry(args);
                    case "startmenu":
                        return StartMenu(args);
                    case "loadmenu":
                        return LoadMenu(args);
                    case "uva":
                        return DumpUva(args);
                    case "ddsalpha":
                        return DumpDdsAlpha(args);
                    case "saves":
                        return ListSaves(args);
                    case "scaninit":
                        return ScanInits(args);
                    case "scanstory":
                        return ScanStoryPoints(args);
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
            Console.WriteLine("  markup <script.cpk> [module]    convert PAL4 dialog markup to URichTextBlock markup");
            Console.WriteLine("  strrefs <script.cpk> <module> <text>  list functions that push a string");
            Console.WriteLine("  disasm <script.cpk> <module> <fn> [count]  dump instructions");
            Console.WriteLine("  effect <Effect.cpk> <name>      dump a parsed .eft effect");
            Console.WriteLine("  smoke <script.cpk> [frames] [--set-global slot=value]");
            Console.WriteLine("  evf <scenedata.cpk> <scene> <block>");
            Console.WriteLine("  play <script.cpk> <scenedata.cpk> [maxFramesPerStep] [--walk]");
            Console.WriteLine("  serve <script.cpk> <scenedata.cpk> --directory <mailbox>  independent automation server");
            Console.WriteLine("  rwbs <cpk> <entryPath> [depth]");
            Console.WriteLine("  dff <cpk> <entryPath>");
            Console.WriteLine("  bsp <world.cpk> <entryPath> [--textures]");
            Console.WriteLine("  raw <cpk> <entryPath> <offset> <length>");
            Console.WriteLine("  ddsstats <cpk> [pathFilter]     summarize DDS header formats");
            Console.WriteLine("  matstats <cpk> [pathFilter]     summarize DFF material/alpha textures");
            Console.WriteLine("  jump <script.cpk> <scenedata.cpk> <storyId>");
            Console.WriteLine("  floor <script.cpk> <scenedata.cpk> <scene> <block> <x> <y> <z> <angle> <max>");
            Console.WriteLine("  locate <script.cpk> <scenedata.cpk> <scene> <x> <y> <z>");
            Console.WriteLine("  gob <scenedata.cpk> <scene> <block> [filter]");
            Console.WriteLine("  pwy <scenedata.cpk> <scene> <block>");
            Console.WriteLine("  story <script.cpk> list");
            Console.WriteLine("  story <script.cpk> <id> [frames] [--scenedata <cpk>] [--trace]");
            Console.WriteLine("  save <cpk> <entryPath> <outputFile>");
            Console.WriteLine("  startmenu <ui.cpk> [width height] [--json out.json]");
            Console.WriteLine("  loadmenu <ui.cpk> [width height] [--json out.json]");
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

        private static int StringRefs(string[] args)
        {
            if (args.Length < 4)
            {
                Console.Error.WriteLine("usage: strrefs <script.cpk> <module> <text>");
                return 1;
            }

            using Pal4ScriptLibrary library = new Pal4ScriptLibrary(args[1]);
            AsModule? module = library.GetModule(args[2]);
            if (module == null)
            {
                Console.Error.WriteLine($"module '{args[2]}' not found");
                return 1;
            }

            var indexes = new List<int>();
            for (int i = 0; i < module.Strings.Count; i++)
            {
                if (module.Strings[i].Contains(args[3], StringComparison.OrdinalIgnoreCase))
                {
                    indexes.Add(i);
                    Console.WriteLine($"#{i}: {module.Strings[i]}");
                }
            }

            if (indexes.Count == 0)
            {
                Console.WriteLine("# no matching strings");
                return 0;
            }

            foreach (AsFunction function in module.Functions)
            {
                foreach (AsInstruction instruction in function.Instructions)
                {
                    if ((AsOpcode)instruction.Opcode != AsOpcode.Str ||
                        instruction.Operands.Length < 2)
                    {
                        continue;
                    }

                    int index = instruction.Operands[0] | (instruction.Operands[1] << 8);
                    if (!indexes.Contains(index)) continue;
                    Console.WriteLine($"fn={function.Name} off=0x{instruction.Offset:x} str={index}");
                }
            }

            return 0;
        }

        private static int Disassemble(string[] args)
        {
            if (args.Length < 4)
            {
                Console.Error.WriteLine("usage: disasm <script.cpk> <module> <function> [count]");
                return 1;
            }

            using Pal4ScriptLibrary library = new Pal4ScriptLibrary(args[1]);
            AsModule? module = library.GetModule(args[2]);
            if (module == null)
            {
                Console.Error.WriteLine($"module '{args[2]}' not found");
                return 1;
            }

            AsFunction? function = module.Functions.Find(f =>
                f.Name.Equals(args[3], StringComparison.OrdinalIgnoreCase));
            if (function == null)
            {
                Console.Error.WriteLine($"function '{args[3]}' not found");
                return 1;
            }

            int count = args.Length >= 5 && int.TryParse(args[4], out int parsed) ? parsed : 200;
            foreach (AsInstruction instruction in function.Instructions)
            {
                var operands = new List<string>();
                for (int i = 0; i + 3 < instruction.Operands.Length; i += 4)
                {
                    operands.Add(BitConverter.ToUInt32(instruction.Operands, i).ToString());
                }
                Console.WriteLine(
                    $"{instruction.Offset:x4} {(AsOpcode)instruction.Opcode,-12} " +
                    $"raw=[{string.Join(",", instruction.Operands.Select(b => b.ToString("x2")))}] " +
                    $"u32=[{string.Join(",", operands)}]");
                if (--count <= 0) break;
            }

            return 0;
        }

        private static int DumpEffect(string[] args)
        {
            if (args.Length < 3)
            {
                Console.Error.WriteLine("usage: effect <Effect.cpk> <name>");
                return 1;
            }

            using Pal4.Core.Archive.Pal4CpkArchive archive =
                Pal4.Core.Archive.Pal4CpkArchive.Open(args[1]);
            Pal4.Core.Archive.Pal4CpkEntry? entry =
                archive.FindByPath($"script/{args[2]}.eft") ?? archive.Find($"{args[2]}.eft");
            if (entry == null)
            {
                Console.Error.WriteLine($"effect '{args[2]}' not found");
                return 1;
            }

            Pal4EffectDefinition? definition =
                Pal4EffectDefinition.Parse(args[2], archive.ReadAllBytes(entry));
            if (definition == null)
            {
                Console.Error.WriteLine("parse failed");
                return 1;
            }

            Console.WriteLine($"# {definition.Name}: objects={definition.Objects.Count} " +
                              $"lifetime={definition.Lifetime:0.0}");
            foreach (Pal4EffectObject effectObject in definition.Objects)
            {
                Console.WriteLine(
                    $"{effectObject.Kind,-9} texture={effectObject.Texture} " +
                    $"offset=({effectObject.Offset.X:0.#},{effectObject.Offset.Y:0.#},{effectObject.Offset.Z:0.#}) " +
                    $"scale={effectObject.Scale:0.###} size=({effectObject.Width:0.#}x{effectObject.Height:0.#}) " +
                    $"radius=({effectObject.TopRadius:0.#}/{effectObject.BottomRadius:0.#}h{effectObject.CylinderHeight:0.#}) " +
                    $"particles={effectObject.MaxParticles} emit={effectObject.EmitCount}±{effectObject.EmitCountBias} " +
                    $"gap={effectObject.EmitGap:0.##} life={effectObject.Life:0.#}±{effectObject.LifeBias:0.#} " +
                    $"vel={effectObject.InitVelocity:0.#}±{effectObject.InitVelocityBias:0.#} " +
                    $"start=({effectObject.StartSizeX:0.#}x{effectObject.StartSizeY:0.#}) " +
                    $"end=({effectObject.EndSizeX:0.#}x{effectObject.EndSizeY:0.#}) " +
                    $"color={effectObject.StartColor.R},{effectObject.StartColor.G}," +
                    $"{effectObject.StartColor.B},{effectObject.StartColor.A}->" +
                    $"{effectObject.EndColor.R},{effectObject.EndColor.G}," +
                    $"{effectObject.EndColor.B},{effectObject.EndColor.A}");
            }

            return 0;
        }

        private static int HostRefs(string[] args)
        {
            if (args.Length < 3 || !int.TryParse(args[2], out int target))
            {
                Console.Error.WriteLine("usage: hostrefs <script.cpk> <hostIndex>");
                return 1;
            }

            var context = new AsGlobalContext();
            string hostName = target >= 0 && target < context.Functions.Count
                ? context.Functions[target].Name
                : "?";
            Console.WriteLine($"# host #{target} {hostName}");
            using Pal4ScriptLibrary library = new Pal4ScriptLibrary(args[1]);
            int hits = 0;
            foreach (Pal4CpkEntry entry in library.Entries)
            {
                if (!entry.FullPath.EndsWith(".csb", StringComparison.OrdinalIgnoreCase)) continue;
                string moduleName = Path.GetFileNameWithoutExtension(entry.FullPath);
                AsModule? module = library.GetModule(moduleName);
                if (module == null) continue;
                foreach (AsFunction function in module.Functions)
                {
                    foreach (AsInstruction instruction in function.Instructions)
                    {
                        if ((AsOpcode)instruction.Opcode != AsOpcode.CallSys ||
                            instruction.Operands.Length < 4)
                        {
                            continue;
                        }

                        int operand = BitConverter.ToInt32(instruction.Operands, 0);
                        if (-operand - 1 != target) continue;
                        Console.WriteLine($"fn={moduleName}.{function.Name} off=0x{instruction.Offset:x}");
                        hits++;
                    }
                }
            }

            Console.WriteLine($"# hits={hits}");
            return 0;
        }

        private static int Markup(string[] args)
        {
            if (args.Length < 2)
            {
                Console.Error.WriteLine("usage: markup <script.cpk> [module]");
                return 1;
            }

            string? onlyModule = args.Length >= 3 ? args[2] : null;
            using Pal4ScriptLibrary library = new Pal4ScriptLibrary(args[1]);
            int scanned = 0;
            int tagged = 0;
            var tagCounts = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (Pal4CpkEntry entry in library.Entries)
            {
                if (!entry.FullPath.EndsWith(".csb", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string moduleName = Path.GetFileNameWithoutExtension(entry.FullPath);
                if (onlyModule != null &&
                    !moduleName.Equals(onlyModule, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                AsModule? module = library.GetModule(moduleName);
                if (module == null)
                {
                    continue;
                }

                foreach (string text in module.Strings)
                {
                    scanned++;
                    if (!text.Contains('<'))
                    {
                        continue;
                    }

                    bool recognized = false;
                    foreach (Match match in Regex.Matches(text, "<(/?)(colour|color|dc[0-3]|br)\\b",
                                 RegexOptions.IgnoreCase))
                    {
                        string tag = match.Groups[2].Value.ToLowerInvariant();
                        tagCounts[tag] = tagCounts.TryGetValue(tag, out int count) ? count + 1 : 1;
                        recognized = true;
                    }

                    if (!recognized)
                    {
                        continue;
                    }

                    tagged++;
                    Console.WriteLine($"[{moduleName}] {text}");
                    Console.WriteLine($"  -> {Pal4DialogMarkup.ToUnrealMarkup(text)}");
                }
            }

            Console.WriteLine($"# scanned={scanned} tagged={tagged}");
            foreach (KeyValuePair<string, int> pair in tagCounts)
            {
                Console.WriteLine($"# {pair.Key}={pair.Value}");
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
            int hostTotal = 0;
            int hostImplemented = 0;
            Dictionary<string, int> stubCounts = new(StringComparer.Ordinal);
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
                    hostTotal = game.HostFunctionCount;
                    hostImplemented = game.ImplementedHostFunctionCount;
                    foreach (KeyValuePair<string, int> pair in game.StubHostCallCounts)
                    {
                        stubCounts.TryGetValue(pair.Key, out int seen);
                        stubCounts[pair.Key] = seen + pair.Value;
                    }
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
            if (hostTotal > 0)
            {
                Console.WriteLine(
                    $"# host api hosts={hostTotal} implemented={hostImplemented} " +
                    $"missing={hostTotal - hostImplemented} stubbedApis={stubCounts.Count}");
                List<KeyValuePair<string, int>> ranked = new(stubCounts);
                ranked.Sort((a, b) => a.Value != b.Value
                    ? b.Value.CompareTo(a.Value)
                    : string.CompareOrdinal(a.Key, b.Key));
                foreach (KeyValuePair<string, int> pair in ranked)
                {
                    Console.WriteLine($"  stub {pair.Key} x{pair.Value}");
                }
            }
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

        private static int ExtractCpkEntry(string[] args)
        {
            if (args.Length < 4)
            {
                Console.Error.WriteLine("usage: cpkget <cpk> <entryPath> <outFile>");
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
            File.WriteAllBytes(args[3], data);
            Console.WriteLine($"wrote {data.Length} bytes to {args[3]}");
            return 0;
        }

        private static int ListCpkEntries(string[] args)
        {
            if (args.Length < 2)
            {
                Console.Error.WriteLine("usage: cpkls <cpk> [filter]");
                return 1;
            }

            string filter = args.Length > 2 ? args[2] : string.Empty;
            using Pal4CpkArchive archive = Pal4CpkArchive.Open(args[1]);
            foreach (Pal4CpkEntry entry in archive.Entries)
            {
                if (filter.Length > 0 &&
                    entry.FullPath.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                Console.WriteLine($"{entry.FullPath}\t{entry.OriginSize}\t{(entry.IsFile ? "file" : "dir")}");
            }

            return 0;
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

        private static int LoadMenu(string[] args)
        {
            if (args.Length < 2)
            {
                Console.Error.WriteLine("usage: loadmenu <ui.cpk> [width height] [--json out.json]");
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
            Pal4LoadMenuLayout layout = Pal4LoadMenuLayout.Build(archive, width, height);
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
                    $"button\t{button.Id}\ttext={button.Text}\t" +
                    $"screen=({button.X:0},{button.Y:0},{button.Width:0},{button.Height:0})\t" +
                    $"normal={button.Normal.Set}/{button.Normal.Image}\t" +
                    $"hover={button.Hover?.Set}/{button.Hover?.Image}\t" +
                    $"pressed={button.Pressed?.Set}/{button.Pressed?.Image}");
            }

            foreach (Pal4LoadRowPlacement row in layout.Rows)
            {
                Console.WriteLine(
                    $"row\t{row.Slot}\tbutton={row.ButtonId}\t" +
                    $"screen=({row.X:0},{row.Y:0},{row.Width:0},{row.Height:0})\t" +
                    $"thumb=({row.ThumbX:0},{row.ThumbY:0},{row.ThumbWidth:0},{row.ThumbHeight:0})");
            }

            Console.WriteLine(
                $"# rows={layout.Rows.Count} buttons={layout.Buttons.Count} " +
                $"images={layout.Images.Count} scale={layout.Scale:0.###} " +
                $"dialog=({layout.DialogX:0},{layout.DialogY:0})");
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

        private static int DumpPathway(string[] args)
        {
            if (args.Length < 4)
            {
                Console.Error.WriteLine("usage: pwy <scenedata.cpk> <scene> <block>");
                return 1;
            }

            using Pal4CpkArchive archive = Pal4CpkArchive.Open(args[1]);
            Pal4CpkEntry? entry = archive.FindByPath($"{args[2]}/{args[3]}/pathway.pwy");
            if (entry == null)
            {
                Console.Error.WriteLine("pathway.pwy not found");
                return 3;
            }

            byte[] data = archive.ReadAllBytes(entry);
            int p = 0;
            uint count = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p, 4)); p += 4;
            Console.WriteLine($"# {args[2]}/{args[3]} paths={count} bytes={data.Length}");
            if (count > 10000) throw new InvalidDataException("Too many PWY paths.");
            for (int i = 0; i < count; i++)
            {
                if (p + 4 > data.Length) throw new InvalidDataException("Truncated PWY name length.");
                int len = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p, 4)); p += 4;
                if (len <= 0 || len > 512 || p + len + 13 > data.Length) throw new InvalidDataException("Invalid PWY record.");
                string name = System.Text.Encoding.GetEncoding(936).GetString(data, p, len).TrimEnd('\0'); p += len;
                uint flag = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p, 4)); p += 4;
                float u1 = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(p, 4)); p += 4;
                // This field is ONE byte. Treating it as u32 misaligned all
                // counts/coordinates. Semantic names remain unknown; the
                // record layout consumes all 123 local PWY files exactly.
                byte u2 = data[p++];
                uint points = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p, 4)); p += 4;
                if (points > (data.Length - p) / 12) throw new InvalidDataException("Truncated PWY points.");
                Console.WriteLine($"{name}	flag={flag} u1={u1} u2={u2} points={points}");
                for (int k = 0; k < points && p + 12 <= data.Length; k++)
                {
                    float x = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(p, 4));
                    float y = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(p + 4, 4));
                    float z = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(p + 8, 4));
                    p += 12;
                    Console.WriteLine($"    ({x:0.#},{y:0.#},{z:0.#})");
                }
            }

            if (p != data.Length) throw new InvalidDataException("Trailing PWY data.");
            return 0;
        }

        private static int ScanGob(string[] args)
        {
            if (args.Length < 3)
            {
                Console.Error.WriteLine("usage: gobscan <scenedata.cpk> <nameOrModel> [kind]");
                return 1;
            }

            string filter = args[2];
            string kindFilter = args.Length > 3 ? args[3] : string.Empty;
            using Pal4CpkArchive archive = Pal4CpkArchive.Open(args[1]);
            foreach (Pal4CpkEntry entry in archive.Entries)
            {
                if (!entry.IsFile || entry.IsDeleted ||
                    !entry.FullPath.EndsWith("/GameObjs.gob", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string[] parts = entry.FullPath.Split('/');
                if (parts.Length != 3)
                {
                    continue;
                }

                string scene = parts[0];
                string block = parts[1];
                IReadOnlyList<GobPlacement> objects = GobReader.Read(archive.ReadAllBytes(entry));
                foreach (GobPlacement obj in objects)
                {
                    if (obj.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0 &&
                        obj.Model.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }

                    if (kindFilter.Length > 0 &&
                        !string.Equals(obj.Kind.ToString(), kindFilter, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    Console.WriteLine(
                        $"{scene}/{block}\t{obj.Name}\t{obj.Model}\t{obj.Kind}" +
                        $"\t({obj.Position.X:0.#},{obj.Position.Y:0.#},{obj.Position.Z:0.#})" +
                        $"\tfolder={obj.Folder}\tvisible={obj.InitiallyVisible}");
                }
            }

            return 0;
        }

        private static int DumpGob(string[] args)
        {
            if (args.Length < 4)
            {
                Console.Error.WriteLine("usage: gob <scenedata.cpk> <scene> <block> [filter]");
                return 1;
            }

            string filter = args.Length > 4 ? args[4] : string.Empty;
            using Pal4SceneData data = new(args[1]);
            Pal4ScenePopulation population = data.GetPopulation(args[2], args[3], args[3]);
            Console.WriteLine(
                $"# {args[2]}/{args[3]} gob={population.Objects.Count} npc={population.Npcs.Count} filter='{filter}'");
            foreach (GobPlacement obj in population.Objects)
            {
                if (filter.Length > 0 &&
                    obj.Model.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0 &&
                    obj.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                string parameters = obj.Parameters == null ? string.Empty :
                    string.Join("; ", System.Linq.Enumerable.Select(obj.Parameters,
                        pair => pair.Key + "=" + (pair.Value?.ToString() ?? "null")));
                Console.WriteLine(
                    $"{obj.Name}	{obj.Model}	{obj.Kind}	({obj.Position.X:0.#},{obj.Position.Y:0.#},{obj.Position.Z:0.#})" +
                    $"	rot=({obj.Rotation.X:0.#},{obj.Rotation.Y:0.#},{obj.Rotation.Z:0.#})	scale={obj.Scale:0.###}" +
                    $"	examine={obj.ExamineFunction}	visible={obj.InitiallyVisible}	dist={obj.InteractionDistance:0.#}" +
                    $"	folder={obj.Folder}" +
                    (parameters.Length > 0 ? "	" + parameters : string.Empty));
            }

            return 0;
        }

        private static int DumpNpc(string[] args)
        {
            if (args.Length < 4)
            {
                Console.Error.WriteLine("usage: npc <scenedata.cpk> <scene> <block> [filter]");
                return 1;
            }

            string filter = args.Length > 4 ? args[4] : string.Empty;
            using Pal4SceneData data = new(args[1]);
            Pal4ScenePopulation population = data.GetPopulation(args[2], args[3], args[3]);
            Console.WriteLine($"# {args[2]}/{args[3]} npc={population.Npcs.Count} filter='{filter}'");
            foreach (NpcPlacement npc in population.Npcs)
            {
                if (filter.Length > 0 &&
                    npc.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0 &&
                    npc.Model.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0 &&
                    npc.TalkFunction.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                Console.WriteLine(
                    $"{npc.Name}	{npc.Model}	talk={npc.TalkFunction}	" +
                    $"({npc.Position.X:0.#},{npc.Position.Y:0.#},{npc.Position.Z:0.#})	" +
                    $"visible={npc.InitiallyVisible}	idle={npc.IdleAnimation}");
            }

            return 0;
        }

        private static int ProbeJump(string[] args)
        {
            if (args.Length < 4)
            {
                Console.Error.WriteLine("usage: jump <script.cpk> <scenedata.cpk> <storyId>");
                return 1;
            }

            using Pal4ScriptLibrary library = new(args[1]);
            using Pal4SceneData sceneData = new(args[2]);
            Pal4GameSession game = new(library) { SceneData = sceneData };
            string label;
            if (args.Length >= 8)
            {
                string scene = args[3];
                string block = args[4];
                var position = new System.Numerics.Vector3(
                    float.Parse(args[5], System.Globalization.CultureInfo.InvariantCulture),
                    float.Parse(args[6], System.Globalization.CultureInfo.InvariantCulture),
                    float.Parse(args[7], System.Globalization.CultureInfo.InvariantCulture));
                game.StartScene(scene, block);
                game.DebugSetPlayerPosition(position);
                label = $"{scene}/{block}";
            }
            else
            {
                Pal4StoryPoint? point = Pal4StoryPoints.Find(args[3]);
                if (point == null)
                {
                    Console.Error.WriteLine($"story point '{args[3]}' not found");
                    return 3;
                }

                game.StartAtStoryPoint(point);
                label = point.Id;
            }

            Console.WriteLine(
                $"# {label} scene={game.Scene}/{game.Block} pos=({game.PlayerPosition.X:0.#},{game.PlayerPosition.Y:0.#},{game.PlayerPosition.Z:0.#}) " +
                $"angle={game.PlayerAngle:0.#} canWalk={game.CanWalk} zone={game.JumpZoneName}");
            // Nearby GOB objects: jumpable trunks are props, not block-wall
            // triangles, so the geometric probe alone cannot see them.
            if (game.Scene is { } probeScene && game.Block is { } probeBlock)
            {
                Pal4ScenePopulation population = sceneData.GetPopulation(probeScene, probeBlock, probeBlock);
                var nearby = new System.Collections.Generic.List<(GobPlacement Obj, float Distance)>();
                foreach (GobPlacement obj in population.Objects)
                {
                    float distance = System.Numerics.Vector3.Distance(obj.Position, game.PlayerPosition);
                    if (distance < 500f) nearby.Add((obj, distance));
                }
                nearby.Sort((a, b) => a.Distance.CompareTo(b.Distance));
                Console.WriteLine($"# nearby GOB objects (<500): {nearby.Count}");
                foreach ((GobPlacement obj, float distance) in nearby)
                {
                    string parameters = obj.Parameters == null ? "" :
                        string.Join(",", System.Linq.Enumerable.Select(obj.Parameters.Keys, k => k));
                    Console.WriteLine(
                        $"gob {obj.Name} model={obj.Model} kind={obj.Kind} dist={distance:0.#} " +
                        $"pos=({obj.Position.X:0.#},{obj.Position.Y:0.#},{obj.Position.Z:0.#}) [{parameters}]");
                }
            }

            int hits = 0;
            for (float angle = 0; angle < 360; angle += 30)
            {
                bool found = game.ProbeJumpRaw(angle, out Vector3 landing, out Pal4JumpProbe probe);
                if (found) hits++;
                Console.WriteLine(
                    $"angle {angle,3:0}  {(found ? "JUMP" : "    ")}  {probe}  " +
                    $"landing=({landing.X:0.#},{landing.Y:0.#},{landing.Z:0.#})");
            }

            int leaps = 0;
            for (float angle = 0; angle < 360; angle += 30)
            {
                bool found = game.ProbeLeapRaw(angle, 320f, out Vector3 leapLanding, out float leapDistance);
                if (found) leaps++;
                Console.WriteLine(
                    $"leap  {angle,3:0}  {(found ? "LAND" : "    ")}  dist={leapDistance:0.#}  " +
                    $"landing=({leapLanding.X:0.#},{leapLanding.Y:0.#},{leapLanding.Z:0.#})");
            }

            // Floor scan in the +X direction (angle 90) at the wall001 test spot.
            for (float distance = 120; distance <= 360; distance += 20)
            {
                var f = new System.Numerics.Vector2(1f, 0f);
                System.Numerics.Vector3 p0 = game.PlayerPosition;
                var sample = new System.Numerics.Vector3(p0.X + distance, p0.Y, p0.Z);
                bool hit = game.DebugSampleFloor(sample, out float floorY);
                Console.WriteLine($"floor +X {distance,4:0}  {(hit ? $"y={floorY:0.#} (dy={floorY - p0.Y:0.#})" : "none")}");
            }

            Console.WriteLine($"# directions with a jump spot: {hits}");
            return 0;
        }

        private static int FloorScan(string[] args)
        {
            if (args.Length < 10)
            {
                Console.Error.WriteLine(
                    "usage: floor <script.cpk> <scenedata.cpk> <scene> <block> <x> <y> <z> <angle> <max>");
                return 1;
            }

            using Pal4ScriptLibrary library = new(args[1]);
            using Pal4SceneData sceneData = new(args[2]);
            Pal4GameSession game = new(library) { SceneData = sceneData };
            string scene = args[3];
            string block = args[4];
            var position = new Vector3(
                float.Parse(args[5], CultureInfo.InvariantCulture),
                float.Parse(args[6], CultureInfo.InvariantCulture),
                float.Parse(args[7], CultureInfo.InvariantCulture));
            float angle = float.Parse(args[8], CultureInfo.InvariantCulture);
            float max = float.Parse(args[9], CultureInfo.InvariantCulture);
            game.StartScene(scene, block);
            game.DebugSetPlayerPosition(position);
            float radians = angle * (MathF.PI / 180f);
            var forward = new Vector2(MathF.Sin(radians), MathF.Cos(radians));
            Console.WriteLine(
                $"# floor scan {scene}/{block} pos=({position.X:0.#},{position.Y:0.#},{position.Z:0.#}) angle={angle:0.#}");
            for (float distance = 15f; distance <= max; distance += 15f)
            {
                var sample = new Vector3(
                    position.X + forward.X * distance, position.Y, position.Z + forward.Y * distance);
                bool hit = game.DebugSampleFloor(sample, 1000f, out float floorY);
                Console.WriteLine(hit
                    ? $"d={distance,4:0}  y={floorY:0.#} (dy={floorY - position.Y:0.#})"
                    : $"d={distance,4:0}  none");
            }

            return 0;
        }

        private static int LocateBlock(string[] args)
        {
            if (args.Length < 7)
            {
                Console.Error.WriteLine("usage: locate <script.cpk> <scenedata.cpk> <scene> <x> <y> <z>");
                return 1;
            }

            using Pal4ScriptLibrary library = new(args[1]);
            using Pal4SceneData sceneData = new(args[2]);
            Pal4GameSession game = new(library) { SceneData = sceneData };
            string scene = args[3];
            var position = new Vector3(
                float.Parse(args[4], CultureInfo.InvariantCulture),
                float.Parse(args[5], CultureInfo.InvariantCulture),
                float.Parse(args[6], CultureInfo.InvariantCulture));
            var blocks = new List<string>();
            using (Pal4CpkArchive archive = Pal4CpkArchive.Open(args[2]))
            {
                string prefix = scene + "/";
                foreach (Pal4CpkEntry entry in archive.Entries)
                {
                    string path = entry.FullPath;
                    if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    int slash = path.IndexOf('/', prefix.Length);
                    if (slash < 0) continue;
                    string block = path.Substring(prefix.Length, slash - prefix.Length);
                    if (!path.EndsWith("/" + block + "_floor.dff", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!blocks.Contains(block)) blocks.Add(block);
                }
            }

            Console.WriteLine(
                $"# locate {scene} ({position.X:0.#},{position.Y:0.#},{position.Z:0.#}) blocks={string.Join(",", blocks)}");
            foreach (string block in blocks)
            {
                game.StartScene(scene, block);
                game.DebugSetPlayerPosition(position);
                if (game.DebugSampleFloor(position, 600f, out float floorY))
                {
                    Console.WriteLine($"{scene}/{block}\tfloorY={floorY:0.##}\tdy={floorY - position.Y:0.##}");
                }
                else
                {
                    Console.WriteLine($"{scene}/{block}\tno-floor");
                }
            }

            return 0;
        }

        private static int ScanInits(string[] args)
        {
            if (args.Length < 2)
            {
                Console.Error.WriteLine("usage: scaninit <script.cpk>");
                return 1;
            }

            using Pal4ScriptLibrary library = new(args[1]);
            List<(string Name, AsModule Module)> modules = CollectModules(library, args[1]);

            int total = 0;
            foreach ((string name, AsModule module) in modules)
            {
                foreach (AsFunction function in module.Functions)
                {
                    if (!function.Name.EndsWith("_init", StringComparison.Ordinal)) continue;
                    List<uint> thresholds = ExtractProgressThresholds(function);
                    if (thresholds.Count == 0) continue;
                    total += thresholds.Count;
                    Console.WriteLine($"{name}\t{function.Name}\t{string.Join(",", thresholds)}");
                }
            }

            Console.WriteLine($"# {total} progress thresholds");
            return 0;
        }

        private static List<(string Name, AsModule Module)> CollectModules(Pal4ScriptLibrary library, string cpk)
        {
            var modules = new List<(string Name, AsModule Module)>();
            using Pal4CpkArchive archive = Pal4CpkArchive.Open(cpk);
            foreach (Pal4CpkEntry entry in archive.Entries)
            {
                if (!entry.IsFile || entry.IsDeleted ||
                    !entry.FullPath.EndsWith(".csb", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string name = Path.GetFileNameWithoutExtension(entry.FullPath);
                AsModule? module = library.GetModule(name);
                if (module != null) modules.Add((name, module));
            }

            return modules;
        }

        /// <summary>
        /// Runs every init function once per progress threshold found in its
        /// bytecode and records the resulting scene/block/position. This
        /// enumerates checkpoints from the scripts alone (no save files).
        /// </summary>
        private static int ScanStoryPoints(string[] args)
        {
            if (args.Length < 2)
            {
                Console.Error.WriteLine(
                    "usage: scanstory <script.cpk> [--scenedata <cpk>] [frames]");
                return 1;
            }

            string? sceneCpk = null;
            int frames = 1500;
            for (int i = 2; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--scenedata", StringComparison.OrdinalIgnoreCase) &&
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
            List<(string Name, AsModule Module)> modules = CollectModules(library, args[1]);

            var candidates = new List<(string Scene, string Block, uint Progress)>();
            foreach ((string name, AsModule module) in modules)
            {
                foreach (AsFunction function in module.Functions)
                {
                    if (!function.Name.EndsWith("_init", StringComparison.Ordinal)) continue;
                    string block = function.Name[..^5];
                    if (block.StartsWith(name + "_", StringComparison.OrdinalIgnoreCase))
                    {
                        block = block[(name.Length + 1)..];
                    }

                    if (block.Length == 0) continue;
                    foreach (uint progress in ExtractProgressThresholds(function))
                    {
                        candidates.Add((name, block, progress));
                    }
                }
            }

            candidates.Sort((a, b) =>
            {
                int scene = string.CompareOrdinal(a.Scene, b.Scene);
                if (scene != 0) return scene;
                int block = string.CompareOrdinal(a.Block, b.Block);
                return block != 0 ? block : a.Progress.CompareTo(b.Progress);
            });

            Console.WriteLine("scene/block\tprogress\tpos\tdialogs\tcanWalk");
            var seen = new HashSet<(string Scene, string Block, int X, int Y, int Z)>();
            int accepted = 0;
            foreach ((string scene, string block, uint progress) in candidates)
            {
                // A fresh session per candidate: aborts, script state and the
                // player position must not leak between runs.
                Pal4GameSession run = new(library) { SceneData = sceneData };
                bool started;
                try
                {
                    started = run.StartScene(scene, block);
                }
                catch (Exception error) when (error is InvalidDataException or IOException)
                {
                    continue;
                }

                if (!started) continue;
                run.SetSharedGlobal(0, progress);
                run.RunUntilIdle(frames);
                if (run.FaultCount != 0 || run.AbortCount != 0) continue;
                if (!run.CanWalk || run.Scene != scene || run.Block != block) continue;
                Vector3 position = run.PlayerPosition;
                bool guessed = false;
                if (MathF.Abs(position.X) + MathF.Abs(position.Y) + MathF.Abs(position.Z) < 1f &&
                    sceneData?.GetTriggers(scene, block) is { Count: > 0 } triggers)
                {
                    // The init branch does not place the player: use the first
                    // ground-level EVF trigger corner as a plausible spawn.
                    EvfEvent? pick = null;
                    foreach (EvfEvent candidate in triggers)
                    {
                        if (candidate.Vertices.Count > 0 &&
                            !string.IsNullOrEmpty(candidate.Function.Function))
                        {
                            pick = candidate;
                            break;
                        }
                    }

                    pick ??= triggers[0].Vertices.Count > 0 ? triggers[0] : null;
                    if (pick != null)
                    {
                        Vec3f corner = pick.Vertices[0].Center;
                        position = new Vector3(corner.X, corner.Y, corner.Z);
                        guessed = true;
                    }
                }

                var key = (scene, block, (int)MathF.Round(position.X),
                    (int)MathF.Round(position.Y), (int)MathF.Round(position.Z));
                if (!seen.Add(key)) continue;
                accepted++;
                Console.WriteLine(
                    $"{scene}/{block}\t{progress}\t({position.X:0.#},{position.Y:0.#},{position.Z:0.#})\t" +
                    $"{run.DialogCount}\t{run.CanWalk}\t{(guessed ? "evf-spawn" : "script-spawn")}");
            }

            Console.WriteLine($"# {accepted} script-derived checkpoints (from {candidates.Count} candidates)");
            return 0;
        }

        /// <summary>
        /// Finds constants compared against shared global slot 0 (the story
        /// progress): <c>Rdga4/Pga -1</c> followed by <c>Cmpii/Cmpi/Cmpif</c>.
        /// </summary>
        private static List<uint> ExtractProgressThresholds(AsFunction function)
        {
            var values = new List<uint>();
            IReadOnlyList<AsInstruction> instructions = function.Instructions;
            for (int i = 0; i + 1 < instructions.Count; i++)
            {
                AsInstruction current = instructions[i];
                if (current.Opcode != (byte)AsOpcode.Rdga4 && current.Opcode != (byte)AsOpcode.Pga)
                {
                    continue;
                }

                if (current.Operands.Length < 4 ||
                    BinaryPrimitives.ReadInt32LittleEndian(current.Operands) != -1)
                {
                    continue;
                }

                AsInstruction next = instructions[i + 1];
                long value;
                if (next.Opcode is (byte)AsOpcode.Cmpii or (byte)AsOpcode.Cmpi)
                {
                    if (next.Operands.Length < 4) continue;
                    value = BinaryPrimitives.ReadInt32LittleEndian(next.Operands);
                }
                else if (next.Opcode == (byte)AsOpcode.Cmpif)
                {
                    if (next.Operands.Length < 4) continue;
                    float numeric = BinaryPrimitives.ReadSingleLittleEndian(next.Operands);
                    if (!float.IsFinite(numeric) || numeric != MathF.Floor(numeric)) continue;
                    value = (long)numeric;
                }
                else
                {
                    continue;
                }

                if (value is < 10000 or > 200000) continue;
                if (!values.Contains((uint)value)) values.Add((uint)value);
            }

            values.Sort();
            return values;
        }

        private static int ListSaves(string[] args)
        {
            if (args.Length < 2)
            {
                Console.Error.WriteLine("usage: saves <gamedataDir|saveDir>");
                return 1;
            }

            IReadOnlyList<Pal4SaveSlot> slots = Pal4SaveFile.Enumerate(args[1]);
            Console.WriteLine($"# {slots.Count} save slots from {args[1]}");
            foreach (Pal4SaveSlot slot in slots)
            {
                Console.WriteLine(
                    $"{slot.Index}\t{slot.Title}\tprogress={slot.Progress}\t{slot.Scene}/{slot.Block}\t" +
                    $"pos=({slot.Position.X:0.#},{slot.Position.Y:0.#},{slot.Position.Z:0.#})");
            }

            return 0;
        }

        private static int DumpDdsAlpha(string[] args)
        {
            if (args.Length < 2)
            {
                Console.Error.WriteLine("usage: ddsalpha <file.dds>");
                return 1;
            }

            byte[] data = File.ReadAllBytes(args[1]);
            DdsImage image = DdsReader.Read(data);
            long alpha = 0;
            int min = 255, max = 0;
            int count = image.Pixels.Length / 4;
            for (int i = 3; i < image.Pixels.Length; i += 4)
            {
                int value = image.Pixels[i];
                alpha += value;
                min = Math.Min(min, value);
                max = Math.Max(max, value);
            }

            Console.WriteLine(
                $"{args[1]} {image.Width}x{image.Height} pixels alpha avg={alpha / Math.Max(1, count)} " +
                $"min={min} max={max} cutout={image.UsesAlphaCutout}");
            return 0;
        }

        private static int DumpDffBoxes(string[] args)
        {
            if (args.Length < 3)
            {
                Console.Error.WriteLine("usage: dffbox <world.cpk> <entryPath>");
                return 1;
            }

            string dffPath = args[2].Replace('\\', '/');
            int slash = dffPath.IndexOf('/');
            if (slash < 0)
            {
                Console.Error.WriteLine("entryPath must be <block>/<file>");
                return 1;
            }

            string block = dffPath[..slash];
            using Pal4WorldAssets? assets = Pal4WorldAssets.Open(args[1], $"{block}/{block}.bsp");
            if (assets == null)
            {
                Console.Error.WriteLine($"cannot open {block}/{block}.bsp");
                return 3;
            }

            IReadOnlyList<BspDrawSection>? sections = assets.ReadDffSections(dffPath);
            if (sections == null)
            {
                Console.Error.WriteLine($"entry '{dffPath}' not found");
                return 3;
            }

            Console.WriteLine($"# {dffPath} sections={sections.Count}");
            for (int i = 0; i < sections.Count; i++)
            {
                BspDrawSection section = sections[i];
                float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
                float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
                foreach (BspDrawVertex vertex in section.Vertices)
                {
                    minX = MathF.Min(minX, vertex.Position.X);
                    minY = MathF.Min(minY, vertex.Position.Y);
                    minZ = MathF.Min(minZ, vertex.Position.Z);
                    maxX = MathF.Max(maxX, vertex.Position.X);
                    maxY = MathF.Max(maxY, vertex.Position.Y);
                    maxZ = MathF.Max(maxZ, vertex.Position.Z);
                }

                Console.WriteLine(
                    $"section {i}\tmat={section.Material.Diffuse}\tuser={section.Material.Name}\t" +
                    $"verts={section.Vertices.Count}\ttris={section.Indices.Count / 3}\t" +
                    $"bbox=({minX:0.#},{minY:0.#},{minZ:0.#})-({maxX:0.#},{maxY:0.#},{maxZ:0.#})");
            }

            return 0;
        }

        private static int DumpDffColors(string[] args)
        {
            if (args.Length < 3)
            {
                Console.Error.WriteLine("usage: dffcolors <cpk> <entryPath>");
                return 1;
            }

            using Pal4CpkArchive archive = Pal4CpkArchive.Open(args[1]);
            Pal4CpkEntry? entry = archive.FindByPath(args[2]) ?? archive.Find(args[2]);
            if (entry == null)
            {
                Console.Error.WriteLine($"entry '{args[2]}' not found");
                return 3;
            }

            IReadOnlyList<DffClump> clumps = DffReader.Read(archive.ReadAllBytes(entry));
            for (int c = 0; c < clumps.Count; c++)
            {
                for (int g = 0; g < clumps[c].Geometries.Count; g++)
                {
                    DffGeometry geometry = clumps[c].Geometries[g];
                    string materials = string.Join(",", geometry.Materials.Select(m => m.TextureName));
                    if (geometry.VertexColors.Count == 0)
                    {
                        Console.WriteLine($"clump {c} geo {g}\tmats={materials}\tno-vertex-colors");
                        continue;
                    }

                    long r = 0, g2 = 0, b = 0, a = 0;
                    int amin = 255, amax = 0;
                    foreach (uint color in geometry.VertexColors)
                    {
                        r += color & 0xff;
                        g2 += (color >> 8) & 0xff;
                        b += (color >> 16) & 0xff;
                        int alpha = (int)((color >> 24) & 0xff);
                        a += alpha;
                        amin = Math.Min(amin, alpha);
                        amax = Math.Max(amax, alpha);
                    }

                    int count = geometry.VertexColors.Count;
                    Console.WriteLine(
                        $"clump {c} geo {g}\tmats={materials}\tcolors={count}\t" +
                        $"avg=({r / count},{g2 / count},{b / count},{a / count})\talpha={amin}..{amax}");
                }
            }

            return 0;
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
                if (Array.IndexOf(args, "--frames") >= 0)
                {
                    if (clump.BoneFrames is { } boneFrames)
                    {
                        Console.WriteLine("    boneFrames=" + string.Join(',', boneFrames));
                    }

                    for (int f = 0; f < clump.Frames.Count; f++)
                    {
                        DffFrame frame = clump.Frames[f];
                        Console.WriteLine(
                            $"    frame{f} parent={frame.Parent} pos=({frame.Position.X:0.##},{frame.Position.Y:0.##},{frame.Position.Z:0.##}) " +
                            $"right=({frame.Right.X:0.##},{frame.Right.Y:0.##},{frame.Right.Z:0.##}) " +
                            $"up=({frame.Up.X:0.##},{frame.Up.Y:0.##},{frame.Up.Z:0.##}) " +
                            $"at=({frame.At.X:0.##},{frame.At.Y:0.##},{frame.At.Z:0.##})");
                    }
                }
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

                    if (Array.IndexOf(args, "--uv") >= 0)
                    {
                        for (int v = 0; v < g.Vertices.Count; v++)
                        {
                            Console.WriteLine($"    v{v} pos={g.Vertices[v]} uv=" +
                                (g.TexCoords.Count > 0 && v < g.TexCoords[0].Length ? g.TexCoords[0][v] : default));
                        }

                        for (int t = 0; t < g.Triangles.Count; t++)
                        {
                            Console.WriteLine($"    tri{t} {g.Triangles[t]}");
                        }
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
                $"tint={lightmap.Tint} brightness={lightmap.Brightness}");
            if (Array.IndexOf(args, "--mats") >= 0)
            {
                IReadOnlyList<BspDrawSection> sections = assets.BuildSections();
                foreach (var group in sections
                             .GroupBy(section => section.Material.Diffuse, StringComparer.OrdinalIgnoreCase)
                             .OrderByDescending(group => group.Sum(section => section.Indices.Count)))
                {
                    int tris = group.Sum(section => section.Indices.Count) / 3;
                    float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
                    float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
                    foreach (BspDrawSection section in group)
                    {
                        foreach (BspDrawVertex vertex in section.Vertices)
                        {
                            minX = MathF.Min(minX, vertex.Position.X);
                            minY = MathF.Min(minY, vertex.Position.Y);
                            minZ = MathF.Min(minZ, vertex.Position.Z);
                            maxX = MathF.Max(maxX, vertex.Position.X);
                            maxY = MathF.Max(maxY, vertex.Position.Y);
                            maxZ = MathF.Max(maxZ, vertex.Position.Z);
                        }
                    }

                    Console.WriteLine(
                        $"mat {group.Key}\tsections={group.Count()}\ttris={tris}\t" +
                        $"bbox=({minX:0.#},{minY:0.#},{minZ:0.#})-({maxX:0.#},{maxY:0.#},{maxZ:0.#})");
                }
            }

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
            System.Numerics.Vector3? startPosition = null;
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
                else if (string.Equals(args[i], "--pos", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    string[] parts = args[++i].Split(',');
                    if (parts.Length == 3 &&
                        float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float px) &&
                        float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float py) &&
                        float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float pz))
                    {
                        startPosition = new System.Numerics.Vector3(px, py, pz);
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
            if (startPosition is { } initial)
            {
                game.DebugSetPlayerPosition(initial);
                Console.WriteLine($"# start pos=({initial.X:0.#},{initial.Y:0.#},{initial.Z:0.#})");
            }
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
                $"playerVisible={game.PlayerVisible} " +
                $"global0={game.GetSharedGlobal(0)} faults={game.FaultCount} aborts={game.AbortCount}");
            foreach (string transition in game.Transitions)
            {
                Console.WriteLine($"# transition {transition}");
            }

            return 0;
        }
    }
}
