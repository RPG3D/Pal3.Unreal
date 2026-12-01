using System.Text;

namespace GameHost.Contracts;

/// <summary>
/// Per-game original-data directories persisted in
/// <c>Saved/GameHost/GamePaths.ini</c>. Section names are catalog game ids
/// (pal3/pal3a/pal4) and each section stores a single <c>DataPath</c> key.
/// Environment variables stay supported and take precedence at the call site;
/// this store is the fallback that survives editor restarts.
/// </summary>
public sealed class GameDataPaths
{
    private const string DataPathKey = "DataPath";

    private readonly string _iniPath;
    private readonly List<string> _sectionOrder = [];
    private readonly Dictionary<string, Dictionary<string, string>> _sections =
        new(StringComparer.OrdinalIgnoreCase);

    public GameDataPaths(string iniPath)
    {
        _iniPath = iniPath;
        try
        {
            Load();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A missing or unreadable ini simply means "nothing saved yet".
        }
    }

    public string IniPath => _iniPath;

    public string? Get(string gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId)) return null;
        if (!_sections.TryGetValue(gameId, out Dictionary<string, string>? values)) return null;
        return values.TryGetValue(DataPathKey, out string? path) && !string.IsNullOrWhiteSpace(path)
            ? path
            : null;
    }

    /// <summary>Stores the directory and rewrites the ini when the value changed.</summary>
    public bool Set(string gameId, string dataDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameId) || string.IsNullOrWhiteSpace(dataDirectory)) return false;
        string path = dataDirectory.Trim();
        if (string.Equals(Get(gameId), path, StringComparison.Ordinal)) return false;

        if (!_sections.TryGetValue(gameId, out Dictionary<string, string>? values))
        {
            values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            _sections.Add(gameId, values);
            _sectionOrder.Add(gameId);
        }

        values[DataPathKey] = path;
        return Save();
    }

    private void Load()
    {
        if (!File.Exists(_iniPath)) return;

        string? section = null;
        foreach (string raw in File.ReadAllLines(_iniPath))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == ';' || line[0] == '#') continue;

            if (line[0] == '[')
            {
                int end = line.IndexOf(']');
                if (end <= 1)
                {
                    section = null;
                    continue;
                }

                section = line[1..end].Trim();
                if (section.Length == 0)
                {
                    section = null;
                    continue;
                }

                if (!_sections.ContainsKey(section))
                {
                    _sections.Add(section, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
                    _sectionOrder.Add(section);
                }

                continue;
            }

            if (section == null) continue;
            int equals = line.IndexOf('=');
            if (equals <= 0) continue;

            string key = line[..equals].Trim();
            if (key.Length > 0) _sections[section][key] = line[(equals + 1)..].Trim();
        }
    }

    private bool Save()
    {
        try
        {
            string? directory = Path.GetDirectoryName(_iniPath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            StringBuilder builder = new StringBuilder();
            foreach (string section in _sectionOrder)
            {
                builder.Append('[').Append(section).Append(']').Append('\n');
                foreach ((string key, string value) in _sections[section])
                {
                    builder.Append(key).Append('=').Append(value).Append('\n');
                }

                builder.Append('\n');
            }

            File.WriteAllText(_iniPath, builder.ToString());
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // A read-only Saved directory must not take the game down; the
            // caller keeps using the value it just resolved.
            return false;
        }
    }
}
