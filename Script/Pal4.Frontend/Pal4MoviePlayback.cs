using Pal4.Core.Archive;
using UnrealSharp.CoreUObject;
using UnrealSharp.Log;
using UnrealSharp.RuntimeBinkVideo;
using UnrealSharp.RuntimeWidgetLayout;

namespace ManagedSharpDemo;

internal sealed class Pal4MoviePlayback(string dataRoot, string cacheDirectory, string loadingLayout) : IDisposable
{
    private string? _cachePath;
    private Task<string>? _staging;
    private URuntimeBinkConversion? _conversion;
    private URuntimeBinkVideoWidget? _video;
    private Pal4LoadingScreen? _loadingScreen;
    private URuntimeJsonWidget? _loading;
    private volatile int _stagingPercent;

    public bool Tick(string movie, bool skip, float deltaTime)
    {
        if (skip)
        {
            Stop();
            UnrealLogger.Log("Pal4", $"[pal4] movie skipped: {movie}");
            return false;
        }

        try
        {
            if (_video != null)
            {
                if (_video.IsValid() && _video.PlaybackActive) return true;
                if (!_video.IsValid() || _video.PlaybackFailed)
                {
                    throw new InvalidOperationException("UE could not finish playback.");
                }
                Stop();
                return false;
            }

            if (_cachePath == null) Prepare(movie);
            if (_staging is { } staging)
            {
                if (!staging.IsCompleted)
                {
                    // Staging is the CPK -> cache copy. Report it as the first
                    // 10% so the bar advances monotonically instead of using
                    // the indeterminate fill/empty sweep.
                    float stagingProgress = Math.Clamp(_stagingPercent, 0, 100) / 100f;
                    TickLoading(deltaTime, stagingProgress * 0.1f);
                    return true;
                }

                _staging = null;
                string staged = staging.GetAwaiter().GetResult();
                try
                {
                    _conversion = URuntimeBinkConversion.ConvertStagedFile(staged, _cachePath!)
                        ?? throw new InvalidOperationException("Could not start Bink conversion.");
                }
                finally
                {
                    if (_conversion == null) DeleteStaged(staged);
                }
            }

            if (_conversion is { } conversion)
            {
                int result = conversion.IsValid() ? conversion.QueryResult() : -1;
                if (result == 0)
                {
                    float progress = Math.Clamp(conversion.QueryProgress(), 0f, 1f);
                    _loadingScreen?.SetTask("正在转换视频", Path.GetFileName(_cachePath) ?? string.Empty);
                    _loading?.SetElementProgress("movie_progress", progress);
                    TickLoading(deltaTime, 0.1f + progress * 0.9f);
                    return true;
                }
                _conversion = null;
                if (result < 0) throw new InvalidOperationException("Bink conversion failed.");
            }

            // The script can start a logo movie while the actdrop is black;
            // keep the video above the fade (120) but below the touch buttons
            // (130, "跳过"/Menu) and the loading screen (200).
            _video = URuntimeBinkVideoWidget.OpenVideo(_cachePath!, 125, new FVector2D(0, 1), false)
                ?? throw new InvalidOperationException("UE could not open the converted movie.");
            RemoveLoading();
            return true;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            ArgumentException or InvalidOperationException)
        {
            Stop();
            UnrealLogger.LogWarning("Pal4", $"[pal4] movie unavailable, skipped '{movie}': {error.Message}");
            return false;
        }
    }

    private void Prepare(string movie)
    {
        string name = Path.GetFileNameWithoutExtension(movie);
        if (name.Length == 0 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ||
            !string.Equals(movie, name + ".bik", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Invalid PAL4 movie name.", nameof(movie));
        }

        string key = name.ToLowerInvariant();

        // PAL4 ships Bink 1 movies; the iOS BinkMedia SDK only decodes Bink 2,
        // and iOS has no ffmpeg/VLC to transcode on device. A movies folder
        // next to gamedata may hold pre-converted H.264 MP4s; prefer it so the
        // same PAL4 data layout works on every platform.
        string movieRoot = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(dataRoot)) ?? dataRoot;
        string preparedPath = Path.Combine(movieRoot, "movies", key + ".mp4");
        if (new FileInfo(preparedPath) is { Exists: true, Length: > 0 })
        {
            _cachePath = preparedPath;
            return;
        }

        string cachePath = Path.Combine(cacheDirectory, key + ".mp4");
        _cachePath = cachePath;
        if (new FileInfo(cachePath) is { Exists: true, Length: > 0 }) return;

        _stagingPercent = 0;
        _loadingScreen = Pal4LoadingScreen.TryCreate(dataRoot);
        if (_loadingScreen == null)
        {
            _loading = URuntimeJsonWidgetLibrary.CreateJsonWidgetFromFile(loadingLayout, 100, false);
        }
        else
        {
            _loadingScreen.SetTask("正在准备视频", movie);
        }

        _staging = Task.Run(() => StageMovie(movie, key, cachePath));
    }

    private string StageMovie(string movie, string key, string cachePath)
    {
        string archiveName = key is "1a" or "pal4a" or "end2" ? "VideoA.cpk" : "videob.cpk";
        using Pal4CpkArchive archive = Pal4CpkArchive.Open(Path.Combine(dataRoot, archiveName));
        Pal4CpkEntry entry = archive.Find(movie) ?? throw new FileNotFoundException($"'{movie}' is missing from {archiveName}.");

        Directory.CreateDirectory(cacheDirectory);
        string staged = cachePath + "." + Guid.NewGuid().ToString("N") + ".staged.bik";
        try
        {
            using var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            archive.CopyFileTo(entry, output, (written, total) =>
            {
                if (total > 0)
                {
                    _stagingPercent = (int)Math.Min(100, written * 100 / total);
                }
            });
            return staged;
        }
        catch
        {
            DeleteStaged(staged);
            throw;
        }
    }

    public void Stop()
    {
        if (_video is { } video && video.IsValid()) video.CloseVideo();
        _video = null;
        RemoveLoading();

        // The native converter owns the staging file once it accepts the job.
        if (_conversion is { } conversion && conversion.IsValid()) conversion.ReleaseHandle();
        _conversion = null;
        if (_staging is { } staging)
        {
            _ = staging.ContinueWith(task =>
            {
                if (task.IsCompletedSuccessfully) DeleteStaged(task.Result);
                else _ = task.Exception;
            }, TaskScheduler.Default);
            _staging = null;
        }
        _cachePath = null;
    }

    private void TickLoading(float deltaTime, float progress)
    {
        _loadingScreen?.SetProgress(progress);
        _loadingScreen?.Tick(deltaTime);
    }

    private void RemoveLoading()
    {
        _loadingScreen?.Dispose();
        _loadingScreen = null;
        if (_loading is { } loading && loading.IsValid()) URuntimeJsonWidgetLibrary.RemoveJsonWidget(loading);
        _loading = null;
    }

    private static void DeleteStaged(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose() => Stop();
}
