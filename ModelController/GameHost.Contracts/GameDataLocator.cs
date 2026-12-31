namespace GameHost.Contracts;

/// <summary>
/// Engine-independent original game data resolution for PAL3/PAL3A/PAL4/PAL5/PAL5Q:
/// environment variables -> granted shared folder / documents -> Steam libraries ->
/// platform defaults / portal fallbacks. All candidates are direct paths so large
/// Documents or Steam common folders are never enumerated.
/// </summary>
public static class GameDataLocator
{
    private sealed class GameSpec
    {
        public string FolderName { get; init; } = string.Empty;
        public string[] EnvironmentVariables { get; init; } = Array.Empty<string>();
        public string[] SharedFolderMarkers { get; init; } = Array.Empty<string>();
        public Func<string, string> Normalize { get; init; } = NormalizeIdentity;
        public Func<string, bool> HasData { get; init; } = _ => false;
    }

    public static string Resolve(
        string gameId,
        string? sharedFolderRoot = null,
        string? documentsDirectory = null,
        IEnumerable<string>? extraCandidates = null,
        string? fallbackPath = null)
    {
        if (!TryGetSpec(gameId, out GameSpec spec)) return fallbackPath ?? string.Empty;

        string? configuredFallback = null;
        foreach (string envName in spec.EnvironmentVariables)
        {
            string? configured = Environment.GetEnvironmentVariable(envName);
            if (string.IsNullOrWhiteSpace(configured)) continue;
            if (configuredFallback == null) configuredFallback = configured;
            string root = spec.Normalize(configured);
            if (spec.HasData(root)) return root;
        }

        if (!string.IsNullOrWhiteSpace(sharedFolderRoot))
        {
            string folder = Path.Combine(sharedFolderRoot!, spec.FolderName);
            if (Directory.Exists(folder) && HasMarkers(folder, spec.SharedFolderMarkers))
            {
                string root = spec.Normalize(folder);
                if (spec.HasData(root)) return root;
            }
        }

        if (!string.IsNullOrWhiteSpace(documentsDirectory))
        {
            if (TryCandidate(spec, Path.Combine(documentsDirectory!, spec.FolderName), out string root)) return root;
            if (TryCandidate(spec, Path.Combine(documentsDirectory!, spec.FolderName, "gamedata"), out root)) return root;
        }

        string? steam = SteamGameInstallations.Find(gameId, raw => spec.HasData(spec.Normalize(raw)));
        if (!string.IsNullOrWhiteSpace(steam))
        {
            string root = spec.Normalize(steam!);
            if (spec.HasData(root)) return root;
        }

        string? defaultSteam = SteamGameInstallations.DefaultInstallPath(gameId);
        if (!string.IsNullOrWhiteSpace(defaultSteam) && TryCandidate(spec, defaultSteam!, out string defaultRoot))
            return defaultRoot;

        string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (!string.IsNullOrWhiteSpace(documents) && TryCandidate(spec, Path.Combine(documents, spec.FolderName), out string documentsRoot))
            return documentsRoot;

        if (extraCandidates != null)
        {
            foreach (string candidate in extraCandidates)
            {
                if (TryCandidate(spec, candidate, out string root)) return root;
            }
        }

        string fallback = !string.IsNullOrWhiteSpace(fallbackPath)
            ? fallbackPath!
            : configuredFallback ?? defaultSteam ?? spec.FolderName;
        return spec.Normalize(fallback);
    }

    public static string DefaultGameRoot(string gameId)
    {
        if (!TryGetSpec(gameId, out GameSpec spec)) return string.Empty;
        return SteamGameInstallations.DefaultInstallPath(gameId) ?? spec.FolderName;
    }

    public static string DefaultGameDataPath(string gameId)
    {
        if (!TryGetSpec(gameId, out GameSpec spec)) return string.Empty;
        return spec.Normalize(SteamGameInstallations.DefaultInstallPath(gameId) ?? spec.FolderName);
    }

    public static bool HasGameData(string gameId, string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !TryGetSpec(gameId, out GameSpec spec)) return false;
        string root = spec.Normalize(path);
        return !string.IsNullOrWhiteSpace(root) && spec.HasData(root);
    }

    private static bool TryCandidate(GameSpec spec, string candidate, out string root)
    {
        root = spec.Normalize(candidate);
        if (string.IsNullOrWhiteSpace(root)) return false;
        try
        {
            return spec.HasData(root);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static bool HasMarkers(string folder, string[] markers)
    {
        foreach (string marker in markers)
        {
            string relative = marker.Replace('/', Path.DirectorySeparatorChar);
            if (!File.Exists(Path.Combine(folder, relative))) return false;
        }
        return true;
    }

    private static bool TryGetSpec(string gameId, out GameSpec spec)
    {
        switch ((gameId ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "pal3":
                spec = new GameSpec
                {
                    FolderName = "PAL3",
                    EnvironmentVariables = new[] { "PAL3_DATA_PATH", "PAL3_DATA" },
                    SharedFolderMarkers = new[] { "basedata/basedata.cpk" },
                    Normalize = NormalizeIdentity,
                    HasData = HasPal3Data,
                };
                return true;
            case "pal3a":
                spec = new GameSpec
                {
                    FolderName = "PAL3A",
                    EnvironmentVariables = new[] { "PAL3A_DATA_PATH", "PAL3A_DATA" },
                    SharedFolderMarkers = new[] { "basedata/basedata.cpk", "scene/SCN.CPK" },
                    Normalize = NormalizeIdentity,
                    HasData = HasPal3Data,
                };
                return true;
            case "pal4":
                spec = new GameSpec
                {
                    FolderName = "PAL4",
                    EnvironmentVariables = new[] { "PAL4_DATA_PATH", "PAL4_DATA" },
                    SharedFolderMarkers = new[] { "gamedata/script.cpk", "gamedata/scenedata.cpk" },
                    Normalize = NormalizePal4,
                    HasData = HasPal4Data,
                };
                return true;
            case "pal5":
                spec = new GameSpec
                {
                    FolderName = "PAL5",
                    EnvironmentVariables = new[] { "PAL5_DATA" },
                    SharedFolderMarkers = new[] { "Config/Data/MapInfo.ini" },
                    Normalize = NormalizeIdentity,
                    HasData = HasPal5Data,
                };
                return true;
            case "pal5q":
                spec = new GameSpec
                {
                    FolderName = "PAL5Q",
                    EnvironmentVariables = new[] { "PAL5Q_DATA", "PAL5_DATA" },
                    SharedFolderMarkers = new[] { "Config/Data/MapInfo.ini" },
                    Normalize = NormalizeIdentity,
                    HasData = HasPal5Data,
                };
                return true;
            default:
                spec = null!;
                return false;
        }
    }

    private static string NormalizeIdentity(string path) =>
        string.IsNullOrWhiteSpace(path) ? string.Empty : path.Trim();

    private static string NormalizePal4(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        string trimmed = path.Trim();
        if (trimmed.Length > 1 && !IsRootPath(trimmed))
            trimmed = trimmed.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(Path.GetFileName(trimmed), "gamedata", StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : Path.Combine(trimmed, "gamedata");
    }

    private static bool IsRootPath(string path)
    {
        if (path.Length == 3 && char.IsLetter(path[0]) && path[1] == ':' &&
            (path[2] == '\\' || path[2] == '/')) return true;
        string? root = Path.GetPathRoot(path);
        return !string.IsNullOrEmpty(root) && string.Equals(path, root, StringComparison.Ordinal);
    }

    private static bool HasPal3Data(string root) =>
        File.Exists(Path.Combine(root, "basedata", "basedata.cpk"));

    private static bool HasPal4Data(string root) =>
        File.Exists(Path.Combine(root, "script.cpk")) &&
        File.Exists(Path.Combine(root, "scenedata.cpk"));

    private static bool HasPal5Data(string root) =>
        Directory.Exists(Path.Combine(root, "Config", "Data")) ||
        Directory.Exists(Path.Combine(root, "gamedata", "Config", "Data"));
}
