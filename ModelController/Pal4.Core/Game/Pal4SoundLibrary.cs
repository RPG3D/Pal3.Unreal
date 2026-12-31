using System;
using System.Collections.Generic;
using System.IO;

namespace Pal4.Core.Game;

/// <summary>
/// Resolves <c>gi2DSoundPlay</c> names against the loose
/// <c>gamedata/PALSound</c> folder. The original appends <c>.wav</c> to the
/// script string and never reads the music/voice MP3 assets, so only the 532
/// shipped WAV one-shots are candidates. NTFS hides case differences; Android
/// and macOS are case-sensitive, so the folder is indexed once with an
/// ordinal-ignore-case stem lookup instead of probing a guessed path.
/// </summary>
public static class Pal4SoundLibrary
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, IReadOnlyDictionary<string, string>> Indexes =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The native validator accepts letters, digits, '_' and '-'.</summary>
    public static bool IsValidName(string name)
    {
        if (name.Length == 0 || name.Length > 128) return false;
        foreach (char c in name)
        {
            if (!Pal.Compat.MathUtil.IsAsciiLetterOrDigit(c) && c is not '_' and not '-') return false;
        }

        return true;
    }

    /// <summary>Resolves a script sound name (with or without <c>.wav</c>).</summary>
    public static string? ResolveWavPath(string dataRoot, string name)
    {
        string stem = name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
        if (!IsValidName(stem)) return null;
        IReadOnlyDictionary<string, string> index = GetIndex(dataRoot);
        return index.TryGetValue(stem, out string? path) ? path : null;
    }

    /// <summary>Reads the WAV bytes for a script/effect sound request.</summary>
    public static byte[]? ReadWav(string dataRoot, string name)
    {
        string? path = ResolveWavPath(dataRoot, name);
        if (path == null) return null;
        try
        {
            return File.ReadAllBytes(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static IReadOnlyDictionary<string, string> GetIndex(string dataRoot)
    {
        string root = Path.GetFullPath(dataRoot);
        lock (Gate)
        {
            if (Indexes.TryGetValue(root, out IReadOnlyDictionary<string, string>? cached))
            {
                return cached;
            }

            var index = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string folder = Path.Combine(root, "PALSound");
            try
            {
                if (Directory.Exists(folder))
                {
                    foreach (string path in Directory.EnumerateFiles(folder))
                    {
                        if (!path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)) continue;
                        index[Path.GetFileNameWithoutExtension(path)] = path;
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // An unreadable folder is an empty index; callers stay silent
                // instead of aborting the script VM.
            }

            Indexes[root] = index;
            return index;
        }
    }

    /// <summary>Drops cached folder listings (tests and data-folder changes).</summary>
    public static void ClearCache()
    {
        lock (Gate) Indexes.Clear();
    }
}
