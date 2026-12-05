namespace Pal4.Core.UI
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;

    /// <summary>One run of PAL4 dialog text with its resolved colour.</summary>
    public readonly record struct Pal4DialogRun(string Text, byte R, byte G, byte B, byte A, bool IsDefaultColor);

    /// <summary>
    /// Parses the CEGUI-style markup embedded in PAL4 dialog strings and
    /// rewrites it as markup understood by <c>URichTextBlock</c>.
    ///
    /// PAL4 syntax (see OpenPAL3 <c>ui/dialog_markup.rs</c>):
    /// <c>&lt;colour red=R green=G blue=B alpha=A&gt;…&lt;/colour&gt;</c>,
    /// <c>&lt;dc0&gt;…&lt;/dc0&gt;</c> (widget default colour) and
    /// <c>&lt;br/&gt;</c> (line break). Tag names are case-insensitive and
    /// attribute values may be quoted or bare.
    ///
    /// UE's parser only understands quoted attributes, the generic closing
    /// tag <c>&lt;/&gt;</c> and does not support nested decorated runs, so the
    /// colour stack is resolved here and each line is emitted with balanced
    /// tags. Runs in the default colour stay plain text and inherit the
    /// widget's default style.
    /// </summary>
    public static class Pal4DialogMarkup
    {
        private readonly record struct RunColor(byte R, byte G, byte B, byte A, bool IsDefault);

        private static readonly RunColor DefaultColor = new RunColor(0, 0, 0, 255, true);

        /// <summary>Converts a PAL4 dialog string into URichTextBlock markup.</summary>
        public static string ToUnrealMarkup(string? text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            List<Pal4DialogRun> runs = Parse(normalized);

            var output = new StringBuilder(normalized.Length + 32);
            foreach (Pal4DialogRun run in runs)
            {
                string[] lines = run.Text.Split('\n');
                for (int line = 0; line < lines.Length; line++)
                {
                    if (line > 0)
                    {
                        output.Append('\n');
                    }

                    if (lines[line].Length == 0)
                    {
                        continue;
                    }

                    if (run.IsDefaultColor)
                    {
                        AppendEscaped(output, lines[line]);
                        continue;
                    }

                    output.Append("<colour red=\"")
                        .Append(run.R)
                        .Append("\" green=\"")
                        .Append(run.G)
                        .Append("\" blue=\"")
                        .Append(run.B)
                        .Append("\" alpha=\"")
                        .Append(run.A)
                        .Append("\">");
                    AppendEscaped(output, lines[line]);
                    output.Append("</>");
                }
            }

            return output.ToString();
        }

        /// <summary>Resolves PAL4 markup into colourized text runs.</summary>
        public static List<Pal4DialogRun> Parse(string? text)
        {
            var runs = new List<Pal4DialogRun>();
            if (string.IsNullOrEmpty(text))
            {
                return runs;
            }

            string source = text.Replace("\r\n", "\n").Replace('\r', '\n');
            var stack = new Stack<RunColor>();
            stack.Push(DefaultColor);
            var buffer = new StringBuilder();
            int index = 0;

            while (index < source.Length)
            {
                if (source[index] != '<')
                {
                    buffer.Append(source[index]);
                    index++;
                    continue;
                }

                int end = source.IndexOf('>', index + 1);
                if (end < 0)
                {
                    buffer.Append(source[index]);
                    index++;
                    continue;
                }

                string raw = source.Substring(index + 1, end - index - 1);
                index = end + 1;

                if (!TryReadTag(raw, out string name, out string rest, out bool closing))
                {
                    buffer.Append('<').Append(raw).Append('>');
                    continue;
                }

                if (closing)
                {
                    if (name.Equals("br", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (IsColourTag(name) || IsDcTag(name))
                    {
                        Flush(runs, buffer, stack.Peek());
                        if (stack.Count > 1)
                        {
                            stack.Pop();
                        }
                        continue;
                    }

                    buffer.Append('<').Append(raw).Append('>');
                    continue;
                }

                if (name.Equals("br", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("br/", StringComparison.OrdinalIgnoreCase))
                {
                    buffer.Append('\n');
                    continue;
                }

                if (IsColourTag(name))
                {
                    Flush(runs, buffer, stack.Peek());
                    stack.Push(ParseColour(rest));
                    continue;
                }

                if (IsDcTag(name))
                {
                    Flush(runs, buffer, stack.Peek());
                    stack.Push(ParseDc(name));
                    continue;
                }

                // Unknown tags stay visible, matching the original client.
                buffer.Append('<').Append(raw).Append('>');
            }

            Flush(runs, buffer, stack.Peek());
            return runs;
        }

        private static bool TryReadTag(string raw, out string name, out string rest, out bool closing)
        {
            string trimmed = raw.Trim();
            name = string.Empty;
            rest = string.Empty;
            closing = false;

            if (trimmed.Length == 0)
            {
                return false;
            }

            if (trimmed[0] == '/')
            {
                closing = true;
                trimmed = trimmed.Substring(1).Trim();
                if (trimmed.Length == 0)
                {
                    return false;
                }
            }

            int split = 0;
            while (split < trimmed.Length && !char.IsWhiteSpace(trimmed[split]))
            {
                split++;
            }

            name = trimmed.Substring(0, split);
            rest = split < trimmed.Length ? trimmed.Substring(split) : string.Empty;
            return name.Length > 0;
        }

        private static bool IsColourTag(string name)
        {
            return name.Equals("colour", StringComparison.OrdinalIgnoreCase) ||
                   name.Equals("color", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsDcTag(string name)
        {
            return name.Length == 3 &&
                   (name[0] == 'd' || name[0] == 'D') &&
                   (name[1] == 'c' || name[1] == 'C') &&
                   name[2] >= '0' && name[2] <= '3';
        }

        private static RunColor ParseColour(string attributes)
        {
            int r = 0;
            int g = 0;
            int b = 0;
            int a = 255;

            foreach (string token in attributes.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                int equals = token.IndexOf('=');
                if (equals <= 0 || equals + 1 >= token.Length)
                {
                    continue;
                }

                string key = token.Substring(0, equals).Trim().ToLowerInvariant();
                string value = token.Substring(equals + 1).Trim().Trim('"', '\'');
                if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
                {
                    number = 0;
                }

                number = Math.Clamp(number, 0, 255);
                switch (key)
                {
                    case "red":
                    case "r":
                        r = number;
                        break;
                    case "green":
                    case "g":
                        g = number;
                        break;
                    case "blue":
                    case "b":
                        b = number;
                        break;
                    case "alpha":
                    case "a":
                        a = number;
                        break;
                }
            }

            return new RunColor((byte)r, (byte)g, (byte)b, (byte)a, false);
        }

        private static RunColor ParseDc(string name)
        {
            switch (name[2])
            {
                case '1':
                    return new RunColor(255, 0, 0, 255, false);
                case '2':
                    return new RunColor(0, 255, 0, 255, false);
                case '3':
                    return new RunColor(0, 0, 255, 255, false);
                default:
                    return DefaultColor;
            }
        }

        private static void Flush(List<Pal4DialogRun> runs, StringBuilder buffer, RunColor color)
        {
            if (buffer.Length == 0)
            {
                return;
            }

            string text = buffer.ToString();
            buffer.Clear();

            if (runs.Count > 0)
            {
                Pal4DialogRun last = runs[runs.Count - 1];
                if (last.IsDefaultColor == color.IsDefault &&
                    last.R == color.R && last.G == color.G &&
                    last.B == color.B && last.A == color.A)
                {
                    runs[runs.Count - 1] = last with { Text = last.Text + text };
                    return;
                }
            }

            runs.Add(new Pal4DialogRun(text, color.R, color.G, color.B, color.A, color.IsDefault));
        }

        private static void AppendEscaped(StringBuilder output, string text)
        {
            foreach (char character in text)
            {
                switch (character)
                {
                    case '&':
                        output.Append("&amp;");
                        break;
                    case '<':
                        output.Append("&lt;");
                        break;
                    case '>':
                        output.Append("&gt;");
                        break;
                    default:
                        output.Append(character);
                        break;
                }
            }
        }
    }
}
