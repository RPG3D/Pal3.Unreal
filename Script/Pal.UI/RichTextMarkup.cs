using System.Text;

namespace Pal.UI;

/// <summary>Write escaped, line-balanced runs for the JSON UMG colour decorator.</summary>
public static class RichTextMarkup
{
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
