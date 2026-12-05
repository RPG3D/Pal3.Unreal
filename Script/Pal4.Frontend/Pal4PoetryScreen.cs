using Pal4.Core.Archive;
using Pal4.Core.UI;
using UnrealSharp;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.SharpDemo;

namespace ManagedSharpDemo;

/// <summary>
/// Displays one of the original PAL4 poetry windows (per-character <c>zi0</c>
/// images) with a fade, driven by <c>giShowPoetry(id, show)</c>.
/// </summary>
internal sealed class Pal4PoetryScreen : IDisposable
{
    private readonly Pal4CpkArchive _archive;
    private readonly Dictionary<string, UTexture2D?> _atlases = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<UTexture2D> _owned = new();

    private Pal4PoetryScreen(Pal4CpkArchive archive, URuntimeJsonWidget widget, int poetryId)
    {
        _archive = archive;
        Widget = widget;
        PoetryId = poetryId;
    }

    public URuntimeJsonWidget Widget { get; }
    public int PoetryId { get; }

    public static Pal4PoetryScreen? TryCreate(string? dataRoot, int poetryId,
        double viewportWidth, double viewportHeight)
    {
        if (string.IsNullOrWhiteSpace(dataRoot)) return null;
        string uiPath = Path.Combine(dataRoot, "ui.cpk");
        if (!File.Exists(uiPath)) return null;

        Pal4CpkArchive? archive = null;
        URuntimeJsonWidget? widget = null;
        try
        {
            archive = Pal4CpkArchive.Open(uiPath);
            Pal4PoetryLayout? layout = Pal4PoetryLayout.Build(archive, poetryId,
                viewportWidth, viewportHeight);
            if (layout == null)
            {
                archive.Dispose();
                return null;
            }

            widget = URuntimeJsonWidgetLibrary.CreatePassiveJsonWidget(layout.Json, 90);
            if (widget == null)
            {
                archive.Dispose();
                return null;
            }

            var screen = new Pal4PoetryScreen(archive, widget, poetryId);
            screen.ApplyImages(layout);
            screen.SetOpacity(0f);
            return screen;
        }
        catch (Exception error)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning(
                "Pal4", "[pal4] poetry window unavailable: " + error.Message);
            if (widget is { } created && created.IsValid())
            {
                URuntimeJsonWidgetLibrary.RemoveJsonWidget(created);
            }
            archive?.Dispose();
            return null;
        }
    }

    public void SetOpacity(float opacity)
    {
        Widget.SetElementRenderOpacity("poetry_root", Math.Clamp(opacity, 0f, 1f));
    }

    private void ApplyImages(Pal4PoetryLayout layout)
    {
        foreach (Pal4MenuImagePlacement image in layout.Images)
        {
            if (!TryGetAtlas(layout, image.Set, out UTexture2D? texture) || texture == null) continue;
            float u0 = image.AtlasX / (float)texture.SizeX;
            float v0 = image.AtlasY / (float)texture.SizeY;
            float u1 = (image.AtlasX + image.AtlasWidth) / (float)texture.SizeX;
            float v1 = (image.AtlasY + image.AtlasHeight) / (float)texture.SizeY;
            Widget.SetElementImage(image.ElementId, texture, u0, v0, u1, v1);
        }
    }

    private bool TryGetAtlas(Pal4PoetryLayout layout, string set, out UTexture2D? texture)
    {
        if (_atlases.TryGetValue(set, out texture)) return texture != null;
        if (!layout.AtlasPaths.TryGetValue(set, out string? entryPath)) return false;

        Pal4CpkEntry? entry = _archive.FindByPath(entryPath) ?? _archive.Find(Path.GetFileName(entryPath));
        if (entry == null) return false;

        texture = RenderingLibrary.ImportBufferAsTexture2D(_archive.ReadAllBytes(entry));
        _atlases[set] = texture;
        if (texture != null) _owned.Add(texture);
        return texture != null;
    }

    public void Dispose()
    {
        if (Widget.IsValid())
        {
            URuntimeJsonWidgetLibrary.RemoveJsonWidget(Widget);
        }

        _owned.Clear();
        _atlases.Clear();
        _archive.Dispose();
    }
}
