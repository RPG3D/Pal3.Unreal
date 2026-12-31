using System;
using System.Collections.Generic;
using System.IO;
using Pal4.Core.Archive;
using Pal4.Core.Formats;

namespace Pal4.Core.Game;

public sealed class Pal4ObjectAssets(string dataRoot) : IDisposable
{
    private readonly Dictionary<string, Pal4CpkArchive> _archives = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<BspDrawSection>? ReadModel(GobPlacement placement)
    {
        byte[]? bytes = ReadAsset(placement, placement.Model + ".dff");
        return bytes == null ? null : Pal4WorldAssets.BuildDffSections(DffReader.Read(bytes), discardRootTranslation: true);
    }

    /// <summary>
    /// Loads a non-skinned animated prop when the GOB ships a matching
    /// <c>&lt;model&gt;.anm</c>. Returns null for static models and for
    /// animations this lightweight player does not support (skinned actors).
    /// </summary>
    public Pal4AnimatedProp? ReadAnimatedModel(GobPlacement placement)
    {
        if (placement.Kind != GobKind.Animated)
        {
            return null;
        }

        byte[]? dff = ReadAsset(placement, placement.Model + ".dff");
        byte[]? anm = ReadAsset(placement, placement.Model + ".anm");
        if (dff == null || anm == null)
        {
            return null;
        }

        try
        {
            IReadOnlyList<DffClump> clumps = DffReader.Read(dff);
            if (clumps.Count != 1)
            {
                return null;
            }

            return new Pal4AnimatedProp(clumps[0], Pal4Animation.Read(anm));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException)
        {
            return null;
        }
    }

    public byte[]? ReadTexture(GobPlacement placement, string name) =>
        name.Length == 0 ? null : ReadAsset(placement, name)
            ?? ReadAsset(placement, name + ".dds") ?? ReadAsset(placement, name + ".png");

    private byte[]? ReadAsset(GobPlacement placement, string name)
    {
        string[] folder = placement.Folder.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (folder.Length < 3 || !folder[0].Equals("gamedata", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string archiveName;
        int firstDirectory;
        if (folder[1].Equals("PALObject", StringComparison.OrdinalIgnoreCase))
        {
            archiveName = "palobject.cpk";
            firstDirectory = 2;
        }
        else if (folder[1].Equals("PALWeapon", StringComparison.OrdinalIgnoreCase))
        {
            // Some placed world props (including Q02's WTA) live in the weapon archive.
            archiveName = "palweapon.cpk";
            firstDirectory = 2;
        }
        else if (folder.Length >= 4 && folder[1].Equals("PALWorld", StringComparison.OrdinalIgnoreCase) &&
                 Pal.Compat.MathUtil.IsAsciiAlphaNumeric(folder[2]))
        {
            archiveName = Path.Combine("PALWorld", folder[2].ToLowerInvariant() + ".cpk");
            firstDirectory = 3;
        }
        else
        {
            return null;
        }

        if (!_archives.TryGetValue(archiveName, out Pal4CpkArchive? archive))
        {
            string path = Path.Combine(dataRoot, archiveName);
            if (!File.Exists(path))
            {
                return null;
            }

            archive = Pal4CpkArchive.Open(path);
            _archives.Add(archiveName, archive);
        }

        string directory = string.Join('/', folder, firstDirectory, folder.Length - firstDirectory);
        Pal4CpkEntry? entry = archive.FindByPath($"{directory}/{name}");
        return entry is { IsFile: true, IsDeleted: false } ? archive.ReadAllBytes(entry) : null;
    }

    public void Dispose()
    {
        foreach (Pal4CpkArchive archive in _archives.Values)
        {
            archive.Dispose();
        }

        _archives.Clear();
    }
}
