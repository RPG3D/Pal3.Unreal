using System.Text.Json;

namespace Pal.UI;

/// <summary>Normalized volume multipliers shared by the presentation menus.</summary>
public class AudioLevels
{
    public float BgmVolume { get; set; } = 1f;
    public float VoiceVolume { get; set; } = 1f;

    public static T Parse<T>(string? text) where T : AudioLevels, new()
    {
        if (string.IsNullOrWhiteSpace(text)) return new T();
        try
        {
            var levels = JsonSerializer.Deserialize<T>(text) ?? new T();
            levels.Clamp();
            return levels;
        }
        catch (JsonException) { return new T(); }
    }

    public string Serialize()
    {
        Clamp();
        return JsonSerializer.Serialize(this);
    }

    public bool Adjust(string action)
    {
        switch (action)
        {
            case "pal4_audio_bgm_minus": BgmVolume -= 0.1f; break;
            case "pal4_audio_bgm_plus": BgmVolume += 0.1f; break;
            case "pal4_audio_voice_minus": VoiceVolume -= 0.1f; break;
            case "pal4_audio_voice_plus": VoiceVolume += 0.1f; break;
            default: return false;
        }
        Clamp();
        return true;
    }

    public void Clamp()
    {
        BgmVolume = Sanitize(BgmVolume);
        VoiceVolume = Sanitize(VoiceVolume);
    }

    private static float Sanitize(float volume) =>
        float.IsFinite(volume) ? Math.Clamp(volume, 0f, 1f) : 1f;
}

/// <summary>Normalized fade independent of user gain. A muted track can still finish a fade-out.</summary>
public sealed class MusicEnvelope
{
    public const int LoopForever = -1;
    private float _amount = 1;
    private float _rate;
    private float _level = 1;
    public bool Fading => _rate != 0;
    public bool Stopped { get; private set; }

    public void Start(float level)
    {
        _level = Math.Clamp(level, 0, 1);
        _amount = 1;
        _rate = 0;
        Stopped = false;
    }

    public float Volume(float gain, bool muted = false) => muted ? 0 : _level * _amount * Math.Clamp(gain, 0, 1);

    public void Fade(bool fadeIn, double milliseconds)
    {
        if (fadeIn) _amount = 0;
        Stopped = false;
        _rate = (fadeIn ? 1f : -1f) / MathF.Max((float)milliseconds / 1000, 0.05f);
    }

    public void Advance(float seconds)
    {
        if (!Fading) return;
        _amount = Math.Clamp(_amount + _rate * Math.Clamp(seconds, 0, 0.1f), 0, 1);
        if (_rate > 0 ? _amount >= 1 : _amount <= 0)
        {
            Stopped = _rate < 0;
            _rate = 0;
        }
    }
}
