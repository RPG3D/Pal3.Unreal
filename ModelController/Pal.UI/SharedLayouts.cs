namespace Pal.UI;

/// <summary>Public access to SharpDemo's internal CEGUI/save-menu layout builders.</summary>
public static class SharedLayouts
{
    /// <summary>The embedded, canonical copy is identical in every runtime.</summary>
    public static string Read(string file) => Read("Shared", file);

    public static string Read(string group, string file)
    {
        using var stream = typeof(SharedLayouts).Assembly.GetManifestResourceStream($"Pal.UiLayouts.{group}.{file}")
            ?? throw new InvalidDataException($"Missing shared layout {file}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static string TranslateCegui(string xml, string themeJson, double width, double height) =>
        ManagedSharpDemo.CeguiLayoutTranslator.Translate(xml, themeJson, width, height);

    public static string BuildSaveMenu(double width, double height, int manualSlots) =>
        ManagedSharpDemo.SaveMenuLayout.Build(width, height, manualSlots);

    public static string FitPause(string json, double width, double height) =>
        PresentationLayout.FitPause(json, width, height);
}
