using Pal4.Core.Game;

internal static class Pal4AudioChecks
{
    public static void Run(Action<bool, string> check)
    {
        string directory = Path.Combine(Path.GetTempPath(),
            "pal4-audio-" + Guid.NewGuid().ToString("N"));
        try
        {
            string path = Path.Combine(directory, "PAL4Audio.json");
            var defaults = new Pal4AudioSettings();
            check(defaults.BgmVolume == 1f && defaults.VoiceVolume == 1f,
                "Audio settings default to 100% for music/effects and voice");

            var saved = new Pal4AudioSettings { BgmVolume = 0.55f, VoiceVolume = 1.4f };
            check(saved.Save(path), "Audio settings save to disk");
            Pal4AudioSettings loaded = Pal4AudioSettings.Load(path);
            check(MathF.Abs(loaded.BgmVolume - 0.55f) < 1e-4f &&
                  MathF.Abs(loaded.VoiceVolume - 1f) < 1e-4f,
                "Audio settings round-trip and clamp the voice volume");

            File.WriteAllText(path, "{ not json");
            Pal4AudioSettings corrupt = Pal4AudioSettings.Load(path);
            check(corrupt.BgmVolume == 1f && corrupt.VoiceVolume == 1f,
                "A corrupt audio settings file falls back to defaults");

            var invalid = new Pal4AudioSettings { BgmVolume = float.NaN, VoiceVolume = -2f };
            invalid.Clamp();
            check(invalid.BgmVolume == 1f && invalid.VoiceVolume == 0f,
                "Non-finite and negative volumes are sanitized");
        }
        finally
        {
            try { Directory.Delete(directory, true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
