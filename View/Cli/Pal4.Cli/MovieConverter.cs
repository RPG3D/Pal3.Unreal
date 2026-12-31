namespace Pal4.Cli;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Pal4.Core.Archive;

/// <summary>Headless media: extract/convert into Saved, then resume the script.
/// No player, window or engine dependency; ffmpeg uses the UE converter's flags.</summary>
internal sealed class MovieConverter(string dataRoot) : IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private Task<string>? _job;
    private string? _movie;
    private readonly List<object> _completed = new();
    private readonly Stopwatch _time = new();
    public IReadOnlyList<object> Completed => _completed;

    public void Reset()
    {
        if (_job is { IsCompleted: false }) throw new InvalidOperationException("Wait for movie conversion before replacing the session.");
        _job = null;
        _movie = null;
        _completed.Clear();
    }

    public bool Poll(string movie)
    {
        if (_job == null)
        {
            _movie = movie;
            _time.Restart();
            _job = Task.Run(() => Convert(movie, _lifetime.Token));
        }
        if (_movie != movie) throw new InvalidOperationException("Another movie conversion is still active.");
        if (!_job.IsCompleted) return false;
        string path = _job.GetAwaiter().GetResult();
        _completed.Add(new { movie, path, seconds = _time.Elapsed.TotalSeconds, playback = false });
        _job = null;
        _movie = null;
        return true;
    }

    private static string Executable => Environment.GetEnvironmentVariable("RUNTIME_BINK_FFMPEG")
        ?? (OperatingSystem.IsWindows() ? Path.GetFullPath("Binaries/ThirdParty/FFmpeg/Win64/ffmpeg.exe") : "ffmpeg");

    private async Task<string> Convert(string movie, CancellationToken token)
    {
        string key = Path.GetFileNameWithoutExtension(movie).ToLowerInvariant();
        if (key.Length == 0 || !key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ||
            !string.Equals(movie, key + ".bik", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Invalid movie name: " + movie);
        string directory = Path.GetFullPath("Saved/Movies/PAL4");
        Directory.CreateDirectory(directory);
        string output = Path.Combine(directory, key + ".mp4");
        if (new FileInfo(output) is { Exists: true, Length: > 0 }) return output;
        string staged = output + "." + Guid.NewGuid().ToString("N") + ".staged.bik";
        string partial = output + "." + Guid.NewGuid().ToString("N") + ".mp4";
        try
        {
            string archiveName = key is "1a" or "pal4a" or "end2" ? "VideoA.cpk" : "videob.cpk";
            using (var archive = Pal4CpkArchive.Open(Path.Combine(dataRoot, archiveName)))
            using (var stream = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                archive.CopyFileTo(archive.Find(movie) ?? throw new FileNotFoundException(movie + " missing from " + archiveName), stream);
            token.ThrowIfCancellationRequested();
            var start = new ProcessStartInfo(Executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            foreach (string arg in new[] { "-nostdin", "-hide_banner", "-loglevel", "error", "-y", "-i", staged,
                "-map", "0:v:0", "-map", "0:a:0?", "-c:v", "libx264", "-preset", "veryfast", "-threads", "2",
                "-pix_fmt", "yuv420p", "-c:a", "aac", "-movflags", "+faststart", partial }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new IOException("Cannot start ffmpeg.");
            Task<string> error = process.StandardError.ReadToEndAsync();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch { if (!process.HasExited) process.Kill(entireProcessTree: true); throw; }
            if (process.ExitCode != 0) throw new IOException("Movie conversion failed: " + await error);
            if (!File.Exists(partial) || new FileInfo(partial).Length == 0) throw new IOException("Empty converted movie.");
            File.Move(partial, output, true);
            return output;
        }
        finally
        {
            foreach (string path in new[] { staged, partial })
                try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        try { _job?.Wait(TimeSpan.FromSeconds(5)); } catch (AggregateException) { }
        _lifetime.Dispose();
    }
}
