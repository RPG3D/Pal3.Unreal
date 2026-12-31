using System.IO;
using Pal4.Core.Formats;

namespace Pal5.Core.Formats;

public static class Pal5MaterialPart
{
    // The prt string carries a bracketed flag set followed by the part name.
    public static string Name(byte[] data, DffMaterial material)
    {
        string label = Label(data, material);
        int end = label.IndexOf(']');
        if (end > 0) return label[(end + 1)..];
        return string.Empty;
    }

    public static string Flags(byte[] data, DffMaterial material)
    {
        string label = Label(data, material);
        if (!label.StartsWith('[')) return string.Empty;
        int end = label.IndexOf(']');
        return end > 1 ? label[1..end] : string.Empty;
    }

    private static string Label(byte[] data, DffMaterial material)
    {
        try
        {
            foreach (var field in RwbsMaterials.ReadUserDataArrays(data, material.Extensions))
            {
                if (field.Name != "prt" || field.Strings.Count == 0) continue;
                return field.Strings[0];
            }
        }
        catch (InvalidDataException) { /* Optional metadata. */ }
        return string.Empty;
    }
}
