namespace Pal4.Core.UI
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Text.Json.Nodes;
    using System.Xml.Linq;
    using Pal4.Core.Archive;

    /// <summary>One image rectangle inside an imageset atlas.</summary>
    public sealed record Pal4MenuImageRef(string Set, string Image,
        int AtlasX, int AtlasY, int AtlasWidth, int AtlasHeight);

    /// <summary>One atlas image drawn by the original start menu.</summary>
    public sealed record Pal4MenuImagePlacement(
        string ElementId, string Set, string Image,
        double X, double Y, double Width, double Height,
        int AtlasX, int AtlasY, int AtlasWidth, int AtlasHeight);

    /// <summary>An original MainWindow.xml button with its three state images.</summary>
    public sealed record Pal4MenuButtonPlacement(
        string Id, double X, double Y, double Width, double Height,
        Pal4MenuImageRef Normal, Pal4MenuImageRef? Hover, Pal4MenuImageRef? Pressed);

    /// <summary>The extra story-point button in the original 800x600 layout space.</summary>
    public sealed record Pal4MenuStoryButtonPlacement(
        string Id, double X, double Y, double Width, double Height);

    /// <summary>
    /// Builds the original PAL4 start menu (<c>layouts/MainWindow.xml</c>) as
    /// runtime JSON-UMG. A uniform scale keeps buttons, the logo and the
    /// corner art undistorted while they anchor to their screen edges; only
    /// the four border strips stretch along their long axis so the frame
    /// reaches all four edges. The frontend uploads each imageset atlas,
    /// applies the static images and assigns the normal/hover/pressed slices
    /// to each button.
    /// </summary>
    public sealed class Pal4StartMenuLayout
    {
        private const double LogicalWidth = 800;
        private const double LogicalHeight = 600;
        private const string StoryButtonId = "title_story";
        private const double StoryButtonGap = 8;

        private Pal4StartMenuLayout(string json, IReadOnlyList<Pal4MenuImagePlacement> images,
            IReadOnlyList<Pal4MenuButtonPlacement> buttons, IReadOnlyDictionary<string, string> atlasPaths,
            Pal4MenuStoryButtonPlacement storyButton, double scale)
        {
            Json = json;
            Images = images;
            Buttons = buttons;
            AtlasPaths = atlasPaths;
            StoryButton = storyButton;
            Scale = scale;
        }

        public string Json { get; }
        public IReadOnlyList<Pal4MenuImagePlacement> Images { get; }
        public IReadOnlyList<Pal4MenuButtonPlacement> Buttons { get; }

        /// <summary>Imageset name to CPK entry path of its atlas PNG.</summary>
        public IReadOnlyDictionary<string, string> AtlasPaths { get; }

        /// <summary>Story entry placed to the right of 旧的回忆, anchored bottom-left.</summary>
        public Pal4MenuStoryButtonPlacement StoryButton { get; }

        /// <summary>Uniform fit scale; elements keep their aspect ratio.</summary>
        public double Scale { get; }

        public static Pal4StartMenuLayout Build(Pal4CpkArchive archive, double viewportWidth, double viewportHeight)
        {
            XDocument layout = LoadXml(archive, "layouts/MainWindow.xml");
            XElement rootWindow = layout.Root?.Element("Window")
                ?? throw new InvalidDataException("MainWindow.xml has no root Window.");

            Dictionary<string, Imageset> imagesets = ReadImagesets(archive);
            var images = new List<Pal4MenuImagePlacement>();
            var buttons = new List<Pal4MenuButtonPlacement>();
            Walk(rootWindow, 0, 0, LogicalWidth, LogicalHeight, imagesets, images, buttons);

            // Fit the design with one uniform scale so buttons, the logo and
            // the corner art keep their aspect ratio, then anchor every
            // element to the screen edge it belongs to. Only the four border
            // strips stretch along their long axis to bridge the corners, so
            // the frame still reaches all four edges on any aspect ratio.
            double scaleX = viewportWidth / LogicalWidth;
            double scaleY = viewportHeight / LogicalHeight;
            if (!double.IsFinite(scaleX) || scaleX <= 0) scaleX = 1;
            if (!double.IsFinite(scaleY) || scaleY <= 0) scaleY = 1;
            double scale = Math.Min(scaleX, scaleY);

            JsonArray children = new JsonArray();
            foreach (Pal4MenuImagePlacement image in images)
            {
                children.Add(BuildImage(image, viewportWidth, viewportHeight, scale));
            }

            foreach (Pal4MenuButtonPlacement button in buttons)
            {
                JsonObject element = Anchored("button", button.Id, ButtonAnchor(button.Id),
                    button.X, button.Y, button.Width, button.Height, scale);
                element["text"] = "";
                element["normalColor"] = new JsonArray(1, 1, 1, 1);
                element["hoverColor"] = new JsonArray(1, 1, 1, 1);
                element["pressedColor"] = new JsonArray(1, 1, 1, 1);
                children.Add(element);
            }

            // Put the story entry immediately right of 旧的回忆; the same
            // bottom-left anchor keeps it on that row at every aspect ratio.
            Pal4MenuButtonPlacement? memories = buttons.FirstOrDefault(
                button => string.Equals(button.Id, "BtnLoadGame", StringComparison.OrdinalIgnoreCase));
            double storyX = (memories?.X + memories?.Width ?? 176) + StoryButtonGap;
            double storyY = memories?.Y ?? 472;
            double storyWidth = memories?.Width ?? 132;
            double storyHeight = memories?.Height ?? 55;
            var storyButton = new Pal4MenuStoryButtonPlacement(
                StoryButtonId, storyX, storyY, storyWidth, storyHeight);

            JsonObject story = Anchored("button", StoryButtonId, AnchorMode.BottomLeft,
                storyX, storyY, storyWidth, storyHeight, scale);
            story["text"] = "剧情点";
            story["fontSize"] = Math.Max(10, 22 * scale);
            story["color"] = new JsonArray(1, 0.99, 0.80, 1);
            story["shadowOffset"] = new JsonArray(2, 2);
            story["shadowColor"] = new JsonArray(0.06, 0.14, 0.05, 0.9);
            story["normalColor"] = new JsonArray(1, 1, 1, 1);
            story["hoverColor"] = new JsonArray(1, 1, 1, 1);
            story["pressedColor"] = new JsonArray(1, 1, 1, 1);
            children.Add(story);

            JsonObject error = Anchored("text", "title_error", AnchorMode.BottomLeft,
                260, 556, 530, 36, scale);
            error["text"] = "";
            error["fontSize"] = Math.Max(10, 18 * scale);
            error["wrap"] = true;
            error["align"] = "right";
            error["color"] = new JsonArray(1, 0.62, 0.55, 1);
            children.Add(error);

            var json = new JsonObject
            {
                // Preserve the fallback layout's keyboard shortcuts on the
                // original-menu path too: Enter starts, Escape exits.
                ["keyActions"] = new JsonObject
                {
                    ["Enter"] = "BtnNewGame",
                    ["Escape"] = "BtnExit",
                },
                ["root"] = new JsonObject { ["type"] = "canvas", ["children"] = children },
            };

            var atlasPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach ((string name, Imageset imageset) in imagesets)
            {
                atlasPaths[name] = imageset.AtlasPath;
            }

            return new Pal4StartMenuLayout(json.ToJsonString(), images, buttons, atlasPaths,
                storyButton, scale);
        }

        private enum AnchorMode
        {
            TopLeft,
            TopCenter,
            TopRight,
            BottomLeft,
            BottomRight,
        }

        private static AnchorMode ImageAnchor(string id) => id switch
        {
            "youshang" => AnchorMode.TopRight,
            "youxia1" or "youxia" => AnchorMode.BottomRight,
            "xia2" or "zuoxia" => AnchorMode.BottomLeft,
            "logo" => AnchorMode.TopCenter,
            _ => AnchorMode.TopLeft,
        };

        private static AnchorMode ButtonAnchor(string id) => id switch
        {
            "BtnNewGame" or "BtnLoadGame" or "BtnExit" => AnchorMode.BottomLeft,
            "BtnMovie" or "BtnInfomation" or "BtnAboutPal" or "BtnQuest" => AnchorMode.TopRight,
            "BtnPicture" => AnchorMode.BottomRight,
            _ => AnchorMode.TopLeft,
        };

        /// <summary>
        /// Emits one atlas image. The four border strips span the gap between
        /// their corner pieces so the frame hugs all four edges; every other
        /// image keeps its original aspect ratio and is pinned to its corner.
        /// </summary>
        private static JsonObject BuildImage(Pal4MenuImagePlacement image, double viewportWidth,
            double viewportHeight, double scale)
        {
            switch (image.ElementId)
            {
                case "shangzhong":
                    return ImageElement(image.ElementId, "top_left",
                        new JsonArray(72 * scale, 0),
                        new JsonArray(Math.Max(1, viewportWidth - 338 * scale), 16 * scale));
                case "xia":
                    return ImageElement(image.ElementId, "bottom_left",
                        new JsonArray(291 * scale, 0),
                        new JsonArray(Math.Max(1, viewportWidth - 502 * scale), 11 * scale));
                case "zuozhong":
                    return ImageElement(image.ElementId, "top_left",
                        new JsonArray(0, 106 * scale),
                        new JsonArray(72 * scale, Math.Max(1, viewportHeight - 396 * scale)));
                case "youzhong":
                    return ImageElement(image.ElementId, "top_right",
                        new JsonArray(0, 325 * scale),
                        new JsonArray(34 * scale, Math.Max(1, viewportHeight - 438 * scale)));
                default:
                    return Anchored("image", image.ElementId, ImageAnchor(image.ElementId),
                        image.X, image.Y, image.Width, image.Height, scale);
            }
        }

        private static JsonObject Anchored(string type, string id, AnchorMode anchor,
            double x1, double y1, double width, double height, double scale)
        {
            double x, y;
            string anchorName;
            switch (anchor)
            {
                case AnchorMode.TopCenter:
                    x = (x1 + width / 2 - LogicalWidth / 2) * scale;
                    y = y1 * scale;
                    anchorName = "top_center";
                    break;
                case AnchorMode.TopRight:
                    x = -Math.Max(0, LogicalWidth - (x1 + width)) * scale;
                    y = y1 * scale;
                    anchorName = "top_right";
                    break;
                case AnchorMode.BottomLeft:
                    x = x1 * scale;
                    y = -Math.Max(0, LogicalHeight - (y1 + height)) * scale;
                    anchorName = "bottom_left";
                    break;
                case AnchorMode.BottomRight:
                    x = -Math.Max(0, LogicalWidth - (x1 + width)) * scale;
                    y = -Math.Max(0, LogicalHeight - (y1 + height)) * scale;
                    anchorName = "bottom_right";
                    break;
                default:
                    x = x1 * scale;
                    y = y1 * scale;
                    anchorName = "top_left";
                    break;
            }

            return new JsonObject
            {
                ["type"] = type,
                ["id"] = id,
                ["anchor"] = anchorName,
                ["position"] = new JsonArray(x, y),
                ["size"] = new JsonArray(width * scale, height * scale),
            };
        }

        private static JsonObject ImageElement(string id, string anchor, JsonArray position, JsonArray size) =>
            new()
            {
                ["type"] = "image",
                ["id"] = id,
                ["anchor"] = anchor,
                ["position"] = position,
                ["size"] = size,
            };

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
                    buttons.Add(new Pal4MenuButtonPlacement(name, absoluteX, absoluteY, width, height,
                        normal, hover, pressed));
                }
            }

            foreach (XElement child in window.Elements("Window"))
            {
                Walk(child, absoluteX, absoluteY, width, height, imagesets, images, buttons);
            }

            Pal4MenuImageRef? ReadImageRef(XElement element, string property)
            {
                string? value = ReadProperty(element, property);
                if (value == null) return null;
                (string Set, string Image)? parsed = ParseImageRef(value);
                if (parsed == null)
                {
                    throw new InvalidDataException($"'{name}' has an invalid {property}: '{value}'.");
                }

                if (!imagesets.TryGetValue(parsed.Value.Set, out Imageset? imageset) ||
                    !imageset.Images.TryGetValue(parsed.Value.Image, out (int X, int Y, int Width, int Height) rect))
                {
                    throw new InvalidDataException(
                        $"MainWindow.xml references missing image '{parsed.Value.Set}/{parsed.Value.Image}'.");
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
