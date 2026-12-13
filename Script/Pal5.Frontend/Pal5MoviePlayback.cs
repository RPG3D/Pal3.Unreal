namespace ManagedSharpDemo;

using Pal5.Core.Game;
using UnrealSharp;
using UnrealSharp.CoreUObject;
using UnrealSharp.Log;
using UnrealSharp.RuntimeBinkVideo;

/// <summary>Plays PAL5's loose Bink movies by converting them to cached MP4.</summary>
internal sealed class Pal5MoviePlayback : IDisposable
{
    private readonly Pal5GameData _data;
    private readonly string _cacheDirectory;
    private URuntimeBinkConversion? _conversion;
    private URuntimeBinkVideoWidget? _video;
    private string? _cachePath;
    private string? _stagedPath;
    private bool _preparing;

    public Pal5MoviePlayback(Pal5GameData data)
    {
        _data = data;
        _cacheDirectory = Path.Combine(
            UnrealSharp.SharpDemo.UProjectFileLibrary.SavedDirectory, "Movies", data.Profile.GameId.ToUpperInvariant());
        Directory.CreateDirectory(_cacheDirectory);
    }

    public bool Active => _preparing || (_video != null && _video.IsValid() && _video.PlaybackActive);

    public void Play(int movieId)
    {
        Stop();
        _cachePath = Path.Combine(_cacheDirectory, movieId + ".mp4");
        if (File.Exists(_cachePath))
        {
            OpenVideo();
            return;
        }

        byte[]? bytes = _data.LoadMovie(movieId);
        if (bytes == null)
        {
            UnrealLogger.LogWarning("Pal5", $"[pal5] movie {movieId} is missing");
            return;
        }

        // URuntimeBinkConversion requires a ".staged.bik" input name and an
        // ".mp4" output in the same directory.
        _stagedPath = Path.Combine(_cacheDirectory, movieId + ".staged.bik");
        File.WriteAllBytes(_stagedPath, bytes);
        _conversion = URuntimeBinkConversion.ConvertStagedFile(_stagedPath, _cachePath)
            ?? throw new InvalidOperationException("Could not start PAL5 Bink conversion.");
        _preparing = true;
        UnrealLogger.Log("Pal5", $"[pal5] converting movie {movieId} ({bytes.Length} bytes)");
    }

    /// <summary>Returns true while the movie (or its preparation) is active.</summary>
    public bool Tick()
    {
        if (_video != null)
        {
            if (_video.IsValid() && _video.PlaybackActive) return true;
            Stop();
            return false;
        }

        if (_conversion == null) return false;
        int result = _conversion.IsValid() ? _conversion.QueryResult() : -1;
        if (result == 0) return true;
        _conversion = null;
        _preparing = false;
        if (result < 0)
        {
            UnrealLogger.LogWarning("Pal5", "[pal5] Bink conversion failed; skipping movie");
            CleanupStaged();
            return false;
        }

        OpenVideo();
        return _video != null && _video.IsValid() && _video.PlaybackActive;
    }

    public void Skip() => Stop();

    private void OpenVideo()
    {
        CleanupStaged();
        if (_cachePath == null) return;
        _video = URuntimeBinkVideoWidget.OpenVideo(_cachePath, 125, new FVector2D(0, 1), false);
        _preparing = false;
        UnrealLogger.Log("Pal5", $"[pal5] playing movie '{Path.GetFileName(_cachePath)}'");
    }

    private void Stop()
    {
        if (_video is { } video && video.IsValid()) video.CloseVideo();
        _video = null;
        _conversion = null;
        _preparing = false;
        CleanupStaged();
    }

    private void CleanupStaged()
    {
        if (_stagedPath == null) return;
        try
        {
            if (File.Exists(_stagedPath)) File.Delete(_stagedPath);
        }
        catch (IOException)
        {
        }

        _stagedPath = null;
    }

    public void Dispose() => Stop();
}
