using Pal4.Core.Game;
using UnrealSharp.Log;
using UnrealSharp.SharpDemo;

namespace ManagedSharpDemo;

/// <summary>
/// Plays PAL4's loose <c>PALSound/*.wav</c> one-shots. Script requests arrive
/// through <see cref="Pal4GameSession.TryTakeSoundCommand"/>; effect scripts
/// (Sound3DObject/PlaySound3DTask) call <see cref="PlayEffect"/> directly.
/// </summary>
internal sealed class Pal4SoundPlayback : IDisposable
{
    private const int WavAudioType = 7;
    private const float SfxVolume = 0.6f;
    private const int MaxCachedFiles = 96;

    private readonly string? _dataRoot;
    private readonly Dictionary<string, byte[]> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, int> _detached = new();
    private readonly HashSet<int> _effectHandles = new();
    private readonly HashSet<int> _effectLoops = new();
    private readonly HashSet<string> _missing = new(StringComparer.OrdinalIgnoreCase);
    private int _current;
    private long _tick;
    private int _played;
    private int _failed;
    private float _volume = 1f;

    /// <summary>Diagnostics for the <c>sound-stats</c> automation command.</summary>
    public string Summary =>
        $"played={_played} failed={_failed} handles={_detached.Count + _effectHandles.Count + (_current != 0 ? 1 : 0)}";

    public Pal4SoundPlayback(string? dataRoot)
    {
        _dataRoot = string.IsNullOrWhiteSpace(dataRoot) ? null : dataRoot;
    }

    /// <summary>Drains script sound commands and prunes finished samples.</summary>
    public void Tick(Pal4GameSession game)
    {
        while (game.TryTakeSoundCommand(out Pal4SoundCommand command))
        {
            switch (command.Kind)
            {
                case Pal4SoundCommandKind.Play:
                    Play(command.Name, command.Mode, command.Id);
                    break;
                case Pal4SoundCommandKind.PlayOneShot:
                    PlayEffect(command.Name, loop: false);
                    break;
                case Pal4SoundCommandKind.StopCurrent:
                    StopCurrent();
                    break;
                case Pal4SoundCommandKind.StopId:
                    StopDetached(command.Id);
                    break;
                case Pal4SoundCommandKind.ResetScriptData:
                    ResetScriptData();
                    break;
            }
        }

        // Drop handles for components the mixer already finished. Effect
        // one-shots otherwise accumulate here for the whole session.
        if ((++_tick & 31) == 0) PruneFinished();
    }

    private void PruneFinished()
    {
        UPal3AudioHelper.TickAudio();
        if (_current != 0 && !UPal3AudioHelper.IsAudioPlaying(_current)) _current = 0;
        List<int>? stale = null;
        foreach ((int id, int handle) in _detached)
        {
            if (!UPal3AudioHelper.IsAudioPlaying(handle)) (stale ??= new()).Add(id);
        }

        if (stale != null)
        {
            foreach (int id in stale) _detached.Remove(id);
        }

        // One-shot effect samples can be forgotten once the mixer finishes;
        // looping ones stay registered so teardown can always stop them.
        _effectHandles.RemoveWhere(handle =>
            !_effectLoops.Contains(handle) && !UPal3AudioHelper.IsAudioPlaying(handle));
    }

    private void Play(string name, int mode, int id)
    {
        byte[]? data = Read(name);
        if (data == null) return;
        // mode 0 is an infinite current-slot loop; positive modes repeat that
        // many times. Detached requests (mode < 0) always loop.
        int loopCount = mode <= 0 ? -1 : mode;
        int handle = UPal3AudioHelper.PlayAudio(data, WavAudioType, SfxVolume * _volume, loopCount);
        if (handle == 0)
        {
            _failed++;
            UnrealLogger.LogWarning("Pal4", $"[pal4] sound '{name}' could not start");
            return;
        }

        _played++;
        UnrealLogger.Log("Pal4", $"[pal4] sfx '{name}' mode={mode} id={id} handle={handle}");
        if (id >= 0) _detached[id] = handle;
        else _current = handle;
    }

    /// <summary>Plays an effect-owned sound; returns a handle for StopEffect.</summary>
    public int PlayEffect(string file, bool loop)
    {
        byte[]? data = Read(file);
        if (data == null) return 0;
        int handle = UPal3AudioHelper.PlayAudio(data, WavAudioType, SfxVolume * _volume, loop ? -1 : 1);
        if (handle == 0)
        {
            _failed++;
            UnrealLogger.LogWarning("Pal4", $"[pal4] effect sound '{file}' could not start");
        }
        else
        {
            _played++;
            _effectHandles.Add(handle);
            if (loop) _effectLoops.Add(handle);
            UnrealLogger.Log("Pal4", $"[pal4] effect sound '{file}' loop={loop} handle={handle}");
        }

        return handle;
    }

    /// <summary>Applies the non-voice volume to live one-shots and loops.</summary>
    public void SetVolume(float volume)
    {
        _volume = float.IsFinite(volume) ? Math.Clamp(volume, 0f, 1f) : 1f;
        float effective = SfxVolume * _volume;
        if (_current != 0) UPal3AudioHelper.SetAudioVolume(_current, effective);
        foreach (int handle in _detached.Values) UPal3AudioHelper.SetAudioVolume(handle, effective);
        foreach (int handle in _effectHandles) UPal3AudioHelper.SetAudioVolume(handle, effective);
    }

    public void StopEffect(int handle)
    {
        if (handle == 0) return;
        _effectHandles.Remove(handle);
        _effectLoops.Remove(handle);
        UPal3AudioHelper.StopAudio(handle);
    }

    private void StopCurrent()
    {
        if (_current != 0) UPal3AudioHelper.StopAudio(_current);
        _current = 0;
    }

    private void StopDetached(int id)
    {
        if (_detached.Remove(id, out int handle)) UPal3AudioHelper.StopAudio(handle);
    }

    /// <summary>Native block reset: detached samples stop, the current one
    /// keeps playing until it ends or the script stops it.</summary>
    private void ResetScriptData()
    {
        foreach (int handle in _detached.Values) UPal3AudioHelper.StopAudio(handle);
        _detached.Clear();
    }

    private byte[]? Read(string name)
    {
        if (_dataRoot == null || !Pal4SoundLibrary.IsValidName(
                name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name))
        {
            return null;
        }

        string key = name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
        if (_cache.TryGetValue(key, out byte[]? cached)) return cached;
        byte[]? data = Pal4SoundLibrary.ReadWav(_dataRoot, key);
        if (data == null)
        {
            // One line per missing name; ambient effects retry on every spawn.
            if (_missing.Add(key))
            {
                UnrealLogger.LogWarning("Pal4", $"[pal4] missing sound PALSound/{key}.wav");
            }

            return null;
        }

        if (_cache.Count >= MaxCachedFiles) _cache.Clear();
        _cache[key] = data;
        return data;
    }

    public void Dispose()
    {
        StopCurrent();
        foreach (int handle in _detached.Values) UPal3AudioHelper.StopAudio(handle);
        _detached.Clear();
        // Effect-owned loops are not in the script registries. Without this a
        // session teardown (ReleaseSession) could leave one looping forever.
        foreach (int handle in _effectHandles) UPal3AudioHelper.StopAudio(handle);
        _effectHandles.Clear();
        _effectLoops.Clear();
        _cache.Clear();
        _missing.Clear();
    }
}
