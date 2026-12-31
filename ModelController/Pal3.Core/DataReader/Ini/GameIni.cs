using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Pal3.Core.DataReader.Ini;

// PAL3's four INI formats are ordered sections with unquoted key=value pairs.
// Keep semicolons in filenames; only numeric fields have trailing comments.
internal sealed class GameIni(string name)
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    public string Name { get; } = name;
    public string? Optional(string key) => _values.GetValueOrDefault(key);
    public string this[string key] => Optional(key) ?? throw new InvalidDataException($"Missing [{Name}] {key}");

    public float Number(string key) => float.Parse(NumericText(key), NumberStyles.Float, CultureInfo.InvariantCulture);
    public int Integer(string key) => int.Parse(NumericText(key), NumberStyles.Integer, CultureInfo.InvariantCulture);

    private ReadOnlySpan<char> NumericText(string key)
    {
        var value = this[key];
        int comment = value.IndexOf(';');
        return value.AsSpan(0, comment < 0 ? value.Length : comment).Trim();
    }

    public static IEnumerable<GameIni> Read(byte[] data, int codepage)
    {
        using var reader = new StreamReader(new MemoryStream(data, writable: false), Pal.Compat.TextEncodingCompat.GetEncoding(codepage));
        GameIni? section = null;
        while (reader.ReadLine() is { } raw)
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] is ';' or '#') continue;
            int end = line[0] == '[' ? line.IndexOf(']') : -1;
            if (end > 1)
            {
                if (section != null) yield return section;
                section = new GameIni(line[1..end].Trim());
                continue;
            }
            int equals = line.IndexOf('=');
            if (section != null && equals > 0)
                section._values[line[..equals].TrimEnd()] = line[(equals + 1)..].TrimStart();
        }
        if (section != null) yield return section;
    }
}
