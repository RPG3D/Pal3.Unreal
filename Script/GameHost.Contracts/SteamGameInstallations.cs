using System.Security;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace GameHost.Contracts;

/// <summary>Discovers locally installed Steam game directories without starting Steam.</summary>
public static class SteamGameInstallations
{
    private static readonly Regex VdfTokens = new("\"(?:\\\\.|[^\"\\\\])*\"|//[^\\r\\n]*|[{}]");
    private static StringComparer PathComparer => OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static string? Find(string gameId, Func<string, bool> hasGameData) =>
        Find(gameId, SteamRoots(), hasGameData);

    public static string? Find(string gameId, IEnumerable<string> steamRoots, Func<string, bool> hasGameData)
    {
        (string appId, string defaultFolder) = gameId switch
        {
            "pal3" => ("1536070", "PAL3"),
            "pal3a" => ("1536080", "PAL3A"),
            "pal4" => ("681820", "Chinese Paladin 4"),
            "pal5" => ("681830", "Chinese Paladin 5"),
            "pal5q" => ("681840", "Chinese Paladin 5 Prequel"),
            _ => (string.Empty, string.Empty),
        };
        if (appId.Length == 0) return null;

        var checkedLibraries = new HashSet<string>(PathComparer);
        foreach (string root in steamRoots.Where(Directory.Exists).Distinct(PathComparer))
        {
            var libraries = new List<string> { root };
            libraries.AddRange(ReadLibraryFolders(Path.Combine(root, "steamapps", "libraryfolders.vdf")));
            foreach (string library in libraries)
            {
                if (!Path.IsPathFullyQualified(library) ||
                    !checkedLibraries.Add(Path.TrimEndingDirectorySeparator(library))) continue;

                string steamApps = Path.Combine(library, "steamapps");
                string common = Path.Combine(steamApps, "common");
                string? installedFolder = ReadFields(Path.Combine(steamApps, $"appmanifest_{appId}.acf"))
                    .FirstOrDefault(field => field.Depth == 1 && field.Root.Equals("AppState", StringComparison.OrdinalIgnoreCase) &&
                        field.Key.Equals("installdir", StringComparison.OrdinalIgnoreCase)).Value;
                if (IsFolderName(installedFolder))
                {
                    string candidate = Path.Combine(common, installedFolder!);
                    if (hasGameData(candidate)) return candidate;
                }

                string fallback = Path.Combine(common, defaultFolder);
                if (hasGameData(fallback)) return fallback;
            }
        }
        return null;
    }

    private static bool IsFolderName(string? name) => !string.IsNullOrWhiteSpace(name) &&
        name is not "." and not ".." && !name.Contains('/') && !name.Contains('\\') &&
        name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private static IEnumerable<string> SteamRoots()
    {
        if (OperatingSystem.IsWindows())
        {
            if (ReadWindowsSteamRoot() is { } registered) yield return registered;
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Steam");
            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType is DriveType.Fixed or DriveType.Removable)
                    yield return Path.Combine(drive.Name, "Program Files (x86)", "Steam");
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (home.Length > 0) yield return Path.Combine(home, "Library", "Application Support", "Steam");
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static string? ReadWindowsSteamRoot()
    {
        try
        {
            using RegistryKey? user = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (user?.GetValue("SteamPath") is string steamPath && Directory.Exists(steamPath)) return steamPath;
            using RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
            using RegistryKey? install = machine.OpenSubKey(@"Software\Valve\Steam");
            return install?.GetValue("InstallPath") as string;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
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

    private readonly record struct VdfField(int Depth, string Root, string? Section, string Key, string Value);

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
