namespace Pal4.Core.UI
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Xml.Linq;
    using Pal4.Core.Archive;

    /// <summary>
    /// Parses a CEGUI window layout (<c>layouts/*.xml</c>) together with its
    /// imageset atlases. Every rectangle is an absolute coordinate in the
    /// 800x600 design space, so callers only have to decide how to anchor and
    /// scale it for the real viewport.
    /// </summary>
    internal static class Pal4CeguiLayoutWalker
    {
        internal sealed record Result(
            IReadOnlyList<Pal4MenuImagePlacement> Images,
            IReadOnlyList<Pal4MenuButtonPlacement> Buttons,
            IReadOnlyDictionary<string, string> AtlasPaths);

        internal static Result Parse(Pal4CpkArchive archive, string layoutPath,
            double logicalWidth = 800, double logicalHeight = 600)
        {
            XDocument layout = LoadXml(archive, layoutPath);
            XElement rootWindow = layout.Root?.Element("Window")
                ?? throw new InvalidDataException($"{layoutPath} has no root Window.");

            Dictionary<string, Imageset> imagesets = ReadImagesets(archive);
            var images = new List<Pal4MenuImagePlacement>();
            var buttons = new List<Pal4MenuButtonPlacement>();
            Walk(rootWindow, 0, 0, logicalWidth, logicalHeight, imagesets, images, buttons);

            var atlasPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach ((string name, Imageset imageset) in imagesets)
            {
                atlasPaths[name] = imageset.AtlasPath;
            }

            return new Result(images, buttons, atlasPaths);
        }

        private static void Walk(XElement window, double parentX, double parentY, double parentWidth,
            double parentHeight, Dictionary<string, Imageset> imagesets,
            List<Pal4MenuImagePlacement> images, List<Pal4MenuButtonPlacement> buttons)
        {
            string name = (string?)window.Attribute("Name")
                ?? throw new InvalidDataException("Window without Name.");
            string type = (string?)window.Attribute("Type")
                ?? throw new InvalidDataException($"'{name}' has no Type.");
            string suffix = type[(type.LastIndexOf('/') + 1)..];
            (double x, double y, double width, double height) = ReadArea(window, name, parentWidth, parentHeight);
            double absoluteX = parentX + x;
            double absoluteY = parentY + y;

            if (suffix == "StaticImage")
            {
                if (ReadImageRef(window, "Image") is { } image)
                {
                    images.Add(new Pal4MenuImagePlacement(name, image.Set, image.Image, absoluteX, absoluteY,
                        width, height, image.AtlasX, image.AtlasY, image.AtlasWidth, image.AtlasHeight));
                }
            }
            else if (suffix == "Button" || suffix == "PushButton")
            {
                Pal4MenuImageRef? normal = ReadImageRef(window, "olNormalImage") ?? ReadImageRef(window, "Image");
                if (normal != null)
                {
                    Pal4MenuImageRef? hover = ReadImageRef(window, "olHighlightImage");
                    Pal4MenuImageRef? pressed = ReadImageRef(window, "olPushedImage");
                    // The disabled slice is only used by the world map. Other
                    // original windows (title/load) may reference a disabled
                    // image that the atlas does not need; do not fail their
                    // layout just because the slice is absent.
                    Pal4MenuImageRef? disabled = ReadImageRef(window, "olDisabledImage", required: false);
                    buttons.Add(new Pal4MenuButtonPlacement(name, absoluteX, absoluteY, width, height,
                        normal, hover, pressed, ReadProperty(window, "Text"), disabled));
                }
            }

            foreach (XElement child in window.Elements("Window"))
            {
                Walk(child, absoluteX, absoluteY, width, height, imagesets, images, buttons);
            }

            Pal4MenuImageRef? ReadImageRef(XElement element, string property, bool required = true)
            {
                string? value = ReadProperty(element, property);
                if (value == null) return null;
                (string Set, string Image)? parsed = ParseImageRef(value);
                if (parsed == null)
                {
                    if (!required) return null;
                    throw new InvalidDataException($"'{name}' has an invalid {property}: '{value}'.");
                }

                if (!imagesets.TryGetValue(parsed.Value.Set, out Imageset? imageset) ||
                    !imageset.Images.TryGetValue(parsed.Value.Image, out (int X, int Y, int Width, int Height) rect))
                {
                    if (!required) return null;
                    throw new InvalidDataException(
                        $"The layout references missing image '{parsed.Value.Set}/{parsed.Value.Image}'.");
                }

                return new Pal4MenuImageRef(parsed.Value.Set, parsed.Value.Image,
                    rect.X, rect.Y, rect.Width, rect.Height);
            }
        }

        private static (double X, double Y, double Width, double Height) ReadArea(
            XElement window, string name, double parentWidth, double parentHeight)
        {
            string? area = ReadProperty(window, "UnifiedAreaRect")
                ?? throw new InvalidDataException($"'{name}' has no UnifiedAreaRect.");
            double[] v = ParseNumbers(area, 8, name);
            double left = v[0] * parentWidth + v[1];
            double top = v[2] * parentHeight + v[3];
            double right = v[4] * parentWidth + v[5];
            double bottom = v[6] * parentHeight + v[7];
            if (!double.IsFinite(left) || !double.IsFinite(top) || right < left || bottom < top)
            {
                throw new InvalidDataException($"Invalid area in '{name}'.");
            }

            return (left, top, right - left, bottom - top);
        }

        private static (string Set, string Image)? ParseImageRef(string value)
        {
            string set = string.Empty;
            string image = string.Empty;
            foreach (string part in value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (part.StartsWith("set:", StringComparison.Ordinal)) set = part[4..];
                else if (part.StartsWith("image:", StringComparison.Ordinal)) image = part[6..];
            }

            return set.Length > 0 && image.Length > 0 ? (set, image) : null;
        }

        private static string? ReadProperty(XElement window, string name) =>
            (string?)window.Elements("Property")
                .FirstOrDefault(property => (string?)property.Attribute("Name") == name)?
                .Attribute("Value");

        private static double[] ParseNumbers(string text, int count, string context)
        {
            string[] parts = text.Split(['{', '}', ',', ' ', '\t', '\r', '\n'],
                StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != count)
            {
                throw new InvalidDataException($"Invalid dimensions in '{context}'.");
            }

            var values = new double[count];
            for (int i = 0; i < count; i++)
            {
                if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]) ||
                    !double.IsFinite(values[i]))
                {
                    throw new InvalidDataException($"Invalid dimensions in '{context}'.");
                }
            }

            return values;
        }

        private static XDocument LoadXml(Pal4CpkArchive archive, string path)
        {
            Pal4CpkEntry? entry = archive.FindByPath(path);
            if (entry is not { IsFile: true, IsDeleted: false })
            {
                throw new InvalidDataException($"'{path}' is missing from the UI archive.");
            }

            using var stream = new MemoryStream(archive.ReadAllBytes(entry));
            return XDocument.Load(stream);
        }

        private static Dictionary<string, Imageset> ReadImagesets(Pal4CpkArchive archive)
        {
            var result = new Dictionary<string, Imageset>(StringComparer.OrdinalIgnoreCase);
            foreach (Pal4CpkEntry entry in archive.Entries)
            {
                if (!entry.IsFile || entry.IsDeleted) continue;
                if (!entry.FullPath.StartsWith("imagesets/", StringComparison.OrdinalIgnoreCase) ||
                    !entry.FullPath.EndsWith(".imageset", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                XDocument document;
                using (var stream = new MemoryStream(archive.ReadAllBytes(entry)))
                {
                    document = XDocument.Load(stream);
                }

                XElement? imageset = document.Root;
                if (imageset?.Name != "Imageset" || (string?)imageset.Attribute("Name") is not { } name) continue;
                string imagefile = ((string?)imageset.Attribute("Imagefile") ?? string.Empty)
                    .Replace('\\', '/');
                int marker = imagefile.IndexOf("ui/", StringComparison.OrdinalIgnoreCase);
                string atlasPath = marker >= 0 ? imagefile[(marker + 3)..] : imagefile;
                var images = new Dictionary<string, (int X, int Y, int Width, int Height)>(
                    StringComparer.OrdinalIgnoreCase);
                foreach (XElement image in imageset.Elements("Image"))
                {
                    if ((string?)image.Attribute("Name") is not { } imageName) continue;
                    images[imageName] = (
                        ReadInt(image, "XPos"), ReadInt(image, "YPos"),
                        ReadInt(image, "Width"), ReadInt(image, "Height"));
                }

                result[name] = new Imageset(atlasPath, images);
            }

            return result;
        }

        private static int ReadInt(XElement element, string name) =>
            double.TryParse((string?)element.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture,
                out double value)
                ? (int)Math.Round(value)
                : throw new InvalidDataException($"Invalid '{name}' on an imageset image.");

        private sealed record Imageset(string AtlasPath,
            Dictionary<string, (int X, int Y, int Width, int Height)> Images);
    }
}
