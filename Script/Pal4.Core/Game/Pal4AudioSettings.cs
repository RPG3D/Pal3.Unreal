using System;
using System.IO;
using System.Text.Json;

namespace Pal4.Core.Game;

/// <summary>
/// User audio volumes for the PAL4 port: one slider for music plus every
/// non-voice sample (2D effects and EFT Sound3DObject) and one for dialogue
/// voice. Values are normalized multipliers in [0,1]; 1 keeps the built-in
/// baseline mix (music 0.4, effects 0.6).
/// </summary>
public sealed class Pal4AudioSettings
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
    };

    public float BgmVolume { get; set; } = 1f;
    public float VoiceVolume { get; set; } = 1f;

    public void Clamp()
    {
        BgmVolume = Sanitize(BgmVolume);
        VoiceVolume = Sanitize(VoiceVolume);
    }

    private static float Sanitize(float volume) =>
        float.IsFinite(volume) ? Math.Clamp(volume, 0f, 1f) : 1f;

    /// <summary>Reads the settings file; missing/corrupt input yields defaults.</summary>
    public static Pal4AudioSettings Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new Pal4AudioSettings();
            Pal4AudioSettings settings =
                JsonSerializer.Deserialize<Pal4AudioSettings>(File.ReadAllText(path), Options)
                ?? new Pal4AudioSettings();
            settings.Clamp();
            return settings;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or JsonException or NotSupportedException)
        {
            return new Pal4AudioSettings();
        }
    }

    /// <summary>Writes through a temp file so a failed save cannot truncate it.</summary>
    public bool Save(string path)
    {
        try
        {
            Clamp();
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, Options));
            File.Move(temporary, path, overwrite: true);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or NotSupportedException)
        {
            return false;
        }
    }
}
