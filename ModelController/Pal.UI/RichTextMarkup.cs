using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Pal.UI;

/// <summary>Write escaped, line-balanced runs for the JSON UMG colour decorator.</summary>
public static class RichTextMarkup
{
    // Keep nested colours balanced across line breaks. Only recognised
    // tags become markup; all literal text goes through the same escaping.
    public static string FromColorTags(string text)
    {
        var output = new StringBuilder(text.Length);
        var colors = new Stack<(int? Rgb, byte Alpha)>();
        (int? Rgb, byte Alpha) current = (null, 255);
        int start = 0;
        foreach (Match tag in Regex.Matches(text, @"<color=#([a-f0-9]{6})([a-f0-9]{2})?>|</color>",
                     RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            if (!tag.Groups[1].Success && colors.Count == 0) continue;
            Append(output, text[start..tag.Index], current.Rgb, current.Alpha);
            if (tag.Groups[1].Success)
            {
                colors.Push(current);
                current = (int.Parse(tag.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                    tag.Groups[2].Success ? byte.Parse(tag.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture) : (byte)255);
            }
            else current = colors.Pop();
            start = tag.Index + tag.Length;
        }
        Append(output, text[start..], current.Rgb, current.Alpha);
        return output.ToString();
    }

    public static void Append(StringBuilder output, string text, int? rgb, byte alpha = 255)
    {
        bool newLine = true;
        foreach (char ch in text)
        {
            if (ch == '\n')
            {
                if (!newLine && rgb.HasValue) output.Append("</>");
                output.Append('\n');
                newLine = true;
                continue;
            }
            if (newLine && rgb is int color)
                output.Append("<colour red=\"").Append((color >> 16) & 255)
                    .Append("\" green=\"").Append((color >> 8) & 255)
                    .Append("\" blue=\"").Append(color & 255)
                    .Append("\" alpha=\"").Append(alpha).Append("\">");
            newLine = false;
            switch (ch)
            {
                case '&': output.Append("&amp;"); break;
                case '<': output.Append("&lt;"); break;
                case '>': output.Append("&gt;"); break;
                default: output.Append(ch); break;
            }
        }
        if (!newLine && rgb.HasValue) output.Append("</>");
    }
}
