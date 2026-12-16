using System.Xml;
using System.Xml.Linq;
using Pal4.Core.Archive;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.Log;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.UMG;

namespace ManagedSharpDemo;

internal sealed class Pal4DialogPortraits : IDisposable
{
    private readonly string _layoutPath;
    private readonly Pal4CpkArchive _archive;
    private readonly Dictionary<string, Portrait> _portraits = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, UTexture2D> _atlases = new(StringComparer.OrdinalIgnoreCase);
    private URuntimeJsonWidget? _widget;

    public Pal4DialogPortraits(string path, string layoutPath)
    {
        _layoutPath = layoutPath;
        _archive = Pal4CpkArchive.Open(path);
        try
        {
            foreach (Pal4CpkEntry entry in _archive.Entries)
            {
                if (!entry.IsFile || !entry.FullPath.StartsWith("portrait/", StringComparison.OrdinalIgnoreCase) ||
                    !entry.FullPath.EndsWith(".imageset", StringComparison.OrdinalIgnoreCase)) continue;

                using var stream = new MemoryStream(_archive.ReadAllBytes(entry), writable: false);
                using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
                XElement? sheet = XDocument.Load(reader).Root;
                string? imageFile = (string?)sheet?.Attribute("Imagefile");
                if (sheet?.Name != "Imageset" || string.IsNullOrEmpty(imageFile)) continue;
                string atlas = "imagesets/" + Path.GetFileName(imageFile.Replace('\\', '/'));
                foreach (XElement image in sheet.Elements("Image"))
                {
                    string? name = (string?)image.Attribute("Name");
                    int x = (int?)image.Attribute("XPos") ?? -1;
                    int y = (int?)image.Attribute("YPos") ?? -1;
                    int width = (int?)image.Attribute("Width") ?? 0;
                    int height = (int?)image.Attribute("Height") ?? 0;
                    if (!string.IsNullOrEmpty(name) && x >= 0 && y >= 0 && width > 0 && height > 0)
                    {
                        _portraits[name] = new Portrait(atlas, x, y, width, height);
                    }
                }
            }
        }
        catch
        {
            _archive.Dispose();
            throw;
        }
    }

    public bool Show(string? name, bool left)
    {
        if (_widget != null) ClearSlots(_widget);
        if (name == null || !_portraits.TryGetValue(name, out Portrait portrait)) return false;

        try
        {
            if (!_atlases.TryGetValue(portrait.Atlas, out UTexture2D? texture) || !texture.IsValid())
            {
                if (_archive.FindByPath(portrait.Atlas) is not { } entry) return false;
                texture = RenderingLibrary.ImportBufferAsTexture2D(_archive.ReadAllBytes(entry));
                if (texture == null) return false;
                _atlases[portrait.Atlas] = texture;
            }

            float width = texture.SizeX;
            float height = texture.SizeY;
            if (portrait.X + (long)portrait.Width > width || portrait.Y + (long)portrait.Height > height) return false;
            if (_widget == null)
            {
                _widget = URuntimeJsonWidgetLibrary.CreateJsonWidgetFromFile(_layoutPath, 81, false);
                if (_widget == null) return false;
                _widget.Visibility = ESlateVisibility.HitTestInvisible;
                ClearSlots(_widget);
            }

            string id = left ? "portrait_left" : "portrait_right";
            return _widget.SetElementImage(id, texture, portrait.X / width, portrait.Y / height,
                    (portrait.X + portrait.Width) / width, (portrait.Y + portrait.Height) / height) &&
                _widget.SetElementVisible(id, true);
        }
        catch (Exception error) when (error is IOException or InvalidDataException)
        {
            UnrealLogger.LogWarning("Pal4", $"[pal4] cannot load portrait '{name}': {error.Message}");
            return false;
        }
    }

    public void SetDialogueVisible(bool visible)
    {
        if (_widget != null)
        {
            _widget.Visibility = visible ? ESlateVisibility.HitTestInvisible : ESlateVisibility.Collapsed;
        }
    }

    private static void ClearSlots(URuntimeJsonWidget widget)
    {
        widget.SetElementVisible("portrait_left", false);
        widget.SetElementVisible("portrait_right", false);
        widget.SetElementImage("portrait_left", null!);
        widget.SetElementImage("portrait_right", null!);
    }

    public void Dispose()
    {
        if (_widget != null) URuntimeJsonWidgetLibrary.RemoveJsonWidget(_widget);
        _widget = null;
        _archive.Dispose();
    }

    private readonly record struct Portrait(string Atlas, int X, int Y, int Width, int Height);
}
