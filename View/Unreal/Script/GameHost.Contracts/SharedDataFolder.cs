using UnrealSharp.PalUnreal;

namespace GameHost.Contracts;

/// <summary>Result of moving one relay copy into the shared data folder.</summary>
public sealed record DataImportResult(int Files, int Moved, int Skipped);

/// <summary>Reported from a worker thread while a relay copy is being moved.</summary>
public sealed record DataImportProgress(string GameId, int Done, int Total);

/// <summary>
/// The iOS home of the original game data: one folder the user grants in the
/// Files app ("On My iPad") with a subfolder per game, laid out like Android's
/// <c>/sdcard/Download</c>. It belongs to no app, so uninstalling PalUnreal
/// keeps the data and another app can be granted the same folder.
/// A computer can only write the app's own <c>Documents/&lt;GAME&gt;</c>; that
/// relay copy is moved into the shared folder afterwards.
/// </summary>
public static class SharedDataFolder
{
    /// <summary>Key of the persisted grant. The other keys belong to single games.</summary>
    public const string StorageKey = "GameData";

    /// <summary>Files that identify a game's data folder, as listed in the README.</summary>
    public static IReadOnlyDictionary<string, string[]> Markers { get; } =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["pal3"] = ["basedata/basedata.cpk"],
            ["pal3a"] = ["basedata/basedata.cpk", "scene/SCN.CPK"],
            ["pal4"] = ["gamedata/script.cpk", "gamedata/scenedata.cpk"],
            ["pal5"] = ["Config/Data/MapInfo.ini"],
            ["pal5q"] = ["Config/Data/MapInfo.ini"],
            ["gujian3"] = ["data/_index/303.idx", "data/data000"],
        };

    private static string? _root;

    /// <summary>The granted folder with access started, or null until the user picks one.</summary>
    public static string? Root
    {
        get
        {
            if (_root != null) return _root;
            string path = UProjectStorageLibrary.ResolveAuthorizedFolder(StorageKey);
            _root = path.Length > 0 && Directory.Exists(path) ? path : null;
            return _root;
        }
    }

    /// <summary>Forgets the resolved folder so the next lookup reads a newly picked grant.</summary>
    public static void Reset() => _root = null;

    public static string FolderName(string gameId) => gameId.ToUpperInvariant();

    /// <summary>The game's subfolder of the shared folder, when present.</summary>
    public static string? FindGameFolder(string gameId) =>
        Root is { } root ? FindGameFolder(gameId, root) : null;

    /// <summary>The game's subfolder under an already resolved shared folder.</summary>
    public static string? FindGameFolder(string gameId, string root) => FindChild(root, FolderName(gameId));

    /// <summary>The game's subfolder of the shared folder, when it holds the game data.</summary>
    public static string? FindGameData(string gameId) =>
        FindGameFolder(gameId) is { } folder && HasData(gameId, folder) ? folder : null;

    /// <summary>The game's copy in the app's Documents, the only place a computer can write.</summary>
    public static string? FindRelayCopy(string gameId) =>
        FindChild(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), FolderName(gameId));

    public static bool HasData(string gameId, string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Markers.TryGetValue(gameId, out string[]? markers)) return false;
        return markers.All(marker => File.Exists(Path.Combine(folder, marker)));
    }

    /// <summary>True when a path lies in the app's own sandbox, whose files are deleted with the app.</summary>
    public static bool IsInsideAppContainer(string path) =>
        IsInsideAppContainer(path, Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));

    /// <summary>Container check against a known Documents directory, so tests need no device.</summary>
    public static bool IsInsideAppContainer(string path, string appDocumentsDirectory)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(appDocumentsDirectory)) return false;
        string? container = Path.GetDirectoryName(Normalize(appDocumentsDirectory));
        return container != null && IsWithin(Normalize(path), container);
    }

    /// <summary>Writes and removes a throwaway file to learn whether imports can target the folder.</summary>
    public static bool IsWritable(string folder)
    {
        string probe = Path.Combine(folder, $".palunreal-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>True when the shared folder is the relay copy itself or lies inside it: nothing to move.</summary>
    public static bool SharesRelayCopy(string gameId, string? sharedRoot = null)
    {
        if (FindRelayCopy(gameId) is not { } relay) return false;
        string? root = sharedRoot ?? Root;
        if (root == null) return false;
        string destination = FindGameFolder(gameId, root) ?? Path.Combine(root, FolderName(gameId));
        return IsWithin(Normalize(destination), Normalize(relay));
    }

    /// <summary>
    /// Moves the game's relay copy into <paramref name="sharedRoot"/>. Callers on a
    /// worker thread pass the root resolved on the game thread: reading <see cref="Root"/>
    /// can call into native code, which must stay on the game thread.
    /// </summary>
    public static DataImportResult Import(string gameId, string sharedRoot, Action<DataImportProgress>? progress = null)
    {
        if (string.IsNullOrWhiteSpace(sharedRoot)) throw new ArgumentException("No shared data folder is selected.", nameof(sharedRoot));
        string source = FindRelayCopy(gameId)
            ?? throw new DirectoryNotFoundException($"No {FolderName(gameId)} copy in Documents.");
        string destination = FindGameFolder(gameId, sharedRoot) ?? Path.Combine(sharedRoot, FolderName(gameId));
        if (SharesRelayCopy(gameId, sharedRoot)) throw new InvalidOperationException("The relay copy is already inside the shared folder.");
        return MoveInto(source, destination, gameId, progress);
    }

    /// <summary>
    /// Moves one folder to another location. On the same volume an untouched
    /// game is renamed in one call; otherwise every file is moved and only a
    /// file that cannot be renamed is copied. A file already present with the
    /// same size is kept and its relay copy dropped. Nothing else in
    /// <paramref name="destination"/> is deleted, and an interrupted move can
    /// simply be repeated.
    /// </summary>
    public static DataImportResult MoveInto(string source, string destination, string gameId,
        Action<DataImportProgress>? progress = null)
    {
        List<string> files = EnumerateFiles(source);
        var result = new DataImportResult(files.Count, 0, 0);
        if (string.Equals(Normalize(source), Normalize(destination), StringComparison.OrdinalIgnoreCase))
            return result with { Skipped = files.Count };
        if (files.Count > 0) progress?.Invoke(new DataImportProgress(gameId, 0, files.Count));

        if (!Directory.Exists(destination))
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                Directory.Move(source, destination);
                progress?.Invoke(new DataImportProgress(gameId, files.Count, files.Count));
                return result with { Moved = files.Count };
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Renaming into the shared folder was refused; move the files instead.
            }
        }

        (string File, string Target, bool Replaces) Plan(string file)
        {
            string target = Path.Combine(destination, Path.GetRelativePath(source, file));
            return (file, target, File.Exists(target));
        }
        var plan = files.Select(Plan).ToList();
        int done = 0, moved = 0, skipped = 0;
        // Files that replace an older copy go last, so a refused move stops before touching them.
        for (int pass = 0; pass < 2; pass++)
        {
            foreach (var (file, target, replaces) in plan)
            {
                if (replaces != (pass == 1)) continue;
                if (replaces && new FileInfo(target).Length == new FileInfo(file).Length)
                {
                    File.Delete(file);
                    skipped++;
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    MoveFile(file, target);
                    moved++;
                }
                if (++done % 256 == 0) progress?.Invoke(new DataImportProgress(gameId, done, files.Count));
            }
        }
        progress?.Invoke(new DataImportProgress(gameId, done, files.Count));

        try { DeleteEmptyDirectories(source); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return new DataImportResult(files.Count, moved, skipped);
    }

    private static void MoveFile(string source, string target)
    {
        try { File.Move(source, target, overwrite: true); }
        catch (IOException) when (File.Exists(source))
        {
            // Renaming across volumes is refused; copy instead. This also covers
            // replacement files whose existing target is still present.
            File.Copy(source, target, overwrite: true);
            File.Delete(source);
        }
    }

    private static void DeleteEmptyDirectories(string directory)
    {
        foreach (string child in Directory.GetDirectories(directory)) DeleteEmptyDirectories(child);
        if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
    }

    private static List<string> EnumerateFiles(string directory)
    {
        var files = new List<string>();
        var pending = new Stack<string>();
        pending.Push(directory);
        while (pending.Count > 0)
        {
            string current = pending.Pop();
            string[] entries;
            try { entries = Directory.GetFileSystemEntries(current); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }
            foreach (string entry in entries)
            {
                if ((File.GetAttributes(entry) & FileAttributes.Directory) != 0) pending.Push(entry);
                else files.Add(entry);
            }
        }
        return files;
    }

    /// <summary>Subdirectory of <paramref name="parent"/> with a matching name, when it holds any file.</summary>
    private static string? FindChild(string parent, string name)
    {
        try
        {
            return Directory.GetDirectories(parent).FirstOrDefault(directory =>
                string.Equals(Path.GetFileName(directory), name, StringComparison.OrdinalIgnoreCase) &&
                Directory.EnumerateFileSystemEntries(directory).Any());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // iOS reports one volume as both /var/... and /private/var/....
    private static string Normalize(string path)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return full.StartsWith("/private/", StringComparison.Ordinal) ? full["/private".Length..] : full;
    }

    private static bool IsWithin(string path, string directory) =>
        string.Equals(path, directory, StringComparison.Ordinal) ||
        path.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.Ordinal);
}
