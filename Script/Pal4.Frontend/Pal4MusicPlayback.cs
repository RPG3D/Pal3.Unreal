using Pal4.Core.Game;
using Pal.UI;
using UnrealSharp.Log;
using UnrealSharp.SharpDemo;

namespace ManagedSharpDemo;

internal sealed class Pal4MusicPlayback : IDisposable
{
    private readonly MusicEnvelope _music = new();
    private readonly string? _dataRoot;
    private Task<byte[]>? _pending;
    private string? _track;
    private int _revision;
    private int _handle;
    private bool _muted;
    private float _volume = 1f;

    public Pal4MusicPlayback(string? dataRoot)
    {
        _music.Start(0.4f);
        _dataRoot = string.IsNullOrWhiteSpace(dataRoot) ? null : dataRoot;
    }

    public void Tick(string? track, int revision, bool muted)
    {
        if (_dataRoot == null) return;

        if (_track != track || _revision != revision)
        {
            Stop();
            _track = track;
            _revision = revision;
            if (track != null) _pending = Task.Run(() => Pal4MusicLibrary.ReadTrack(_dataRoot, track));
        }

        if (_handle != 0 && _muted != muted)
        {
            UPal3AudioHelper.SetAudioVolume(_handle, _music.Volume(_volume, muted));
        }
        _muted = muted;

        if (_pending is not { IsCompleted: true } pending) return;
        _pending = null;
        try
        {
            byte[] music = pending.GetAwaiter().GetResult();
            _handle = UPal3AudioHelper.PlayAudio(music, APal4Driver.MpegAudioType,
                _music.Volume(_volume, muted), MusicEnvelope.LoopForever);
            if (_handle != 0) UnrealLogger.Log("Pal4", $"[pal4] playing BGM '{track}'");
            else UnrealLogger.LogWarning("Pal4", $"[pal4] audio could not start for BGM '{track}'");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            UnrealLogger.LogWarning("Pal4", $"[pal4] cannot read BGM '{track}': {error.Message}");
        }
    }

    /// <summary>Applies the user's music volume to the live track immediately.</summary>
    public void SetVolume(float volume)
    {
        _volume = float.IsFinite(volume) ? Math.Clamp(volume, 0f, 1f) : 1f;
        if (_handle != 0) UPal3AudioHelper.SetAudioVolume(_handle, _music.Volume(_volume, _muted));
    }

    public void Stop()
    {
        if (_handle != 0) UPal3AudioHelper.StopAudio(_handle);
        _handle = 0;
        if (_pending is { } pending)
        {
            // A superseded read has no playback consumer, but its failure must still be observed.
            _ = pending.ContinueWith(task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            _pending = null;
        }
        _track = null;
        _revision = 0;
    }

    public void Dispose() => Stop();
}
