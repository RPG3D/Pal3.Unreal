using System.Reflection;
using System.Reflection.Metadata;
using System.Text.Json;
using GameHost.Contracts;

namespace ManagedModules;

// Project-side delivery checks. No runtime loading protocol is added to the plugin.
public static class ManagedPackage
{
    public static void CopyEditorUserOutput(string source, string destination)
    {
        string manifest = "UserCode.LoadOrder.json";
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(source, manifest)));
        string[] names = document.RootElement.GetProperty("LoadOrder").EnumerateArray().Select(n => n.GetString()!).ToArray();
        foreach (string name in names)
            if (name != Path.GetFileName(name) || name.Contains(':') || name.Contains('\\') || !File.Exists(Path.Combine(source, name + ".dll")))
                throw new InvalidDataException("Invalid/incomplete staged user assembly: " + name);
        using var glue = JsonDocument.Parse(File.ReadAllText(Path.Combine(destination, "GlueCode.LoadOrder.json")));
        var glueNames = glue.RootElement.GetProperty("LoadOrder").EnumerateArray()
            .Select(n => n.GetString()!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (names.Any(glueNames.Contains)) throw new InvalidDataException("User assembly collides with an SDK glue assembly.");
        Directory.CreateDirectory(destination);
        // Include copied runtime dependencies (e.g. INIFileParser/Newtonsoft),
        // not just manifest entries. Preserve the freshly built glue images.
        foreach (string name in Directory.EnumerateFiles(source, "*.dll").Select(path => Path.GetFileNameWithoutExtension(path)!))
        {
            if (glueNames.Contains(name)) continue;
            foreach (string extension in new[] { ".dll", ".pdb", ".deps.json", ".runtimeconfig.json" })
            {
                string file = Path.Combine(source, name + extension);
                if (File.Exists(file)) File.Copy(file, Path.Combine(destination, name + extension), true);
            }
        }
        // Glue files are owned by the SDK. Only publish the user
        // manifest after all of its images have been copied successfully.
        File.Copy(Path.Combine(source, manifest), Path.Combine(destination, manifest), true);
    }

    public static void ValidateVerificationOptions(IReadOnlyDictionary<string, string> options)
    {
        if (!options.ContainsKey("verify")) return;
        string[] buildOptions = ["configuration", "architecture", "target-type", "framework", "backend", "publish-host", "plan"];
        string[] unsupported = buildOptions.Where(options.ContainsKey).ToArray();
        if (unsupported.Length != 0)
            throw new ArgumentException("--verify checks startup layout only; it cannot verify build parameters: "
                + string.Join(", ", unsupported.Select(key => "--" + key)) + ". Publish the requested build instead.");
    }

    public static void Verify(string directory, bool editor, IReadOnlyList<GameDescriptor> games)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "UserCode.LoadOrder.json")));
        string[] order = manifest.RootElement.GetProperty("LoadOrder").EnumerateArray().Select(x => x.GetString()!).ToArray();
        if (order.Length != order.Distinct(StringComparer.OrdinalIgnoreCase).Count()) throw new InvalidDataException("Duplicate startup assembly names.");
        if (manifest.RootElement.GetProperty("Collectible").GetBoolean() != editor) throw new InvalidDataException("Unexpected startup assembly lifetime.");
        var positions = order.Select((name, index) => (name, index)).ToDictionary(x => x.name, x => x.index, StringComparer.OrdinalIgnoreCase);
        var requiredAssemblies = games.SelectMany(game => game.StartupAssemblies.Append(game.EntryAssembly))
            .Concat(["GameHost", "GameHost.Contracts", "ManagedSharpDemo"]);
        foreach (string name in requiredAssemblies)
            if (!positions.ContainsKey(name)) throw new InvalidDataException("Missing ordinary startup assembly: " + name);

        var images = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in order)
        {
            if (name != Path.GetFileName(name) || name.Contains(':') || name.Contains('\\')) throw new InvalidDataException("Startup names must be simple names.");
            byte[] image = File.ReadAllBytes(Path.Combine(directory, name + ".dll"));
            if (new AssemblyName(ManagedAssemblyMetadata.Identity(image)).Name != name) throw new InvalidDataException("Filename/assembly identity mismatch: " + name);
            images.Add(name, image);
        }
        foreach (var game in games)
            ManagedAssemblyMetadata.ValidateEntry(images[game.EntryAssembly], game.EntryType);

        // Verify project-to-project startup order, using the same ordinary metadata
        // the upstream emitter uses. Framework/native SDK delivery stays with SDK.
        // Independent nodes need not have the same relative order.
        // Compare only actual dependency edges.
        foreach (byte[] image in images.Values)
        {
            using var pe = new System.Reflection.PortableExecutable.PEReader(new MemoryStream(image));
            var reader = pe.GetMetadataReader();
            string name = reader.GetString(reader.GetAssemblyDefinition().Name);
            foreach (var handle in reader.AssemblyReferences)
            {
                string dependency = reader.GetString(reader.GetAssemblyReference(handle).Name);
                if (positions.TryGetValue(dependency, out int position) && position >= positions[name]) throw new InvalidDataException("Startup dependency is out of order: " + dependency + " -> " + name);
            }
        }
    }
}
