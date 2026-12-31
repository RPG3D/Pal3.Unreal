using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace GameHost.Contracts;

/// <summary>Discovers locally installed Steam game directories without starting Steam.</summary>
public static class SteamGameInstallations
{
    private static readonly Regex VdfTokens = new("\"(?:\\\\.|[^\"\\\\])*\"|//[^\\r\\n]*|[{}]");
    private static bool IsWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
    private static bool IsMacOS => RuntimeInformation.IsOSPlatform(OSPlatform.OSX);
    private static bool IsLinux => RuntimeInformation.IsOSPlatform(OSPlatform.Linux);
    private static StringComparer PathComparer => IsWindows || IsMacOS
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    internal static bool TryGetAppInfo(string gameId, out string appId, out string defaultFolder)
    {
        switch ((gameId ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "pal3":
                appId = "1536070";
                defaultFolder = "PAL3";
                return true;
            case "pal3a":
                appId = "1536080";
                defaultFolder = "PAL3A";
                return true;
            case "pal4":
                appId = "681820";
                defaultFolder = "Chinese Paladin 4";
                return true;
            case "pal5":
                appId = "681830";
                defaultFolder = "Chinese Paladin 5";
                return true;
            case "pal5q":
                appId = "681840";
                defaultFolder = "Chinese Paladin 5 Prequel";
                return true;
            case "gujian3":
                appId = "994280";
                defaultFolder = "Gujian3";
                return true;
            default:
                appId = string.Empty;
                defaultFolder = string.Empty;
                return false;
        }
    }

    public static string? DefaultInstallPath(string gameId)
    {
        if (!TryGetAppInfo(gameId, out _, out string defaultFolder)) return null;
        string? root = PreferredSteamRoot();
        return root == null ? null : Path.Combine(root, "steamapps", "common", defaultFolder);
    }

    public static string? Find(string gameId, Func<string, bool> hasGameData) =>
        Find(gameId, SteamRoots(), hasGameData);

    public static string? Find(string gameId, IEnumerable<string> steamRoots, Func<string, bool> hasGameData)
    {
        if (!TryGetAppInfo(gameId, out string appId, out string defaultFolder)) return null;

        var checkedLibraries = new HashSet<string>(PathComparer);
        foreach (string root in steamRoots.Where(Directory.Exists).Distinct(PathComparer))
        {
            var libraries = new List<string> { root };
            libraries.AddRange(ReadLibraryFolders(Path.Combine(root, "steamapps", "libraryfolders.vdf")));
            foreach (string rawLibrary in libraries)
            {
                if (string.IsNullOrWhiteSpace(rawLibrary)) continue;
                string library = rawLibrary.Trim();
                if (!Path.IsPathRooted(library)) continue;
                if (library.Length > 1)
                    library = library.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (library.Length == 0 || !checkedLibraries.Add(library) || !Directory.Exists(library))
                    continue;

                string steamApps = Path.Combine(library, "steamapps");
                string common = Path.Combine(steamApps, "common");
                if (!Directory.Exists(common)) continue;

                string? installedFolder = null;
                foreach (VdfField field in ReadFields(Path.Combine(steamApps, $"appmanifest_{appId}.acf")))
                {
                    if (field.Depth == 1 && field.Root.Equals("AppState", StringComparison.OrdinalIgnoreCase) &&
                        field.Key.Equals("installdir", StringComparison.OrdinalIgnoreCase))
                    {
                        installedFolder = field.Value;
                        break;
                    }
                }

                string? found = TryResolveCommonFolder(common, installedFolder, hasGameData)
                                ?? TryResolveCommonFolder(common, defaultFolder, hasGameData);
                if (found != null) return found;
            }
        }
        return null;
    }

    private static string? TryResolveCommonFolder(string common, string? folderName, Func<string, bool> hasGameData)
    {
        if (!IsFolderName(folderName)) return null;
        string candidate = Path.Combine(common, folderName!);
        if (!Directory.Exists(candidate)) return null;
        try
        {
            return hasGameData(candidate) ? candidate : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static bool IsFolderName(string? name) => !string.IsNullOrWhiteSpace(name) &&
        name is not "." and not ".." && !name.Contains('/') && !name.Contains('\\') &&
        name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private static string? PreferredSteamRoot()
    {
        if (IsWindows)
        {
            string? pf86 = Environment.GetEnvironmentVariable("ProgramFiles(x86)");
            if (!string.IsNullOrWhiteSpace(pf86)) return Path.Combine(pf86, "Steam");
            string? pf = Environment.GetEnvironmentVariable("ProgramFiles");
            if (!string.IsNullOrWhiteSpace(pf)) return Path.Combine(pf, "Steam");
            return null;
        }
        if (IsMacOS)
        {
            string home = HomeDirectory();
            return home.Length == 0 ? null : Path.Combine(home, "Library", "Application Support", "Steam");
        }
        if (IsLinux)
        {
            string home = HomeDirectory();
            return home.Length == 0 ? null : Path.Combine(home, ".local", "share", "Steam");
        }
        return null;
    }

    private static IEnumerable<string> SteamRoots()
    {
        var roots = new List<string>();
        var seen = new HashSet<string>(PathComparer);
        if (IsWindows)
        {
            AddSteamRoot(roots, seen, ReadWindowsSteamRoot());
            AddSteamRoot(roots, seen, CombineUnder(Environment.GetEnvironmentVariable("ProgramFiles(x86)"), "Steam"));
            AddSteamRoot(roots, seen, CombineUnder(Environment.GetEnvironmentVariable("ProgramFiles"), "Steam"));
            AddSteamRoot(roots, seen, CombineUnder(Environment.GetEnvironmentVariable("ProgramW6432"), "Steam"));
            for (char drive = 'C'; drive <= 'Z'; drive++)
            {
                string driveRoot = drive + @":\";
                if (!Directory.Exists(driveRoot)) continue;
                AddSteamRoot(roots, seen, Path.Combine(driveRoot, "Program Files (x86)", "Steam"));
                AddSteamRoot(roots, seen, Path.Combine(driveRoot, "Program Files", "Steam"));
                AddSteamRoot(roots, seen, Path.Combine(driveRoot, "SteamLibrary"));
            }
        }
        else if (IsMacOS)
        {
            string home = HomeDirectory();
            if (home.Length > 0)
            {
                AddSteamRoot(roots, seen, Path.Combine(home, "Library", "Application Support", "Steam"));
                AddSteamRoot(roots, seen, Path.Combine(home, "SteamLibrary"));
            }
            foreach (string volume in EnumerateDirectoriesSafe("/Volumes"))
            {
                AddSteamRoot(roots, seen, Path.Combine(volume, "Program Files (x86)", "Steam"));
                AddSteamRoot(roots, seen, Path.Combine(volume, "SteamLibrary"));
            }
        }
        else if (IsLinux)
        {
            string home = HomeDirectory();
            if (home.Length > 0)
            {
                AddSteamRoot(roots, seen, Path.Combine(home, ".steam", "steam"));
                AddSteamRoot(roots, seen, Path.Combine(home, ".steam", "root"));
                AddSteamRoot(roots, seen, Path.Combine(home, ".local", "share", "Steam"));
                AddSteamRoot(roots, seen, Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam"));
                AddSteamRoot(roots, seen, Path.Combine(home, "SteamLibrary"));
            }
        }
        return roots;
    }

    private static string? ReadWindowsSteamRoot()
    {
        try
        {
            // Keep the custom-install registry fallback without a netstandard2.1
            // Microsoft.Win32.Registry dependency: Registry.GetValue is static and
            // can be invoked reflectively when the BCL exposes it on Windows.
            Type? registryType = Type.GetType("Microsoft.Win32.Registry, Microsoft.Win32.Registry")
                                 ?? Type.GetType("Microsoft.Win32.Registry, mscorlib");
            MethodInfo? getValue = registryType?.GetMethod("GetValue",
                BindingFlags.Public | BindingFlags.Static, null,
                new[] { typeof(string), typeof(string), typeof(object) }, null);
            if (getValue == null) return null;
            foreach (string keyPath in new[]
            {
                @"HKEY_CURRENT_USER\Software\Valve\Steam",
                @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam",
                @"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam",
            })
            {
                string valueName = keyPath.StartsWith("HKEY_LOCAL_MACHINE", StringComparison.OrdinalIgnoreCase)
                    ? "InstallPath" : "SteamPath";
                if (getValue.Invoke(null, new object?[] { keyPath, valueName, null }) is string steamPath &&
                    !string.IsNullOrWhiteSpace(steamPath) && Directory.Exists(steamPath))
                    return steamPath;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                                      System.Security.SecurityException or TargetInvocationException)
        {
        }
        return null;
    }

    private static string HomeDirectory()
    {
        string? home = Environment.GetEnvironmentVariable("HOME");
        if (string.IsNullOrEmpty(home)) home = Environment.GetEnvironmentVariable("USERPROFILE");
        if (string.IsNullOrEmpty(home))
        {
            try { home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); }
            catch (Exception error) when (error is ArgumentException or PlatformNotSupportedException) { }
        }
        return home ?? string.Empty;
    }

    private static string CombineUnder(string? root, string child) =>
        string.IsNullOrWhiteSpace(root) ? string.Empty : Path.Combine(root, child);

    private static void AddSteamRoot(List<string> roots, HashSet<string> seen, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        string trimmed = path.Trim();
        if (trimmed.Length > 1)
            trimmed = trimmed.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (trimmed.Length == 0 || !Path.IsPathRooted(trimmed)) return;
        if (!seen.Add(trimmed) || !Directory.Exists(trimmed)) return;
        roots.Add(trimmed);
    }

    private static IEnumerable<string> EnumerateDirectoriesSafe(string path)
    {
        try
        {
            if (Directory.Exists(path)) return Directory.GetDirectories(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
        return [];
    }

    private static IEnumerable<string> ReadLibraryFolders(string file)
    {
        foreach (VdfField field in ReadFields(file))
        {
            if (!field.Root.Equals("libraryfolders", StringComparison.OrdinalIgnoreCase)) continue;
            // Older libraries store "1" "<path>". Current ones use "1" { "path" "<path>" }.
            if ((field.Depth == 1 && int.TryParse(field.Key, out _)) ||
                (field.Depth == 2 && int.TryParse(field.Section, out _) &&
                 field.Key.Equals("path", StringComparison.OrdinalIgnoreCase)))
                yield return field.Value;
        }
    }

    private readonly struct VdfField
    {
        public readonly int Depth;
        public readonly string Root;
        public readonly string? Section;
        public readonly string Key;
        public readonly string Value;

        public VdfField(int depth, string root, string? section, string key, string value)
        {
            Depth = depth;
            Root = root;
            Section = section;
            Key = key;
            Value = value;
        }
    }

    private static IEnumerable<VdfField> ReadFields(string file)
    {
        string content;
        try { content = File.ReadAllText(file); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            yield break;
        }

        var scopes = new List<string>();
        string? key = null;
        foreach (Match match in VdfTokens.Matches(content))
        {
            string token = match.Value;
            if (token[0] == '/') continue;
            if (token[0] == '{')
            {
                if (key == null) yield break;
                scopes.Add(key);
                key = null;
            }
            else if (token[0] == '}')
            {
                if (scopes.Count == 0 || key != null) yield break;
                scopes.RemoveAt(scopes.Count - 1);
            }
            else
            {
                string value = token[1..^1].Replace("\\\\", "\\").Replace("\\\"", "\"");
                if (key == null) key = value;
                else
                {
                    if (scopes.Count > 0)
                        yield return new VdfField(scopes.Count, scopes[0], scopes.Count > 1 ? scopes[1] : null, key, value);
                    key = null;
                }
            }
        }
    }
}
