namespace Pal4.Core.UI
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Nodes;
    using Pal4.Core.Archive;

    /// <summary>
    /// Builds one of the original poetry windows (<c>layouts/PoetryWindow0.xml</c>
    /// / <c>PoetryWindow1.xml</c>). The poem is drawn as per-character images
    /// from the <c>zi0</c> imageset, matching <c>giShowPoetry(id, show)</c>.
    /// </summary>
    public sealed class Pal4PoetryLayout
    {
        private const double LogicalWidth = 804;
        private const double LogicalHeight = 604;

        private Pal4PoetryLayout(string json, IReadOnlyList<Pal4MenuImagePlacement> images,
            IReadOnlyDictionary<string, string> atlasPaths)
        {
            Json = json;
            Images = images;
            AtlasPaths = atlasPaths;
        }

        public string Json { get; }
        public IReadOnlyList<Pal4MenuImagePlacement> Images { get; }
        public IReadOnlyDictionary<string, string> AtlasPaths { get; }

        public static Pal4PoetryLayout? Build(Pal4CpkArchive archive, int poetryId,
            double viewportWidth, double viewportHeight)
        {
            int id = Math.Clamp(poetryId, 0, 1);
            Pal4CeguiLayoutWalker.Result source = Pal4CeguiLayoutWalker.Parse(
                archive, $"layouts/PoetryWindow{id}.xml", LogicalWidth, LogicalHeight);
            if (source.Images.Count == 0)
            {
                return null;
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
                // The original window has no backdrop; a soft dim keeps the
                // calligraphy readable over the tomb wall.
                new JsonObject
                {
                    ["type"] = "border",
                    ["position"] = new JsonArray(0, 0),
                    ["size"] = new JsonArray(viewportWidth, viewportHeight),
                    ["color"] = new JsonArray(0, 0, 0, 0.55),
                },
            };

            var images = new List<Pal4MenuImagePlacement>(source.Images.Count);
            foreach (Pal4MenuImagePlacement image in source.Images)
            {
                if (image.Width <= 0 || image.Height <= 0) continue;
                string elementId = "poetry_" + image.ElementId;
                children.Add(new JsonObject
                {
                    ["type"] = "image",
                    ["id"] = elementId,
                    ["position"] = new JsonArray(
                        originX + image.X * scale, originY + image.Y * scale),
                    ["size"] = new JsonArray(image.Width * scale, image.Height * scale),
                });
                images.Add(image with { ElementId = elementId });
            }

            var root = new JsonObject
            {
                ["type"] = "canvas",
                ["id"] = "poetry_root",
                ["children"] = children,
            };
            var document = new JsonObject { ["root"] = root };
            return new Pal4PoetryLayout(document.ToJsonString(), images, source.AtlasPaths);
        }
    }
}
