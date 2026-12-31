namespace Pal4.Core.UI
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Nodes;
    using Pal4.Core.Archive;

    /// <summary>
    /// The original PAL4 world map (<c>layouts/WorldMap.xml</c>) as runtime
    /// JSON-UMG. The 800x600 CEGUI layout is fitted with one uniform scale
    /// and the location buttons keep their original atlas artwork. Button
    /// ids are prefixed with <c>wm_</c>; <see cref="Destinations"/> maps the
    /// original window name to the zero-argument <c>worldMap.csb</c>
    /// function that performs the authored travel.
    /// </summary>
    public sealed class Pal4WorldMapLayout
    {
        public const string CloseButtonId = "wm_close";
        public const string BackgroundId = "worldmap_bg";
        private const double LogicalWidth = 800;
        private const double LogicalHeight = 600;

        /// <summary>
        /// CEGUI button name to the authored <c>worldMap</c> destination.
        /// The names are the pinyin image names shipped with the original
        /// layout. Unmapped names stay visible only when the script unlocks
        /// them; the click is ignored.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> Destinations =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["bagongshan"] = "M05",
                ["boxianzheng"] = "Q05",
                ["buzhoushan"] = "M15",
                ["chaohu"] = "M03",
                ["chenzhou"] = "Q04",
                ["fengdu"] = "Q13",
                ["fengshenling"] = "M17",
                ["huxianju"] = "M13",
                ["jimoxian"] = "Q09",
                ["juchaoguo"] = "Q10",
                ["qingfengjian"] = "Q08",
                ["qingrunfeng"] = "Q01",
                ["qionghuapai"] = "Q06",
                ["qionghuapaihui"] = "M19",
                ["shennongdong"] = "M09",
                ["shouyangcheng"] = "Q03",
                ["taipingcun"] = "Q02",
                ["taiyixianjing"] = "Q07",
                ["yueyacun"] = "M14",
                ["yueyahegu"] = "M11",
                ["ziyunjia"] = "M02",
            };

        /// <summary>Destination script function → the name shown on the map
        /// and in the travel confirmation / loading screen.</summary>
        public static readonly IReadOnlyDictionary<string, string> DestinationTitles =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Q01"] = "青鸾峰",
                ["Q02"] = "太平村",
                ["Q03"] = "寿阳城",
                ["Q04"] = "陈州",
                ["Q05"] = "播仙镇",
                ["Q06"] = "琼华派",
                ["Q07"] = "太一仙径",
                ["Q08"] = "清风涧",
                ["Q09"] = "即墨",
                ["Q10"] = "居巢国",
                ["Q13"] = "酆都",
                ["M02"] = "紫云架",
                ["M03"] = "巢湖",
                ["M05"] = "八公山",
                ["M09"] = "神农洞",
                ["M11"] = "月牙河谷",
                ["M13"] = "狐仙居",
                ["M14"] = "烈焰洞",
                ["M15"] = "不周山",
                ["M17"] = "封神陵",
                ["M19"] = "卷云台",
            };

        public const string ConfirmDimId = "wm_confirm_dim";
        public const string ConfirmPanelId = "wm_confirm_panel";
        public const string ConfirmTextId = "wm_confirm_text";
        public const string ConfirmYesId = "wm_confirm_yes";
        public const string ConfirmNoId = "wm_confirm_no";

        public static readonly IReadOnlyList<string> ConfirmElementIds =
            [ConfirmDimId, ConfirmPanelId, ConfirmTextId, ConfirmYesId, ConfirmNoId];

        public static string? TitleForDestination(string? destination)
        {
            if (string.IsNullOrEmpty(destination)) return null;
            return DestinationTitles.TryGetValue(destination, out string? title) ? title : null;
        }

        public static string? TitleForButton(string? imageName)
        {
            if (string.IsNullOrEmpty(imageName)) return null;
            return Destinations.TryGetValue(imageName, out string? destination)
                ? TitleForDestination(destination)
                : null;
        }

        private Pal4WorldMapLayout(string json, IReadOnlyList<Pal4MenuImagePlacement> images,
            IReadOnlyList<Pal4MenuButtonPlacement> buttons,
            IReadOnlyDictionary<string, string> atlasPaths, double scale, double offsetX, double offsetY)
        {
            Json = json;
            Images = images;
            Buttons = buttons;
            AtlasPaths = atlasPaths;
            Scale = scale;
            OffsetX = offsetX;
            OffsetY = offsetY;
        }

        public string Json { get; }
        public IReadOnlyList<Pal4MenuImagePlacement> Images { get; }
        public IReadOnlyList<Pal4MenuButtonPlacement> Buttons { get; }
        public IReadOnlyDictionary<string, string> AtlasPaths { get; }
        public double Scale { get; }
        public double OffsetX { get; }
        public double OffsetY { get; }

        /// <summary>The original window name (e.g. <c>bagongshan</c>) → destination.</summary>
        public static bool TryGetDestination(string windowName, out string destination)
        {
            if (Destinations.TryGetValue(windowName, out string? found))
            {
                destination = found;
                return true;
            }

            destination = string.Empty;
            return false;
        }

        public static Pal4WorldMapLayout Build(Pal4CpkArchive archive, double viewportWidth,
            double viewportHeight)
        {
            Pal4CeguiLayoutWalker.Result source =
                Pal4CeguiLayoutWalker.Parse(archive, "layouts/WorldMap.xml", LogicalWidth, LogicalHeight);

            double scaleX = viewportWidth / LogicalWidth;
            double scaleY = viewportHeight / LogicalHeight;
            if (!double.IsFinite(scaleX) || scaleX <= 0) scaleX = 1;
            if (!double.IsFinite(scaleY) || scaleY <= 0) scaleY = 1;
            double scale = Math.Min(scaleX, scaleY);
            double mapWidth = LogicalWidth * scale;
            double mapHeight = LogicalHeight * scale;
            double offsetX = (viewportWidth - mapWidth) / 2;
            double offsetY = (viewportHeight - mapHeight) / 2;

            JsonArray children = new JsonArray
            {
                // Letterbox behind the 4:3 map on wide screens.
                new JsonObject
                {
                    ["type"] = "border",
                    ["position"] = new JsonArray(0, 0),
                    ["size"] = new JsonArray(Math.Max(1, viewportWidth), Math.Max(1, viewportHeight)),
                    ["color"] = new JsonArray(0, 0, 0, 1),
                },
            };

            foreach (Pal4MenuImagePlacement image in source.Images)
            {
                // ditu (the 800x600 background) is handled by the same path;
                // its id is stable, so the frontend can upload the atlas.
                children.Add(new JsonObject
                {
                    ["type"] = "image",
                    ["id"] = image.ElementId == "ditu" ? BackgroundId : "wm_img_" + image.ElementId,
                    ["position"] = new JsonArray(offsetX + image.X * scale, offsetY + image.Y * scale),
                    ["size"] = new JsonArray(Math.Max(1, image.Width * scale), Math.Max(1, image.Height * scale)),
                });
            }

            foreach (Pal4MenuButtonPlacement button in source.Buttons)
            {
                // The original atlas has the place name baked into the art,
                // but on a phone the small glyphs are hard to read. Overlay
                // the explicit Chinese name on the button; the label is a
                // child of the button so it still forwards clicks.
                string title = TitleForButton(button.Normal.Image) ?? string.Empty;
                children.Add(new JsonObject
                {
                    ["type"] = "button",
                    ["id"] = "wm_" + button.Id,
                    ["text"] = title,
                    ["fontSize"] = Math.Max(10, 17 * scale),
                    ["align"] = "center",
                    ["color"] = new JsonArray(1, 0.97, 0.84, 1),
                    ["shadowOffset"] = new JsonArray(1, 1),
                    ["shadowColor"] = new JsonArray(0, 0, 0, 0.92),
                    ["position"] = new JsonArray(offsetX + button.X * scale, offsetY + button.Y * scale),
                    ["size"] = new JsonArray(Math.Max(1, button.Width * scale), Math.Max(1, button.Height * scale)),
                    ["normalColor"] = new JsonArray(1, 1, 1, 1),
                    ["hoverColor"] = new JsonArray(1, 1, 1, 1),
                    ["pressedColor"] = new JsonArray(1, 1, 1, 1),
                });
            }

            // Touch devices need an explicit way out; the original window
            // closes with Escape / right-click only.
            children.Add(new JsonObject
            {
                ["type"] = "button",
                ["id"] = CloseButtonId,
                ["text"] = "返回",
                ["fontSize"] = Math.Max(12, 26 * scale),
                ["anchor"] = "bottom_right",
                ["position"] = new JsonArray(-24, -24),
                ["size"] = new JsonArray(Math.Max(80, 150 * scale), Math.Max(36, 58 * scale)),
                ["normalColor"] = new JsonArray(0.11, 0.22, 0.29, 0.96),
            });

            // Confirmation overlay, hidden until a destination is tapped.
            // It is the last child so it draws above every map button and
            // the close button; Pal4WorldMapMenu ignores map clicks while
            // a confirmation is pending.
            children.Add(new JsonObject
            {
                ["type"] = "border",
                ["id"] = ConfirmDimId,
                ["anchor"] = "full",
                ["color"] = new JsonArray(0, 0, 0, 0.62),
            });
            children.Add(new JsonObject
            {
                ["type"] = "border",
                ["id"] = ConfirmPanelId,
                ["anchor"] = "center",
                ["position"] = new JsonArray(0, 0),
                ["size"] = new JsonArray(600 * scale, 220 * scale),
                ["color"] = new JsonArray(0.045, 0.07, 0.09, 0.98),
            });
            children.Add(new JsonObject
            {
                ["type"] = "text",
                ["id"] = ConfirmTextId,
                ["text"] = string.Empty,
                ["fontSize"] = Math.Max(14, 27 * scale),
                ["align"] = "center",
                ["wrap"] = true,
                ["anchor"] = "center",
                ["position"] = new JsonArray(0, -55 * scale),
                ["size"] = new JsonArray(560 * scale, 100 * scale),
                ["color"] = new JsonArray(0.98, 0.93, 0.81, 1),
                ["shadowOffset"] = new JsonArray(2, 2),
                ["shadowColor"] = new JsonArray(0, 0, 0, 0.9),
            });
            children.Add(new JsonObject
            {
                ["type"] = "button",
                ["id"] = ConfirmYesId,
                ["text"] = "是",
                ["fontSize"] = Math.Max(14, 26 * scale),
                ["anchor"] = "center",
                ["position"] = new JsonArray(-80 * scale, 55 * scale),
                ["size"] = new JsonArray(130 * scale, 58 * scale),
                ["normalColor"] = new JsonArray(0.16, 0.30, 0.24, 0.98),
            });
            children.Add(new JsonObject
            {
                ["type"] = "button",
                ["id"] = ConfirmNoId,
                ["text"] = "否",
                ["fontSize"] = Math.Max(14, 26 * scale),
                ["anchor"] = "center",
                ["position"] = new JsonArray(80 * scale, 55 * scale),
                ["size"] = new JsonArray(130 * scale, 58 * scale),
                ["normalColor"] = new JsonArray(0.18, 0.24, 0.32, 0.98),
            });

            var json = new JsonObject
            {
                ["root"] = new JsonObject
                {
                    ["type"] = "canvas",
                    ["children"] = children,
                },
            };

            return new Pal4WorldMapLayout(json.ToJsonString(), source.Images, source.Buttons,
                source.AtlasPaths, scale, offsetX, offsetY);
        }
    }
}
