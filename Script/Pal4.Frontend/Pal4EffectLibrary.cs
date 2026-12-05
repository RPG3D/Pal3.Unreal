using Pal4.Core.Archive;
using Pal4.Core.Formats;
using Pal4.Core.Game;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;

namespace ManagedSharpDemo;

/// <summary>
/// Loads PAL4 <c>Effect.cpk</c> scripts and their DDS textures. One archive is
/// kept open per session; parsed definitions and texture bytes are cached
/// because ambient effects reference the same few names from every block.
/// </summary>
internal sealed class Pal4EffectLibrary : IDisposable
{
    private readonly string _effectPath;
    private Pal4CpkArchive? _archive;
    private bool _openFailed;
    private readonly Dictionary<string, Pal4EffectDefinition?> _definitions =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, byte[]?> _textureBytes =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<BspDrawSection>?> _clumps = new(StringComparer.OrdinalIgnoreCase);

    public Pal4EffectLibrary(string dataRoot)
    {
        _effectPath = Path.Combine(dataRoot, "Effect.cpk");
    }

    public bool Available => File.Exists(_effectPath);

    public Pal4EffectDefinition? GetDefinition(string name)
    {
        name = NormalizeName(name);
        if (name.Length == 0) return null;
        if (_definitions.TryGetValue(name, out Pal4EffectDefinition? cached)) return cached;

        Pal4EffectDefinition? definition = null;
        Pal4CpkArchive? archive = OpenArchive();
        if (archive != null)
        {
            Pal4CpkEntry? entry = archive.FindByPath($"script/{name}.eft") ??
                                  archive.Find($"{name}.eft");
            if (entry != null)
            {
                try
                {
                    definition = Pal4EffectDefinition.Parse(name, archive.ReadAllBytes(entry));
                }
                catch (Exception error)
                {
                    UnrealSharp.Log.UnrealLogger.LogWarning("Pal4",
                        $"[pal4] effect '{name}' parse failed: {error.Message}");
                }
            }
        }

        if (definition == null)
        {
            // Ambient GOB effects are very numerous; log once per name.
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal4",
                $"[pal4] effect '{name}' not found in {_effectPath}");
        }

        _definitions[name] = definition;
        return definition;
    }

    public byte[]? GetTextureBytes(string texture)
    {
        string key = NormalizeTexture(texture);
        if (key.Length == 0) return null;
        if (_textureBytes.TryGetValue(key, out byte[]? cached)) return cached;

        byte[]? bytes = null;
        Pal4CpkArchive? archive = OpenArchive();
        if (archive != null)
        {
            foreach (string path in TextureCandidates(key))
            {
                Pal4CpkEntry? entry = archive.FindByPath(path);
                if (entry == null) continue;
                try
                {
                    bytes = archive.ReadAllBytes(entry);
                }
                catch (Exception error)
                {
                    UnrealSharp.Log.UnrealLogger.LogWarning("Pal4",
                        $"[pal4] effect texture '{path}' read failed: {error.Message}");
                }

                break;
            }
        }

        _textureBytes[key] = bytes;
        if (bytes == null)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal4",
                $"[pal4] effect texture '{texture}' not found");
        }

        return bytes;
    }

    public IReadOnlyList<BspDrawSection>? GetClump(string model)
    {
        string name = NormalizeModel(model);
        if (_clumps.TryGetValue(name, out var cached)) return cached;
        var archive = OpenArchive();
        var entry = archive?.FindByPath($"clump/{name}.dff");
        IReadOnlyList<BspDrawSection>? sections = null;
        if (archive != null && entry != null)
        {
            try { sections = Pal4WorldAssets.BuildDffSections(DffReader.Read(archive.ReadAllBytes(entry)), discardRootTranslation: true); }
            catch (Exception error) when (error is IOException or InvalidDataException)
            { UnrealSharp.Log.UnrealLogger.LogWarning("Pal4", $"[pal4] effect clump '{name}' failed: {error.Message}"); }
        }
        else UnrealSharp.Log.UnrealLogger.LogWarning("Pal4", $"[pal4] effect clump '{name}' not found");
        _clumps[name] = sections;
        return sections;
    }

    private static string NormalizeModel(string model)
    {
        string name = model.Replace('\\', '/').Trim().TrimEnd('/');
        return name.EndsWith(".dff", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    public static string ClumpTexture(string model, string texture)
    {
        if (texture.Length == 0) return "";
        string name = NormalizeModel(model);
        int separator = name.LastIndexOf('/');
        return "clump/" + (separator >= 0 ? name[..(separator + 1)] : "") + texture;
    }

    private Pal4CpkArchive? OpenArchive()
    {
        if (_archive != null) return _archive;
        if (_openFailed) return null;
        if (!File.Exists(_effectPath))
        {
            _openFailed = true;
            return null;
        }

        try
        {
            _archive = Pal4CpkArchive.Open(_effectPath);
            return _archive;
        }
        catch (Exception error)
        {
            _openFailed = true;
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal4",
                $"[pal4] cannot open '{_effectPath}': {error.Message}");
            return null;
        }
    }

    private static string NormalizeName(string name)
    {
        name = (name ?? string.Empty).Trim().Trim('"', '\'');
        if (name.EndsWith(".eft", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }

        return name.Replace('\\', '/').TrimStart('/');
    }

    private static string NormalizeTexture(string texture)
    {
        string name = (texture ?? string.Empty).Trim().Trim('"', '\'');
        name = name.Replace('\\', '/').TrimStart('/');
        int dot = name.LastIndexOf('.');
        if (dot > name.LastIndexOf('/')) name = name[..dot];
        return name;
    }

    private static IEnumerable<string> TextureCandidates(string texture)
    {
        if (texture.Contains('/'))
        {
            yield return $"{texture}.png";
            yield return $"{texture}.dds";
            yield return $"tex/{texture}.dds";
            yield break;
        }

        yield return $"tex/{texture}.dds";
        yield return $"tex/HY/{texture}.dds";
        yield return $"tex/Weather/{texture}.dds";
        // Animated effects often store their first frame as <name>.1.dds.
        yield return $"tex/{texture}.1.dds";
        yield return $"tex/HY/{texture}.1.dds";
    }

    public UTexture2D? LoadTexture(string texture)
    {
        byte[]? bytes = GetTextureBytes(texture);
        if (bytes == null) return null;
        try
        {
            return Pal4DiffuseTexture.Upload(bytes).Texture;
        }
        catch (Exception error)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal4",
                $"[pal4] effect texture '{texture}' upload failed: {error.Message}");
            return null;
        }
    }

    public void Dispose()
    {
        _archive?.Dispose();
        _archive = null;
        _definitions.Clear();
        _textureBytes.Clear();
        _clumps.Clear();
    }
}
