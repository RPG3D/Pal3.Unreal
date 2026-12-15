using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GameHost.Contracts;
using ManagedModules;

if (args.Length < 2) throw new ArgumentException("ModulePublisher <Editor|Android|IOS|Win64|Mac> all [--engine-root PATH --publish-host --verify]");
string root = Path.GetFullPath(AppContext.BaseDirectory);
while (!File.Exists(Path.Combine(root, "SharpDemo.uproject"))) root = Directory.GetParent(root)?.FullName ?? throw new DirectoryNotFoundException("Project root not found.");
if (args[1] != "all") throw new ArgumentException("The ordinary UnrealSharp solution builds the registered game projects. Use all.");
var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
for (int index = 2; index < args.Length; index++)
{
    string key = args[index].StartsWith("--") ? args[index][2..] : throw new ArgumentException("Unexpected argument: " + args[index]);
    if (key is "publish-host" or "verify" or "plan") options.Add(key, "true");
    else { if (++index >= args.Length) throw new ArgumentException("Missing value for " + key); options.Add(key, args[index]); }
}
var allowed = new[] { "publish-host", "verify", "plan", "engine-root", "configuration", "architecture", "target-type", "framework", "backend" };
if (options.Keys.Any(key => !allowed.Contains(key))) throw new ArgumentException("Unknown publisher option.");
ManagedPackage.ValidateVerificationOptions(options);
ManagedBuildPlan plan = ManagedBuildPlan.Create(root, args[0], options);
string destination = plan.IsEditor ? Path.Combine(root, "Binaries/Managed", plan.TargetFramework) : Path.Combine(root, "Content/Managed", plan.Platform);
if (options.ContainsKey("plan")) { Console.WriteLine(JsonSerializer.Serialize(new { plan, destination }, new JsonSerializerOptions { WriteIndented = true })); return; }
string publishDestination = destination;
string publishDirectory = Path.Combine(root, "Intermediate/UnrealSharp/Publish");
// Project-owned publish manifest record. UBT never reads this file. Android
// managed content is staged by UAT via DirectoriesToAlwaysStageAsUFS, so a
// managed publish must not touch UBT's Android.stamp makefile dependency.
string publishFlagPath = Path.Combine(publishDirectory, plan.Store + ".publish");
if (!options.ContainsKey("verify"))
{
    string engine = options.GetValueOrDefault("engine-root") ?? Environment.GetEnvironmentVariable("UE_ENGINE_ROOT") ?? throw new ArgumentException("--engine-root is required for the standard UAT build.");
    if (Directory.Exists(Path.Combine(engine, "Engine/Build"))) engine = Path.Combine(engine, "Engine");
    string uat = Path.Combine(Path.GetFullPath(engine), "Build/BatchFiles", OperatingSystem.IsWindows() ? "RunUAT.bat" : "RunUAT.sh");
    if (plan.IsEditor)
    {
        // Target switches can invalidate generated output DLLs while their UHT
        // source stays unchanged. Prepare the normal glue before user projects.
        Run(uat, ["BuildUserGlue", "-ScriptsForProject=" + Path.Combine(root, "SharpDemo.uproject"), "-Project=" + Path.Combine(root, "SharpDemo.uproject"),
            "-ScriptDir=" + root,
            "-NoCompile",
            "-TargetType=Editor", "-TargetConfiguration=" + plan.Configuration,
            "-OutputDirectory=" + destination], root);
    }
    // Scope UAT to the project root, matching UnrealSharp's editor
    // BuildArguments. Passing the plugin's Build/Scripts root as well makes
    // UAT load a second UnrealSharp.Automation.json and duplicate the
    // automation csproj build-record key.
    var command = new List<string> { plan.IsEditor ? "BuildUserSolution" : plan.IsMobile ? "PackageProjectMobile" : "PackageProject", "-ScriptsForProject=" + Path.Combine(root, "SharpDemo.uproject"), "-Project=" + Path.Combine(root, "SharpDemo.uproject"), "-ScriptDir=" + root, "-NoCompile" };
    // PublishDir is shared by the projects in the SDK-generated solution.
    // MSBuild incremental cleanup must not remove Glue DLLs that later projects
    // still resolve from Binaries/Managed. Stage user output/dependencies separately.
    string editorStage = Path.Combine(root, "Intermediate/ManagedPublisher/Editor", Guid.NewGuid().ToString("N"));
    if (plan.IsEditor) command.AddRange(["-OutputPath=" + editorStage, "-TargetConfiguration=" + plan.Configuration]);
    else
    {
        command.AddRange(["-TargetPlatform=" + plan.Platform, "-TargetArchitecture=" + plan.Architecture, "-UETargetType=" + plan.TargetType, "-UEBuildConfig=" + plan.Configuration]);
        if (!plan.IsMobile) command.Add("-ArchiveDirectory=" + Path.Combine(root, "Content/Managed", plan.Platform));
    }
    Run(uat, command, root);
    if (plan.IsEditor)
    {
        var selected = GameCatalogReader.ReadGames(File.ReadAllText(Path.Combine(root, GameCatalogReader.DefaultPath)), plan.Platform);
        ManagedPackage.Verify(editorStage, true, selected);
        ManagedPackage.CopyEditorUserOutput(editorStage, destination);
    }
    // Desktop UAT publishes its normal Binaries/Managed layout inside the archive.
    if (!plan.IsEditor && !plan.IsMobile) destination = Path.Combine(destination, "Binaries/Managed", plan.TargetFramework);
}
else if (!plan.IsEditor && !plan.IsMobile) destination = Path.Combine(destination, "Binaries/Managed", plan.TargetFramework);
var games = GameCatalogReader.ReadGames(File.ReadAllText(Path.Combine(root, GameCatalogReader.DefaultPath)), plan.Platform);
ManagedPackage.Verify(destination, plan.IsEditor, games);
if (!options.ContainsKey("verify"))
{
    // Record the staged manifest for project diagnostics only; do not write
    // Intermediate/UnrealSharp/Publish/<Store>.stamp. UBT no longer tracks it
    // for Android, so managed publishes leave native incremental state intact.
    string manifestAfter = Directory.Exists(publishDestination)
        ? ManagedManifest(publishDestination) : string.Empty;
    string manifestHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(manifestAfter)));
    Directory.CreateDirectory(publishDirectory);
    File.WriteAllText(publishFlagPath, manifestHash);
}
Console.WriteLine(options.ContainsKey("verify")
    ? "Verified startup layout only (configuration, architecture and backend not checked): " + destination
    : "Built and verified ordinary startup layout: " + destination);

static string ManagedManifest(string directory)
{
    string[] files = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
        .Select(path => Path.GetRelativePath(directory, path).Replace('\\', '/'))
        .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
        .ToArray();
    return string.Join("\n", files);
}

static void Run(string executable, IEnumerable<string> arguments, string directory)
{
    string[] values = arguments.ToArray();
    var process = new ProcessStartInfo(executable) { WorkingDirectory = directory, UseShellExecute = false };
    foreach (string key in new[] { "MSBUILD_EXE_PATH", "MSBuildExtensionsPath", "MSBuildSDKsPath", "MSBuildToolsPath" }) process.Environment.Remove(key);
    if (OperatingSystem.IsWindows() && Path.GetExtension(executable).Equals(".bat", StringComparison.OrdinalIgnoreCase))
    {
        string Quote(string value)
        {
            if (value.IndexOfAny(['"', '%', '!', '\r', '\n', '^']) >= 0) throw new ArgumentException("Unsupported batch argument.");
            return "\"" + value + "\"";
        }
        process.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
        process.Arguments = "/d /s /c \"" + string.Join(" ", values.Prepend(executable).Select(Quote)) + "\"";
    }
    else foreach (string argument in values) process.ArgumentList.Add(argument);
    using var child = Process.Start(process) ?? throw new InvalidOperationException("Could not start " + executable);
    child.WaitForExit();
    if (child.ExitCode != 0) throw new InvalidOperationException("Managed build failed (" + child.ExitCode + ").");
}
