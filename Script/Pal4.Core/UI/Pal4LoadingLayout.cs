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

    /// <summary>One animated sequence in the original loading layout.</summary>
    public sealed record Pal4LoadingSequencePlacement(
        string ElementId, double X, double Y, double Width, double Height,
        IReadOnlyList<Pal4MenuImageRef> Frames);

    /// <summary>One fixed slice of the dark bar mask, ordered left to right.</summary>
    public sealed record Pal4LoadingMaskSlice(string ElementId, double Left, double Right);

    /// <summary>
    /// Builds the original PAL4 loading screen (<c>layouts/loading.xml</c>) as
    /// JSON-UMG: the black <c>heitiao</c> plate, the glowing
    /// <c>loadinglight</c> bar, its transparent <c>loadingblank</c> frame and
    /// the four-frame <c>juaner</c> mascot. The original <c>ImgMask</c> dark
    /// strip is emitted as fixed slices inside the bar; the frontend hides the
    /// ones the progress has passed, so the mask never spills outside the bar.
    /// </summary>
    public sealed class Pal4LoadingLayout
    {
        private const int MaskSliceCount = 64;

        private const double LogicalWidth = 800;
        private const double LogicalHeight = 600;

        private Pal4LoadingLayout(string json, IReadOnlyList<Pal4MenuImagePlacement> images,
            Pal4LoadingSequencePlacement? sequence, IReadOnlyDictionary<string, string> atlasPaths,
            IReadOnlyList<Pal4LoadingMaskSlice> maskSlices, double fillWidth, double barLeft,
            string? fairyElementId, double fairyCenterX)
        {
            Json = json;
            Images = images;
            Sequence = sequence;
            AtlasPaths = atlasPaths;
            MaskSlices = maskSlices;
            FillWidth = fillWidth;
            BarLeft = barLeft;
            FairyElementId = fairyElementId;
            FairyCenterX = fairyCenterX;
        }

        public string Json { get; }
        public IReadOnlyList<Pal4MenuImagePlacement> Images { get; }
        public Pal4LoadingSequencePlacement? Sequence { get; }

        /// <summary>Imageset name to CPK entry path of its atlas PNG.</summary>
        public IReadOnlyDictionary<string, string> AtlasPaths { get; }

        /// <summary>Dark mask slices over the light strip, ordered left to right.</summary>
        public IReadOnlyList<Pal4LoadingMaskSlice> MaskSlices { get; }

        /// <summary>Width of the light strip in screen pixels.</summary>
        public double FillWidth { get; }

        /// <summary>Screen-space left edge of the light strip.</summary>
        public double BarLeft { get; }

        /// <summary>The juaner mascot element; its centre tracks the lit bar edge.</summary>
        public string? FairyElementId { get; }

        /// <summary>Authored screen-space centre of the mascot before translation.</summary>
        public double FairyCenterX { get; }

        public static Pal4LoadingLayout Build(Pal4CpkArchive archive, double viewportWidth, double viewportHeight)
        {
            XDocument document = LoadXml(archive, "layouts/loading.xml");
            if (document.Root == null)
            {
                throw new InvalidDataException("loading.xml has no root element.");
            }

            Dictionary<string, Imageset> imagesets = ReadImagesets(archive);
            var images = new List<Pal4MenuImagePlacement>();
            var sequences = new List<Pal4LoadingSequencePlacement>();
            foreach (XElement window in document.Root.Elements("Window"))
            {
                Walk(window, 0, 0, LogicalWidth, LogicalHeight, imagesets, images, sequences);
            }

            double scaleX = viewportWidth / LogicalWidth;
            double scaleY = viewportHeight / LogicalHeight;
            if (!double.IsFinite(scaleX) || scaleX <= 0) scaleX = 1;
            if (!double.IsFinite(scaleY) || scaleY <= 0) scaleY = 1;
            double scale = Math.Min(scaleX, scaleY);
            double originX = (viewportWidth - LogicalWidth * scale) / 2;
            double originY = (viewportHeight - LogicalHeight * scale) / 2;

            var children = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "border",
                    ["anchor"] = "full",
                    ["color"] = new JsonArray(0, 0, 0, 1),
                },
            };

            var maskSlices = new List<Pal4LoadingMaskSlice>();
            double fillWidth = 0;
            double barLeft = 0;
            double barTop = 0;
            double barHeight = 0;

            // The original ImgMask is a 12x12 dark swatch stretched over the
            // inset (20,5)-(278,17) area of the 298x24 light bar and slid right
            // by the game, clipped by its parent. UMG has no clipping here, so
            // emit the strip as fixed slices and hide them as progress passes.
            Pal4MenuImagePlacement? dark = images.FirstOrDefault(image =>
                string.Equals(image.Image, "loadingdark", StringComparison.OrdinalIgnoreCase));

            foreach (Pal4MenuImagePlacement image in images)
            {
                double x = originX + image.X * scale;
                double y = originY + image.Y * scale;
                double width = image.Width * scale;
                double height = image.Height * scale;

                // 'ditu' is the runtime map slot in the original game; the XML
                // only carries a 2px heitiao placeholder. Stretching that strip
                // over 800x600 creates a grey/cyan gradient, so keep the dark
                // plate colour and let the map snapshot be wired later.
                if (string.Equals(image.Image, "heitiao", StringComparison.OrdinalIgnoreCase))
                {
                    // OpenPAL3 stretches the flat background to the full
                    // viewport so a widescreen never shows the scene through
                    // letterbox bands; the bar and mascot stay 4:3.
                    children.Add(new JsonObject
                    {
                        ["type"] = "border",
                        ["id"] = image.ElementId,
                        ["position"] = new JsonArray(0, 0),
                        ["size"] = new JsonArray(viewportWidth, viewportHeight),
                        // Linear equivalent of the heitiao sRGB colour (6,7,28).
                        ["color"] = new JsonArray(0.0018, 0.0021, 0.0116, 1),
                    });
                    continue;
                }

                // Replaced by the fixed mask slices emitted with the light bar.
                if (string.Equals(image.Image, "loadingdark", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                children.Add(new JsonObject
                {
                    ["type"] = "image",
                    ["id"] = image.ElementId,
                    ["position"] = new JsonArray(x, y),
                    ["size"] = new JsonArray(width, height),
                });

                // The light strip is drawn before the transparent frame. The
                // dark mask slices reveal it from the left as progress rises.
                if (string.Equals(image.Image, "loadinglight", StringComparison.OrdinalIgnoreCase))
                {
                    fillWidth = width;
                    barLeft = x;
                    barTop = y;
                    barHeight = height;
                    if (dark == null || dark.Width <= 0 || dark.Height <= 0) continue;

                    double maskX = originX + dark.X * scale;
                    double maskY = originY + dark.Y * scale;
                    double maskWidth = dark.Width * scale;
                    double maskHeight = dark.Height * scale;
                    for (int slice = 0; slice < MaskSliceCount; slice++)
                    {
                        double sliceX = maskX + maskWidth * slice / MaskSliceCount;
                        double sliceWidth = maskWidth / MaskSliceCount;
                        string id = "loading_mask_" + slice.ToString(CultureInfo.InvariantCulture);
                        children.Add(new JsonObject
                        {
                            ["type"] = "border",
                            ["id"] = id,
                            ["position"] = new JsonArray(sliceX, maskY),
                            ["size"] = new JsonArray(sliceWidth, maskHeight),
                            // A JsonNode can only have one parent, so every
                            // slice needs its own colour array.
                            ["color"] = new JsonArray(
                                SrgbToLinear(6), SrgbToLinear(8), SrgbToLinear(63), 1),
                        });
                        maskSlices.Add(new Pal4LoadingMaskSlice(id, sliceX, sliceX + sliceWidth));
                    }
                }
            }

            foreach (Pal4LoadingSequencePlacement sequence in sequences)
            {
                children.Add(new JsonObject
                {
                    ["type"] = "image",
                    ["id"] = sequence.ElementId,
                    ["position"] = new JsonArray(
                        originX + sequence.X * scale,
                        originY + sequence.Y * scale),
                    ["size"] = new JsonArray(sequence.Width * scale, sequence.Height * scale),
                });
            }

            // The original title logo (MainWindow.xml: biaoti30/LOGO) above
            // the bar. Draw it last so the dark heitiao plate cannot cover it.
            if (imagesets.TryGetValue("biaoti30", out Imageset? logoSet) &&
                logoSet.Images.TryGetValue("LOGO", out var logoRect))
            {
                const double logoX = 317;
                const double logoY = 35;
                const double logoWidth = 165;
                const double logoHeight = 352;
                images.Add(new Pal4MenuImagePlacement("loading_logo", "biaoti30", "LOGO",
                    originX + logoX * scale, originY + logoY * scale,
                    logoWidth * scale, logoHeight * scale,
                    logoRect.X, logoRect.Y, logoRect.Width, logoRect.Height));
                children.Add(new JsonObject
                {
                    ["type"] = "image",
                    ["id"] = "loading_logo",
                    ["position"] = new JsonArray(originX + logoX * scale, originY + logoY * scale),
                    ["size"] = new JsonArray(logoWidth * scale, logoHeight * scale),
                });
            }
            else
            {
                // Fallback when the title logo slice is missing: traditional
                // Chinese title in the same area, drawn above the bar plate.
                children.Add(new JsonObject
                {
                    ["type"] = "text",
                    ["id"] = "loading_logo_text",
                    ["text"] = "仙劍奇俠傳四",
                    ["align"] = "center",
                    ["fontSize"] = Math.Max(18, 44 * scale),
                    ["position"] = new JsonArray(originX + 240 * scale, originY + 120 * scale),
                    ["size"] = new JsonArray(320 * scale, 220 * scale),
                    ["color"] = new JsonArray(0.94, 0.85, 0.66, 1),
                    ["shadowOffset"] = new JsonArray(2, 2),
                    ["shadowColor"] = new JsonArray(0f, 0f, 0f, 0.8f),
                });
            }

            // PAL3-style loading status under the original light bar. The
            // juaner mascot stops at y=545 in the 800x600 source, so the two
            // text rows fit at 548 and 575 without covering it.
            double statusWidth = fillWidth > 0 ? fillWidth : Math.Min(viewportWidth * 0.6, 520 * scale);
            double statusLeft = fillWidth > 0 ? barLeft : (viewportWidth - statusWidth) / 2;
            double statusTop = barTop > 0
                ? barTop + barHeight + 14 * scale
                : Math.Min(viewportHeight - 52 * scale, viewportHeight * 0.9);
            double percentWidth = 120 * scale;
            double statusFont = Math.Max(14, 20 * scale);
            double detailFont = Math.Max(12, 14 * scale);
            children.Add(new JsonObject
            {
                ["type"] = "text",
                ["id"] = "loading_phase",
                ["text"] = "正在准备场景",
                ["align"] = "left",
                ["fontSize"] = statusFont,
                ["position"] = new JsonArray(statusLeft, statusTop),
                ["size"] = new JsonArray(statusWidth - percentWidth - 8 * scale, 26 * scale),
                ["color"] = new JsonArray(0.94, 0.9, 0.8, 1),
                ["shadowOffset"] = new JsonArray(1, 1),
                ["shadowColor"] = new JsonArray(0f, 0f, 0f, 0.85f),
            });
            children.Add(new JsonObject
            {
                ["type"] = "text",
                ["id"] = "loading_percent",
                ["text"] = "0%",
                ["align"] = "right",
                ["fontSize"] = statusFont,
                ["position"] = new JsonArray(statusLeft + statusWidth - percentWidth, statusTop),
                ["size"] = new JsonArray(percentWidth, 26 * scale),
                ["color"] = new JsonArray(0.96, 0.89, 0.74, 1),
                ["shadowOffset"] = new JsonArray(1, 1),
                ["shadowColor"] = new JsonArray(0f, 0f, 0f, 0.85f),
            });
            children.Add(new JsonObject
            {
                ["type"] = "text",
                ["id"] = "loading_detail",
                ["text"] = "",
                ["align"] = "left",
                ["fontSize"] = detailFont,
                ["position"] = new JsonArray(statusLeft, statusTop + 28 * scale),
                ["size"] = new JsonArray(statusWidth, 22 * scale),
                ["color"] = new JsonArray(0.68, 0.75, 0.8, 1),
                ["shadowOffset"] = new JsonArray(1, 1),
                ["shadowColor"] = new JsonArray(0f, 0f, 0f, 0.8f),
            });

            var json = new JsonObject
            {
                ["root"] = new JsonObject { ["type"] = "canvas", ["children"] = children },
            };

            var atlasPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach ((string name, Imageset imageset) in imagesets)
            {
                atlasPaths[name] = imageset.AtlasPath;
            }

            Pal4LoadingSequencePlacement? firstSequence = sequences.FirstOrDefault();
            // Without a light bar/mask there is no leading edge to track; the
            // screen would otherwise translate the mascot off-screen by its
            // authored centre on every tick.
            string? fairyElementId = maskSlices.Count == 0 ? null : firstSequence?.ElementId;
            double fairyCenterX = firstSequence == null
                ? 0
                : originX + (firstSequence.X + firstSequence.Width / 2) * scale;
            return new Pal4LoadingLayout(json.ToJsonString(), images, firstSequence, atlasPaths,
                maskSlices, fillWidth, barLeft, fairyElementId, fairyCenterX);
        }

        /// <summary>sRGB channel to linear, matching the Slate colour space.</summary>
        private static double SrgbToLinear(byte channel)
        {
            double value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        private static void Walk(XElement window, double parentX, double parentY, double parentWidth,
            double parentHeight, Dictionary<string, Imageset> imagesets,
            List<Pal4MenuImagePlacement> images, List<Pal4LoadingSequencePlacement> sequences)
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
            else if (suffix == "StaticSequence")
            {
                if (ReadImageRef(window, "Image") is { } first)
                {
                    string prefix = ReadProperty(window, "SegImage") ?? string.Empty;
                    IReadOnlyList<Pal4MenuImageRef> frames = CollectSequence(first, prefix, imagesets);
                    sequences.Add(new Pal4LoadingSequencePlacement(name, absoluteX, absoluteY,
                        width, height, frames));
                }
            }

            foreach (XElement child in window.Elements("Window"))
            {
                Walk(child, absoluteX, absoluteY, width, height, imagesets, images, sequences);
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
                        $"loading.xml references missing image '{parsed.Value.Set}/{parsed.Value.Image}'.");
                }

                return new Pal4MenuImageRef(parsed.Value.Set, parsed.Value.Image,
                    rect.X, rect.Y, rect.Width, rect.Height);
            }
        }

        private static IReadOnlyList<Pal4MenuImageRef> CollectSequence(Pal4MenuImageRef first, string prefix,
            Dictionary<string, Imageset> imagesets)
        {
            if (prefix.Length == 0 || !imagesets.TryGetValue(first.Set, out Imageset? imageset))
            {
                return [first];
            }

            var frames = imageset.Images
                .Where(pair => pair.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                    pair.Key.Length > prefix.Length &&
                    int.TryParse(pair.Key[prefix.Length..], NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out _))
                .OrderBy(pair => int.Parse(pair.Key[prefix.Length..], CultureInfo.InvariantCulture))
                .Select(pair => new Pal4MenuImageRef(first.Set, pair.Key,
                    pair.Value.X, pair.Value.Y, pair.Value.Width, pair.Value.Height))
                .ToList();
            return frames.Count > 0 ? frames : [first];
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
