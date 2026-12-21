using GameHost.Contracts;
using UnrealSharp.Engine;
using UnrealSharp.SharpDemo;

namespace GameHost;

/// <summary>
/// Random background music on the game-selection launcher. PAL5 and PAL5Q ship
/// plain MP3 tracks under Music/; UPal3AudioHelper decodes them in process and
/// plays them through the audio mixer. Play one at random, then move to another
/// shuffled track when it finishes. Missing installs/tracks are skipped.
/// </summary>
internal sealed class LauncherMusic : IDisposable
{
    private const int MpegAudioType = 6;
    private const float MusicVolume = 0.5f;

    private sealed class Track
    {
        public string GameId = "";
        public string RelativePath = "";
        public string FullPath = "";
    }

    private static readonly (string GameId, string RelativePath)[] Pool =
    {
        ("pal5", "Music/map/004.mp3"),
        ("pal5", "Music/map/015.mp3"),
        ("pal5", "Music/map/023.mp3"),
        ("pal5", "Music/map/025.mp3"),
        ("pal5", "Music/map/030.mp3"),
        ("pal5", "Music/map/046.mp3"),
        ("pal5", "Music/map/100.mp3"),
        ("pal5q", "Music/event/gs01.mp3"),
        ("pal5q", "Music/event/gs02.mp3"),
        ("pal5q", "Music/event/gs14.mp3"),
        ("pal5q", "Music/event/gs16.mp3"),
        ("pal5q", "Music/event/gs18.mp3"),
        ("pal5q", "Music/event/gs19.mp3"),
        ("pal5q", "Music/event/gs31.mp3"),
        ("pal5q", "Music/event/gs32.mp3"),
    };

    private readonly List<Track> _tracks = new();
    private readonly List<Track> _bag = new();
    private readonly Random _random = new();
    private Track? _last;
    private int _handle;
    private long _nextRescan;
    private bool _loggedEmpty;
    private bool _disposed;

    public LauncherMusic()
    {
        BuildTracks(out bool pal5, out bool pal5q);
        UnrealSharp.Log.UnrealLogger.Log("GameHost",
            $"[DotNetPal] launcher music tracks={_tracks.Count} pal5={pal5} pal5q={pal5q}");
        if (_tracks.Count > 0) Advance();
    }

    private void BuildTracks(out bool pal5Found, out bool pal5qFound)
    {
        _tracks.Clear();
        _bag.Clear();
        string? pal5 = ResolveRoot("pal5");
        string? pal5q = ResolveRoot("pal5q");
        pal5Found = pal5 != null;
        pal5qFound = pal5q != null;
        foreach ((string gameId, string relative) in Pool)
        {
            string? root = gameId == "pal5" ? pal5 : pal5q;
            if (root == null) continue;
            string? full = ResolvePath(root, relative);
            if (full == null || !File.Exists(full)) continue;
            _tracks.Add(new Track { GameId = gameId, RelativePath = relative, FullPath = full });
        }
    }

    public void Tick()
    {
        if (_disposed) return;
        if (_tracks.Count == 0)
        {
            // Shared storage permission may only be granted after the launcher appeared.
            long now = Environment.TickCount64;
            if (now < _nextRescan) return;
            _nextRescan = now + 2000;
            BuildTracks(out bool pal5, out bool pal5q);
            if (_tracks.Count > 0)
            {
                _loggedEmpty = false;
                UnrealSharp.Log.UnrealLogger.Log("GameHost",
                    $"[DotNetPal] launcher music tracks={_tracks.Count} pal5={pal5} pal5q={pal5q} (rescanned)");
                Advance();
            }
            else if (!_loggedEmpty)
            {
                _loggedEmpty = true;
                UnrealSharp.Log.UnrealLogger.LogWarning("GameHost", "[DotNetPal] launcher music: no tracks found yet");
            }
            return;
        }
        if (_handle == 0)
        {
            if (Environment.TickCount64 >= _nextRescan) Advance();
            return;
        }
        if (UPal3AudioHelper.IsAudioPlaying(_handle)) return;
        // The mixer consumed the previous track; drop its handle and move on.
        UPal3AudioHelper.StopAudio(_handle);
        _handle = 0;
        Advance();
    }

    private Track TakeNext()
    {
        if (_bag.Count == 0)
        {
            _bag.AddRange(_tracks);
            for (int i = _bag.Count - 1; i > 0; i--)
            {
                int j = _random.Next(i + 1);
                (_bag[i], _bag[j]) = (_bag[j], _bag[i]);
            }
            // Shuffle bag: play every track once before repeating, and never
            // repeat the track that just finished at the bag boundary.
            if (_bag.Count > 1 && _last != null && ReferenceEquals(_bag[0], _last))
                (_bag[0], _bag[^1]) = (_bag[^1], _bag[0]);
        }
        Track next = _bag[0];
        _bag.RemoveAt(0);
        _last = next;
        return next;
    }

    private void Advance()
    {
        if (_disposed || _tracks.Count == 0) return;
        int attempts = Math.Min(_tracks.Count, 3);
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            Track track = TakeNext();
            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(track.FullPath);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                UnrealSharp.Log.UnrealLogger.LogWarning("GameHost",
                    "[DotNetPal] launcher music read failed " + track.RelativePath + ": " + error.Message);
                continue;
            }
            int handle = UPal3AudioHelper.PlayAudio(bytes, MpegAudioType, MusicVolume, 1);
            if (handle == 0)
            {
                UnrealSharp.Log.UnrealLogger.LogWarning("GameHost",
                    "[DotNetPal] launcher music decode failed " + track.RelativePath);
                continue;
            }
            _handle = handle;
            UnrealSharp.Log.UnrealLogger.Log("GameHost",
                $"[DotNetPal] launcher music playing {track.GameId}:{track.RelativePath} bytes={bytes.Length} handle={handle}");
            return;
        }
        // Leave the remaining shuffle bag available after a group of bad files.
        // Avoid retrying the same broken installation every frame.
        _nextRescan = Environment.TickCount64 + 10000;
    }

    private static string? ResolveRoot(string id)
    {
        string variable = id.ToUpperInvariant() + "_DATA";
        string? configured = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrWhiteSpace(configured)) configured = GameHostServices.DataPaths?.Get(id);
        string? located = LocateDataRoot(configured);
        if (located != null) return located;
        string platform = UGameplayStatics.PlatformName;
        if (platform == "Android")
        {
            located = LocateDataRoot("/sdcard/Download/" + id.ToUpperInvariant());
            if (located != null) return located;
        }
        if (platform == "IOS")
        {
            located = LocateDataRoot(SharedDataFolder.FindGameData(id))
                ?? LocateDataRoot(SharedDataFolder.FindRelayCopy(id));
            if (located != null) return located;
        }
        string? steam = SteamGameInstallations.Find(id, root => LocateDataRoot(root) != null);
        return LocateDataRoot(steam);
    }

    private static string? LocateDataRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string? root = ResolvePath(path.Trim(), "");
        if (root == null) return null;
        if (ResolvePath(root, "Config/Data") is { } config && Directory.Exists(config)) return root;
        if (ResolvePath(root, "gamedata") is { } nested && ResolvePath(nested, "Config/Data") is { } inner &&
            Directory.Exists(inner))
            return nested;
        return null;
    }

    /// <summary>Case-insensitive path walk matching Pal5Vfs.Resolve (Android is case-sensitive).</summary>
    private static string? ResolvePath(string root, string relative)
    {
        string current = root;
        if (string.IsNullOrEmpty(relative)) return Directory.Exists(current) ? current : null;
        foreach (string segment in relative.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Directory.Exists(current)) return null;
            string direct = Path.Combine(current, segment);
            if (File.Exists(direct) || Directory.Exists(direct))
            {
                current = direct;
                continue;
            }
            string? match = null;
            try
            {
                foreach (string entry in Directory.EnumerateFileSystemEntries(current))
                {
                    if (string.Equals(Path.GetFileName(entry), segment, StringComparison.OrdinalIgnoreCase))
                    {
                        match = entry;
                        break;
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return null;
            }
            if (match == null) return null;
            current = match;
        }
        return File.Exists(current) || Directory.Exists(current) ? current : null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_handle != 0)
        {
            UPal3AudioHelper.StopAudio(_handle);
            _handle = 0;
        }
    }
}
