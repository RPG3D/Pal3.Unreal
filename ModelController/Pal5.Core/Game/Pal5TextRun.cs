using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Pal5.Core.Game;

/// <summary>One span of retail text. A null colour restores the widget's default.</summary>
public readonly record struct Pal5TextRun(string Text, int? Rgb)
{
    public static IReadOnlyList<Pal5TextRun> Parse(string text)
    {
        var runs = new List<Pal5TextRun>();
        var buffer = new StringBuilder(text.Length);
        int? color = null;
        void Flush()
        {
            if (buffer.Length == 0) return;
            runs.Add(new(buffer.ToString(), color));
            buffer.Clear();
        }

        for (int i = 0; i < text.Length; ++i)
        {
            if (text[i] is '\\' or '\u0001')
            {
                // Strings from XML contain literal escapes, Lua may already have decoded them.
                var rest = text.AsSpan(i);
                int prefix = rest.StartsWith(@"\1\2") ? 4 : rest.StartsWith("\u0001\u0002") ? 2 : 0;
                int end = prefix != 0 ? rest[prefix..].IndexOf('|') : -1;
                if (end >= 0)
                {
                    var command = rest.Slice(prefix, end);
                    if (command.Length == 7 && command[0] is 'c' or 'C') command = command[1..];
                    Flush();
                    color = command.Length == 6 && int.TryParse(command, NumberStyles.AllowHexSpecifier,
                        CultureInfo.InvariantCulture, out int rgb) ? rgb : null;
                    i += prefix + end;
                    continue;
                }
                if (rest.StartsWith(@"\n"))
                {
                    buffer.Append('\n');
                    i++;
                    continue;
                }
            }
            buffer.Append(text[i]);
        }
        Flush();
        return runs;
    }
}
