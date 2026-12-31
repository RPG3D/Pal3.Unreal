namespace Pal4.Core.UI
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json.Nodes;
    using Pal4.Core.Archive;

    /// <summary>One image rectangle inside an imageset atlas.</summary>
    public sealed record Pal4MenuImageRef(string Set, string Image,
        int AtlasX, int AtlasY, int AtlasWidth, int AtlasHeight);

    /// <summary>One atlas image drawn by the original start menu.</summary>
    public sealed record Pal4MenuImagePlacement(
        string ElementId, string Set, string Image,
        double X, double Y, double Width, double Height,
        int AtlasX, int AtlasY, int AtlasWidth, int AtlasHeight);

    /// <summary>An original CEGUI layout button with its state images.</summary>
    public sealed record Pal4MenuButtonPlacement(
        string Id, double X, double Y, double Width, double Height,
        Pal4MenuImageRef Normal, Pal4MenuImageRef? Hover, Pal4MenuImageRef? Pressed,
        string? Text = null, Pal4MenuImageRef? Disabled = null);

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
            Pal4CeguiLayoutWalker.Result source =
                Pal4CeguiLayoutWalker.Parse(archive, "layouts/MainWindow.xml", LogicalWidth, LogicalHeight);
            IReadOnlyList<Pal4MenuImagePlacement> images = source.Images;
            IReadOnlyList<Pal4MenuButtonPlacement> buttons = source.Buttons;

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
            error["color"] = new JsonArray(1, 0.94, 0.8, 1);
            error["outlineSize"] = 2;
            error["outlineColor"] = new JsonArray(0.02, 0.06, 0.08, 0.95);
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

            var atlasPaths = source.AtlasPaths;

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

    }
}
