using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using GameHost.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using ManagedModules;
using UnrealSharp.Plugins;

int count = 0;
void Check(bool value, string message) { if (!value) throw new Exception(message); count++; Console.WriteLine("PASS " + message); }
void Reject(Action action, string message)
{
    try { action(); }
    catch (Exception error) when (error is InvalidDataException or FileNotFoundException) { Check(true, message); return; }
    throw new Exception("Accepted invalid package: " + message);
}
string root = AppContext.BaseDirectory;
while (!File.Exists(Path.Combine(root, "SharpDemo.uproject"))) root = Directory.GetParent(root)!.FullName;
string catalog = File.ReadAllText(Path.Combine(root, GameCatalogReader.DefaultPath));
if (args.Length != 0)
{
    if (args.Length < 2 || args[0] != "--verify")
        throw new ArgumentException("Usage: --verify <Editor|Win64|Mac|Android|IOS> ...");
    foreach (string target in args.Skip(1))
    {
        if (target is not ("Editor" or "Win64" or "Mac" or "Android" or "IOS"))
            throw new ArgumentException("Unknown target: " + target);
        bool editor = target == "Editor";
        string platform = editor ? (OperatingSystem.IsWindows() ? "Win64" : "Mac") : target;
        string directory = editor ? root : Path.Combine(root, "Content/Managed", platform);
        if (platform is "Win64" or "Mac") directory = Path.Combine(directory, "Binaries/Managed/net10.0");
        ManagedPackage.Verify(directory, editor, GameCatalogReader.ReadGames(catalog, platform));
        var bindings = editor ? Path.Combine(root, "Plugins/UnrealSharp/Binaries/Managed/net10.0") : directory;
        ManagedPackage.VerifyActorBindings(Path.Combine(bindings, "UnrealSharp.dll"));
        Console.WriteLine("Verified startup layout and actor bindings: " + directory);
    }
    return;
}

NativeTestLog.Initialize();
string fixture = Path.Combine(root, "Saved/Review/OrdinaryPluginTests", Guid.NewGuid().ToString("N"));Directory.CreateDirectory(fixture);
var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path)).ToArray();
byte[] Compile(string name, string body)
{
    var compilation = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(body)], references,
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release));
    using var output = new MemoryStream();var result = compilation.Emit(output);
    if (!result.Success) throw new Exception(string.Join("\n", result.Diagnostics));
    return output.ToArray();
}
string Component(string name, string body)
{
    string path = Path.Combine(fixture, name + ".dll");File.WriteAllBytes(path, Compile(name, body));
    File.WriteAllText(Path.ChangeExtension(path, ".deps.json"), JsonSerializer.Serialize(new {
        runtimeTarget = new { name = ".NETCoreApp,Version=v10.0", signature = "" },
        targets = new Dictionary<string,object> { [".NETCoreApp,Version=v10.0"] = new Dictionary<string,object> { [name+"/1.0.0"] = new { runtime = new Dictionary<string,object> { [name+".dll"] = new {} } } } },
        libraries = new Dictionary<string,object> { [name+"/1.0.0"] = new { type = "project", serviceable = false, sha512 = "" } }
    }));
    return path;
}
string ordinary = Component("Ordinary.Portability", "public class Entry { public int Value()=>42; }");
Assembly first = PluginLoader.LoadPlugin(ordinary, true) ?? throw new Exception("Ordinary load failed");
Check((int)first.GetType("Entry")!.GetMethod("Value")!.Invoke(Activator.CreateInstance(first.GetType("Entry")!),null)! == 42, "ordinary plugin executes without an assembly-set API");
Check(PluginLoader.FindPlugin("ordinary.portability") != null, "ordinary plugin lookup respects CLR name casing");
Check(Path.GetFullPath(first.Location) == Path.GetFullPath(ordinary), "ordinary no-PDB plugin preserves its physical location");
PluginLoader.UnloadPlugin(ordinary);
Check(PluginLoader.FindPlugin("Ordinary.Portability") == null, "ordinary unload removes the plugin registry entry");
Assembly second = PluginLoader.LoadPlugin(ordinary, true) ?? throw new Exception("Ordinary reload failed");
Check(!ReferenceEquals(first,second), "ordinary reload creates a new assembly instance");
Check(AssemblyLoadContext.GetLoadContext(second)!.IsCollectible, "ordinary editor plugin retains collectible context semantics");
string broken = Component("Broken.Portability", "public static class Init { [System.Runtime.CompilerServices.ModuleInitializer] public static void Run()=>throw new System.InvalidOperationException(\"intentional regression fixture\"); }");
Check(PluginLoader.LoadPlugin(broken,true)==null, "module initializer failure is reported");
Check(PluginLoader.FindPlugin("Broken.Portability")==null, "failed initialization does not leave a falsely successful cached plugin");
Check(typeof(PluginLoader).Assembly.GetType("UnrealSharp.Plugins.ManagedAssemblySet")==null, "plugin has no project-specific assembly-set lifecycle");
var windowsGames = GameCatalogReader.ReadGames(catalog, "Win64");
Check(windowsGames.Select(game => game.Id).SequenceEqual(["pal3", "pal3a", "pal4", "pal5", "pal5q"]), "Win64 catalog includes the prequel");
Check(GameCatalogReader.ReadGames(catalog, "Windows").Select(game => game.Id)
    .SequenceEqual(windowsGames.Select(game => game.Id)), "Windows runtime and Win64 staging use the same catalog");
Check(GameCatalogReader.ReadGames(catalog, "Mac").Select(game => game.Id).SequenceEqual(windowsGames.Select(game => game.Id)),
    "Mac and Windows share the desktop catalog");
Check(GameCatalogReader.ReadGames(catalog, "Android").Select(game => game.Id).SequenceEqual(windowsGames.Select(game => game.Id)),
    "Android exposes both PAL5 entries");
Check(GameCatalogReader.ReadGames(catalog, "IOS").Select(game => game.Id).SequenceEqual(["pal3", "pal3a", "pal4", "pal5"]),
    "iOS catalog exposes the four mobile games");

string pathsIni = Path.Combine(fixture, "GamePaths.ini");
GameDataPaths dataPaths = new(pathsIni);
Check(dataPaths.Get("pal4") == null, "missing game-path ini yields no saved directory");
dataPaths.Set("pal4", "/games/PAL4");
dataPaths.Set("pal3", "/games/PAL3");
GameDataPaths reloadedPaths = new(pathsIni);
Check(reloadedPaths.Get("pal4") == "/games/PAL4" && reloadedPaths.Get("pal3") == "/games/PAL3",
    "game data directories round-trip through the Saved ini");
Check(!reloadedPaths.Set("pal4", "/games/PAL4"), "unchanged game data directory is not rewritten");

string steamRoot = Path.Combine(fixture, "Steam");
string alternateLibrary = Path.Combine(fixture, "Steam Library");
string legacyLibrary = Path.Combine(fixture, "Legacy Steam Library");
string steamApps = Path.Combine(steamRoot, "steamapps");
string alternateApps = Path.Combine(alternateLibrary, "steamapps");
Directory.CreateDirectory(steamApps);
Directory.CreateDirectory(alternateApps);
string EscapeVdf(string path) => path.Replace("\\", "\\\\").Replace("\"", "\\\"");
File.WriteAllText(Path.Combine(steamApps, "libraryfolders.vdf"), $$"""
    "libraryfolders" {
        "0" { "path" "{{EscapeVdf(steamRoot)}}" }
        "1" { "path" "{{EscapeVdf(alternateLibrary)}}" "apps" { "681820" "100" } }
        // Old clients stored numeric keys as paths.
        "2" "{{EscapeVdf(legacyLibrary)}}"
    }
    """);
File.WriteAllText(Path.Combine(alternateApps, "appmanifest_681820.acf"),
    "\"AppState\" { \"appid\" \"681820\" \"installdir\" \"Renamed PAL4\" }");
string pal4Install = Path.Combine(alternateApps, "common", "Renamed PAL4");
string pal3Install = Path.Combine(legacyLibrary, "steamapps", "common", "PAL3");
Directory.CreateDirectory(Path.Combine(pal4Install, "gamedata"));
Directory.CreateDirectory(Path.Combine(pal3Install, "basedata"));
File.WriteAllText(Path.Combine(pal4Install, "gamedata", "script.cpk"), "fixture");
File.WriteAllText(Path.Combine(pal3Install, "basedata", "basedata.cpk"), "fixture");
Check(SteamGameInstallations.Find("pal4", [steamRoot], rootPath => File.Exists(Path.Combine(rootPath, "gamedata", "script.cpk"))) == pal4Install,
    "Steam resolves a custom install folder in a separate modern library");
Check(SteamGameInstallations.Find("pal3", [steamRoot], rootPath => File.Exists(Path.Combine(rootPath, "basedata", "basedata.cpk"))) == pal3Install,
    "Steam resolves the default folder in a legacy library");
foreach (var (id, appId) in new[] { ("pal5", "681830"), ("pal5q", "681840") })
{
    File.WriteAllText(Path.Combine(alternateApps, $"appmanifest_{appId}.acf"),
        $"\"AppState\" {{ \"installdir\" \"Test {id}\" }}");
    string install = Path.Combine(alternateApps, "common", "Test " + id);
    Directory.CreateDirectory(install);
    Check(SteamGameInstallations.Find(id, [steamRoot], Directory.Exists) == install, "Steam distinguishes " + id);
}
File.WriteAllText(Path.Combine(alternateApps, "appmanifest_1536080.acf"),
    "\"AppState\" { \"installdir\" \"../Renamed PAL4\" }");
Check(SteamGameInstallations.Find("pal3a", [steamRoot],
    rootPath => Path.GetFileName(rootPath) == "Renamed PAL4") == null,
    "An invalid install folder cannot escape the Steam common directory");

void WriteManifest(string directory, bool collectible, IEnumerable<string> names) =>
    File.WriteAllText(Path.Combine(directory, "UserCode.LoadOrder.json"),
        JsonSerializer.Serialize(new { Collectible = collectible, Priority = 0, LoadOrder = names }));

(string Directory, string[] Names) CreatePackage(string name, IReadOnlyList<GameDescriptor> games, bool editor)
{
    string directory = Path.Combine(fixture, name);
    Directory.CreateDirectory(directory);
    var entryTypes = games.ToLookup(game => game.EntryAssembly, game => game.EntryType);
    string[] names = games.SelectMany(game => game.StartupAssemblies)
        .Concat(["GameHost.Contracts", "GameHost", "ManagedSharpDemo"]).Concat(entryTypes.Select(g => g.Key)).Distinct().ToArray();
    foreach (string assembly in names)
    {
        string declarations = "public class Entry {}";
        foreach (string entryType in entryTypes[assembly].Distinct())
        {
            int separator = entryType.LastIndexOf('.');
            declarations += $"namespace {entryType[..separator]} {{ public class {entryType[(separator + 1)..]} {{}} }}";
        }
        File.WriteAllBytes(Path.Combine(directory, assembly + ".dll"), Compile(assembly, declarations));
    }
    WriteManifest(directory, editor, names);
    return (directory, names);
}

// Regression: the generator suppressed these methods while a local UE 5.9 guard
// also excluded both handwritten implementations. Static helpers alone are insufficient.
string actorBindings = Path.Combine(fixture, "ActorBindings.dll");
const string actorSource = """
namespace UnrealSharp.Engine {
    public class AActor {
        public void AddReplicatedSubObject() {}
        public void RemoveReplicatedSubObject() {}
        public bool IsReplicatedSubObjectRegistered() => false;
    }
    public class UActorComponent {
        public void AddReplicatedSubObject() {}
        public void RemoveReplicatedSubObject() {}
        public bool IsReplicatedSubObjectRegistered() => false;
    }
}
""";
File.WriteAllBytes(actorBindings, Compile("ActorBindings", actorSource));
ManagedPackage.VerifyActorBindings(actorBindings);
Check(true, "both actor types expose public instance methods");
File.WriteAllBytes(actorBindings, Compile("ActorBindings", actorSource.Replace("public void Add", "public static void Add")));
Reject(() => ManagedPackage.VerifyActorBindings(actorBindings), "static methods cannot replace instance bindings");

var androidGames = GameCatalogReader.ReadGames(catalog, "Android");
var (mobilePackage, _) = CreatePackage("MobilePackage", androidGames, editor: false);
ManagedPackage.Verify(mobilePackage, false, androidGames);
ManagedPackage.Verify(mobilePackage, false, GameCatalogReader.ReadGames(catalog, "IOS"));
Check(File.Exists(Path.Combine(mobilePackage, "Pal4.Frontend.dll")), "Android and iOS packages include PAL4");

var (package, names) = CreatePackage("EditorPackage", windowsGames, editor: true);
ManagedPackage.Verify(package, true, windowsGames);
Check(true, "Win64 editor verifies two game entries sharing one frontend assembly");
WriteManifest(package, false, names);
Reject(() => ManagedPackage.Verify(package, true, windowsGames), "editor package cannot silently disable upstream unload/reload");
foreach (string omitted in new[] { "Pal3.Frontend", "Pal3.Runtime", "Pal4.Frontend", "Pal4.Core" })
{
    WriteManifest(package, true, names.Where(name => name != omitted));
    Reject(() => ManagedPackage.Verify(package, true, windowsGames), omitted + " on disk still requires a startup manifest entry");
}
WriteManifest(package, true, names);
File.WriteAllBytes(Path.Combine(package, "Pal3.Core.dll"), Compile("Wrong.Identity", "public class Entry {}"));
Reject(() => ManagedPackage.Verify(package, true, windowsGames), "mismatched physical and CLR assembly names are rejected");
WriteManifest(package, true, names.Append(names[0].ToLowerInvariant()));
Reject(() => ManagedPackage.Verify(package, true, windowsGames), "duplicate startup names are rejected ignoring case");
WriteManifest(package, true, names);
File.WriteAllBytes(Path.Combine(package, "Pal3.Core.dll"), Compile("Pal3.Core", "public class Entry {}"));
File.WriteAllBytes(Path.Combine(package, "Pal3.Frontend.dll"), Compile("Pal3.Frontend", "public class WrongEntry {}"));
Reject(() => ManagedPackage.Verify(package, true, windowsGames), "missing shared PAL3 entry types are rejected");
Console.WriteLine(count+" ordinary loader/project checks passed.");
