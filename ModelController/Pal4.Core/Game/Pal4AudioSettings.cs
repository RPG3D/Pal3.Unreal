using System;
using System.IO;

namespace Pal4.Core.Game;

/// <summary>
/// User audio volumes for the PAL4 port: one slider for music plus every
/// non-voice sample (2D effects and EFT Sound3DObject) and one for dialogue
/// voice. Values are normalized multipliers in [0,1]; 1 keeps the built-in
/// baseline mix (music 0.4, effects 0.6).
/// </summary>
public sealed class Pal4AudioSettings : Pal.UI.AudioLevels
{
    /// <summary>Reads the settings file; missing/corrupt input yields defaults.</summary>
    public static Pal4AudioSettings Load(string path)
    {
        try
        {
            return File.Exists(path) ? Parse<Pal4AudioSettings>(File.ReadAllText(path)) : new();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or NotSupportedException)
        {
            return new Pal4AudioSettings();
        }
    }

    /// <summary>Writes through a temp file so a failed save cannot truncate it.</summary>
    public bool Save(string path)
    {
        try
        {
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, Serialize());
            Pal.Compat.MathUtil.MoveFile(temporary, path, overwrite: true);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or NotSupportedException)
        {
            return false;
        }
    }
}
