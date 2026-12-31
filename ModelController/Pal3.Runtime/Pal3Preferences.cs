namespace Pal3.Runtime;

public class Pal3Preferences
{
    public float MusicVolume { get; private set; } = 0.5f;
    public float SfxVolume { get; private set; } = 0.5f;
    public event Action<float>? MusicVolumeChanged;

    public void SetMusicVolume(float value)
    {
        if (float.IsNaN(value)) return;
        value = Math.Clamp(value, 0f, 1f);
        if (value == MusicVolume) return;
        MusicVolume = value;
        MusicVolumeChanged?.Invoke(value);
    }

    public void SetSfxVolume(float value)
    {
        if (!float.IsNaN(value)) SfxVolume = Math.Clamp(value, 0f, 1f);
    }
}
