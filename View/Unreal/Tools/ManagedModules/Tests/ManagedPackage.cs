using System.Reflection;
using System.Reflection.PortableExecutable;
using System.Reflection.Metadata;
using System.Text.Json;
using GameHost.Contracts;

namespace ManagedModules;

// Project-side delivery checks. No runtime loading protocol is added to the plugin.
internal static class ManagedPackage
{
    public static void Verify(string directory, bool editor, IReadOnlyList<GameDescriptor> games)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "UserCode.LoadOrder.json")));
        string[] order = manifest.RootElement.GetProperty("LoadOrder").EnumerateArray().Select(x => x.GetString()!).ToArray();
        if (order.Length != order.Distinct(StringComparer.OrdinalIgnoreCase).Count()) throw new InvalidDataException("Duplicate startup assembly names.");
        if (manifest.RootElement.GetProperty("Collectible").GetBoolean() != editor) throw new InvalidDataException("Unexpected startup assembly lifetime.");
        var positions = order.Select((name, index) => (name, index)).ToDictionary(x => x.name, x => x.index, StringComparer.OrdinalIgnoreCase);
        var requiredAssemblies = games.SelectMany(game => game.StartupAssemblies.Append(game.EntryAssembly))
            .Concat(["GameHost", "GameHost.Contracts", "GameHost.Contracts.Unreal", "ManagedPalUnreal", "PalUiFramework", "Pal.UI.Frontend", "Pal.UI.Unreal", "Pal3.UI.Frontend", "Pal4.UI.Frontend", "Pal.Rendering", "Pal.Rendering.Unreal", "Pal3.Rendering", "Pal4.Rendering", "Pal5.Rendering", "Pal5.UI.Frontend"]);
        foreach (string name in requiredAssemblies)
            if (!positions.ContainsKey(name)) throw new InvalidDataException("Missing ordinary startup assembly: " + name);

        // Read metadata once per assembly without loading UE code or running module initializers.
        foreach (string name in order)
        {
            if (name != Path.GetFileName(name) || name.Contains(':') || name.Contains('\\'))
                throw new InvalidDataException("Startup names must be simple names.");
            using var pe = new PEReader(File.OpenRead(Path.Combine(directory, name + ".dll")));
            var reader = pe.GetMetadataReader();
            if (reader.GetString(reader.GetAssemblyDefinition().Name) != name)
                throw new InvalidDataException("Filename/assembly identity mismatch: " + name);
            foreach (var game in games.Where(game => game.EntryAssembly.Equals(name, StringComparison.OrdinalIgnoreCase)))
                ValidateEntry(reader, game.EntryType);
            foreach (var handle in reader.AssemblyReferences)
            {
                string dependency = reader.GetString(reader.GetAssemblyReference(handle).Name);
                if (positions.TryGetValue(dependency, out int position) && position >= positions[name])
                    throw new InvalidDataException("Startup dependency is out of order: " + dependency + " -> " + name);
            }
        }
    }

    // UE 5.9 suppresses generated duplicates. Both handwritten instance APIs must survive.
    internal static void VerifyActorBindings(string path)
    {
        using var pe = new PEReader(File.OpenRead(path));
        var reader = pe.GetMetadataReader();
        var missing = new HashSet<string> { "AActor", "UActorComponent" };
        foreach (var handle in reader.TypeDefinitions)
        {
            var type = reader.GetTypeDefinition(handle);
            string name = reader.GetString(type.Name);
            if (!missing.Contains(name) || !reader.StringComparer.Equals(type.Namespace, "UnrealSharp.Engine")) continue;
            foreach (string method in new[] { "AddReplicatedSubObject", "RemoveReplicatedSubObject", "IsReplicatedSubObjectRegistered" })
            {
                if (!type.GetMethods().Select(reader.GetMethodDefinition).Any(m =>
                    (m.Attributes & (MethodAttributes.MemberAccessMask | MethodAttributes.Static)) == MethodAttributes.Public &&
                    reader.StringComparer.Equals(m.Name, method)))
                    throw new InvalidDataException($"Missing {name}.{method} in {path}");
            }
            missing.Remove(name);
            if (missing.Count == 0) return;
        }
        throw new InvalidDataException($"Missing {string.Join(", ", missing)} in {path}");
    }

    private static void ValidateEntry(MetadataReader reader, string entryType)
    {
        foreach (var handle in reader.TypeDefinitions)
        {
            if (FullTypeName(reader, handle) != entryType) continue;
            var type = reader.GetTypeDefinition(handle);
            if ((type.Attributes & (TypeAttributes.Abstract | TypeAttributes.Interface)) != 0 || type.GetGenericParameters().Count != 0)
                throw new InvalidDataException("The entry type must be concrete and non-generic: " + entryType);
            if ((type.Attributes & TypeAttributes.VisibilityMask) != TypeAttributes.Public)
                throw new InvalidDataException("The entry type must be public: " + entryType);
            foreach (var methodHandle in type.GetMethods())
            {
                var method = reader.GetMethodDefinition(methodHandle);
                if (reader.GetString(method.Name) != ".ctor" || (method.Attributes & MethodAttributes.MemberAccessMask) != MethodAttributes.Public) continue;
                var signature = reader.GetBlobReader(method.Signature);
                var header = signature.ReadSignatureHeader();
                if (header.IsGeneric) signature.ReadCompressedInteger();
                if (signature.ReadCompressedInteger() == 0) return;
            }
            throw new InvalidDataException("The entry type needs a public parameterless constructor: " + entryType);
        }
        throw new InvalidDataException("Entry type is absent: " + entryType);
    }

    private static string FullTypeName(MetadataReader reader, TypeDefinitionHandle handle)
    {
        var type = reader.GetTypeDefinition(handle);
        string prefix = reader.GetString(type.Namespace);
        return type.GetDeclaringType().IsNil ? (prefix.Length == 0 ? "" : prefix + ".") + reader.GetString(type.Name)
            : FullTypeName(reader, type.GetDeclaringType()) + "+" + reader.GetString(type.Name);
    }
}
