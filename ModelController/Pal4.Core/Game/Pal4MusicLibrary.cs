using System;
using System.IO;
using System.Linq;
using Pal4.Core.Archive;

namespace Pal4.Core.Game;

public static class Pal4MusicLibrary
{
    internal static string NormalizeTrackName(string track)
    {
        string name = track.Trim().ToLowerInvariant();
        return name.EndsWith(".mp3", StringComparison.Ordinal) ? name[..^4] : name;
    }

    public static byte[] ReadTrack(string dataRoot, string track)
    {
        string name = NormalizeTrackName(track);
        if (name.Length == 0 || !name.All(c => Pal.Compat.MathUtil.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            throw new ArgumentException("Invalid PAL4 music track name.", nameof(track));
        }

        using Pal4CpkArchive archive = Pal4CpkArchive.Open(Path.Combine(dataRoot, "Music", name + ".smp"));
        Pal4CpkEntry entry = archive.Entries.FirstOrDefault(item => item.IsFile && !item.IsDeleted)
            ?? throw new InvalidDataException($"PAL4 music archive '{name}' has no audio entry.");
        byte[] encoded = archive.ReadAllBytes(entry);
        int alignedSize = encoded.Length & ~3;
        if (alignedSize < 8) throw new InvalidDataException($"PAL4 music track '{name}' is incomplete.");

        // SMP stores whole encrypted words followed by up to three padding bytes.
        return XxTea.Decrypt(encoded.AsSpan(0, alignedSize), Pal4CpkArchive.AssetKey);
    }
}
