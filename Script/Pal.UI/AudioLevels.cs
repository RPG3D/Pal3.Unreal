namespace Pal.UI;

/// <summary>Normalized volume multipliers shared by the presentation menus.</summary>
public class AudioLevels
{
    public float BgmVolume { get; set; } = 1f;
    public float VoiceVolume { get; set; } = 1f;

    public void Clamp()
    {
        BgmVolume = Sanitize(BgmVolume);
        VoiceVolume = Sanitize(VoiceVolume);
    }

    private static float Sanitize(float volume) =>
        float.IsFinite(volume) ? Math.Clamp(volume, 0f, 1f) : 1f;
}
