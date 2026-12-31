namespace ManagedPalUnreal;

using System.Diagnostics;
using UnrealSharp;
using Pal5.Core.Game;
using Pal.UI;
using UnrealSharp.PalUnreal;

/// <summary>PAL5 BGM and one-shot SFX through the existing UE audio helper.</summary>
internal sealed class Pal5AudioPlayback : IDisposable
{
    private const int MpegAudioType = 6;
    private const int WavAudioType = 7;
    private const float MusicVolume = 0.5f;
    private const float SoundVolume = 0.7f;

    private readonly Pal5GameData _data;
    private readonly HashSet<int> _effects = new();
    private int _loop;
    private float _loopGain;
    private int _music;
    private int _voice;
    private int _lastSound;
    private int _voiceId;
    private float _voiceTail;
    private double _voiceReadMs, _voicePlayMs;
    private int _tick;
    private readonly MusicEnvelope _musicFade = new();

    public Pal5AudioPlayback(Pal5GameData data) => _data = data;

    public float MusicGain { get; private set; } = 1f;
    public float VoiceGain { get; private set; } = 1f;

    public void SetMusicGain(float gain)
    {
        gain = Math.Clamp(gain, 0f, 1f);
        MusicGain = gain;
        if (_loop != 0) UPal3AudioHelper.SetAudioVolume(_loop, _loopGain * gain);
        if (_music != 0) UPal3AudioHelper.SetAudioVolume(_music, _musicFade.Volume(gain));
    }

    public void SetVoiceGain(float gain)
    {
        VoiceGain = Math.Clamp(gain, 0f, 1f);
        if (_voice != 0) UPal3AudioHelper.SetAudioVolume(_voice, VoiceGain);
    }

    public void PlayMusic(int id, float volume = 0f, double fadeMilliseconds = 0)
    {
        if (_music != 0)
        {
            UPal3AudioHelper.StopAudio(_music);
            _music = 0;
        }

        if (id <= 0) return;
        byte[]? bytes = _data.LoadMusic(id);
        if (bytes == null)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] music {id} is missing");
            return;
        }

        int type = _data.Config.MusicPaths.TryGetValue(id, out string? path) &&
                   path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)
            ? WavAudioType
            : MpegAudioType;
        _musicFade.Start(volume > 0 ? volume / 100 : MusicVolume);
        if (fadeMilliseconds > 0) _musicFade.FadeRange(fadeMilliseconds, 0f, 1f);
        // Keep the mixer clock running at zero gain, including fade-in from silence.
        _music = UPal3AudioHelper.PlayAudioAtFrame(bytes, type, _musicFade.Volume(MusicGain),
            MusicEnvelope.LoopForever, 0);
        UnrealSharp.Log.UnrealLogger.Log("Pal5",
            $"[pal5] music id={id} type={(type == WavAudioType ? "wav" : "mp3")} bytes={bytes.Length} handle={_music}");
    }

    public void PlayTitleSound(int id, float volume)
    {
        // The title script retries every second, but a single wave recording
        // lasts about eleven seconds. Don't overlap it or reload it per tick.
        if (id >= 0 && _lastSound != 0 && UPal3AudioHelper.IsAudioPlaying(_lastSound)) return;
        PlaySound(id, volume);
    }

    public void PlaySound(int id, float volume = 0f)
    {
        if (id < 0)
        {
            if (_lastSound != 0 && _lastSound == _loop)
            {
                StopLoop();
                return;
            }
            if (_lastSound != 0)
            {
                UPal3AudioHelper.StopAudio(_lastSound);
                _effects.Remove(_lastSound);
                _lastSound = 0;
            }
            return;
        }

        byte[]? bytes = _data.LoadSound(id);
        if (bytes == null) return;
        float gain = volume > 0f ? Math.Clamp(volume / 100f, 0f, 1f) : SoundVolume;
        int handle = UPal3AudioHelper.PlayAudio(bytes, WavAudioType, gain * MusicGain, 1);
        if (handle != 0)
        {
            _effects.Add(handle);
            _lastSound = handle;
            UnrealSharp.Log.UnrealLogger.Log("Pal5", $"[pal5] sound id={id} bytes={bytes.Length} handle={handle}");
        }
    }

    public void FadeIn(double milliseconds, float? from = null, float to = 100f)
    {
        if (_music == 0) return;
        _musicFade.FadeRange(milliseconds, from / 100f, to / 100f);
        UPal3AudioHelper.SetAudioVolume(_music, _musicFade.Volume(MusicGain));
    }

    public void FadeOut(double milliseconds, float? from = null, float to = 0f)
    {
        if (_music == 0) return;
        _musicFade.FadeRange(milliseconds, from / 100f, to / 100f);
        UPal3AudioHelper.SetAudioVolume(_music, _musicFade.Volume(MusicGain));
    }

    public string VoiceStats =>
        $"id={_voiceId} handle={_voice} playing={_voice != 0 && UPal3AudioHelper.IsAudioPlaying(_voice)} " +
        $"readMs={_voiceReadMs:F2} playMs={_voicePlayMs:F2}";

    // Only timed auto-advance needs the mixer state. Don't guess the duration
    // from an MP3 header or truncate a long line after a fixed timeout.
    public bool HoldForVoice(float dt)
    {
        if (_voice == 0) return false;
        if (UPal3AudioHelper.IsAudioPlaying(_voice)) return true;
        _voiceTail -= dt;
        return _voiceTail > 0;
    }

    public void PlayVoice(int stringId)
    {
        StopVoice();
        _voiceId = stringId;
        _voicePlayMs = 0;
        string path = _data.SpeechPath(stringId);
        long start = Stopwatch.GetTimestamp();
        bool found;
        IList<byte> bytes;
        using (Profiler.TraceScope("Pal5.Voice.Read"))
            found = UProjectFileLibrary.ReadBytes(path, out bytes);
        _voiceReadMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (!found || bytes.Count == 0) return;

        int type = path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) ? MpegAudioType : WavAudioType;
        start = Stopwatch.GetTimestamp();
        using (Profiler.TraceScope("Pal5.Voice.Play"))
            _voice = UPal3AudioHelper.PlayAudio(bytes, type, VoiceGain, 1);
        _voicePlayMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        _voiceTail = 0.15f;
        UnrealSharp.Log.UnrealLogger.Log("Pal5",
            $"[pal5] voice id={stringId} bytes={bytes.Count} handle={_voice}");
    }

    public void StopVoice()
    {
        if (_voice != 0) UPal3AudioHelper.StopAudio(_voice);
        _voice = 0;
        _voiceTail = 0f;
    }

    public void StopLoop()
    {
        if (_loop == 0) return;
        UPal3AudioHelper.StopAudio(_loop);
        if (_lastSound == _loop) _lastSound = 0;
        UnrealSharp.Log.UnrealLogger.Log("Pal5", $"[pal5] sound-loop stopped handle={_loop}");
        _loop = 0;
    }

    public void PlaySoundLoop(int id, float volume = 0f)
    {
        StopLoop();
        if (id < 0) return;
        byte[]? bytes = _data.LoadSound(id);
        if (bytes == null) return;
        float gain = volume > 0f ? Math.Clamp(volume / 100f, 0f, 1f) * 0.5f : SoundVolume * 0.5f;
        _loopGain = gain;
        int handle = UPal3AudioHelper.PlayAudio(bytes, WavAudioType, gain * MusicGain, -1);
        if (handle != 0)
        {
            _loop = _lastSound = handle;
            UnrealSharp.Log.UnrealLogger.Log("Pal5", $"[pal5] sound-loop id={id} bytes={bytes.Length} handle={handle}");
        }
    }

    public void Tick(float deltaSeconds)
    {
        // Keep the faded-out stream alive at zero gain so a later
        // MusicFadeIn can restore the same track (rest points and scenes).
        if (_music != 0 && _musicFade.Fading)
        {
            _musicFade.Advance(deltaSeconds);
            UPal3AudioHelper.SetAudioVolume(_music, _musicFade.Volume(MusicGain));
        }

        if ((++_tick & 31) != 0) return;
        UPal3AudioHelper.TickAudio();
        _effects.RemoveWhere(handle => !UPal3AudioHelper.IsAudioPlaying(handle));
    }

    public void Dispose()
    {
        StopVoice();
        if (_music != 0) UPal3AudioHelper.StopAudio(_music);
        _music = 0;
        foreach (int handle in _effects) UPal3AudioHelper.StopAudio(handle);
        _effects.Clear();
        StopLoop();
        _lastSound = 0;
    }
}
