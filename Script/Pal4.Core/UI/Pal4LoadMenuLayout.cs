namespace Pal4.Core.UI
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json.Nodes;
    using Pal4.Core.Archive;

    /// <summary>One clickable save row inside the original 旧的回忆 list.</summary>
    public sealed record Pal4LoadRowPlacement(
        int Slot, string ButtonId, string NameId, string InfoId, string ThumbId,
        double X, double Y, double Width, double Height,
        double ThumbX, double ThumbY, double ThumbWidth, double ThumbHeight,
        double NameX, double NameY, double NameWidth, double NameHeight,
        double InfoX, double InfoY, double InfoWidth, double InfoHeight);

    /// <summary>
    /// Builds the original PAL4 load window (<c>layouts/loadWindow.xml</c>),
    /// the "旧的回忆" screen. The eight biaoti0 frame pieces are pinned to the
    /// screen edges and their strips stretched to the edges, while the
    /// SaveWindow0 dialog keeps its aspect ratio, is centered horizontally
    /// and keeps the original 58 px top margin. The ten BtnLoad0..BtnLoad9
    /// tabs keep their original artwork; ten save rows are placed in the
    /// MultiColumnList rectangle and filled at runtime from <c>save/*.dat</c>.
    /// </summary>
    public sealed class Pal4LoadMenuLayout
    {
        public const int RowsPerPage = 10;

        private const double LogicalWidth = 800;
        private const double LogicalHeight = 600;

        // SaveWindow0 content bounds in the 800x600 design space.
        private const double DialogLeft = 79;
        private const double DialogTop = 58;
        private const double DialogWidth = 640;

        private const double RowHeight = 39.4;
        private const double ListTop = 94;

        private Pal4LoadMenuLayout(string json,
            IReadOnlyList<Pal4MenuImagePlacement> images,
            IReadOnlyList<Pal4MenuButtonPlacement> buttons,
            IReadOnlyDictionary<string, string> atlasPaths,
            IReadOnlyList<Pal4LoadRowPlacement> rows,
            double scale, double dialogX, double dialogY)
        {
            Json = json;
            Images = images;
            Buttons = buttons;
            AtlasPaths = atlasPaths;
            Rows = rows;
            Scale = scale;
            DialogX = dialogX;
            DialogY = dialogY;
        }

        public string Json { get; }
        public IReadOnlyList<Pal4MenuImagePlacement> Images { get; }
        public IReadOnlyList<Pal4MenuButtonPlacement> Buttons { get; }

        /// <summary>Imageset name to CPK entry path of its atlas PNG.</summary>
        public IReadOnlyDictionary<string, string> AtlasPaths { get; }

        /// <summary>Ten row placements in screen coordinates.</summary>
        public IReadOnlyList<Pal4LoadRowPlacement> Rows { get; }

        /// <summary>Uniform scale applied to the centered SaveWindow0 dialog.</summary>
        public double Scale { get; }

        public double DialogX { get; }
        public double DialogY { get; }

        public static Pal4LoadMenuLayout Build(Pal4CpkArchive archive,
            double viewportWidth, double viewportHeight)
        {
            Pal4CeguiLayoutWalker.Result source =
                Pal4CeguiLayoutWalker.Parse(archive, "layouts/loadWindow.xml", LogicalWidth, LogicalHeight);

            double scaleX = viewportWidth / LogicalWidth;
            double scaleY = viewportHeight / LogicalHeight;
            if (!double.IsFinite(scaleX) || scaleX <= 0) scaleX = 1;
            if (!double.IsFinite(scaleY) || scaleY <= 0) scaleY = 1;
            double scale = Math.Min(scaleX, scaleY);

            double dialogX = Math.Round((viewportWidth - DialogWidth * scale) / 2);
            // Keep the original 58 px top margin (the tab strip then sits just
            // above the stretched bottom border on every aspect ratio).
            double dialogY = Math.Round(DialogTop * scale);
            double Sx(double logicalX) => dialogX + (logicalX - DialogLeft) * scale;
            double Sy(double logicalY) => dialogY + (logicalY - DialogTop) * scale;

            var usedImages = new List<Pal4MenuImagePlacement>();
            JsonArray children = new JsonArray();

            // The eight-screen frame: corners pinned, strips stretched to the
            // edges so the decorated border still reaches all four sides on
            // any aspect ratio.
            AddFrameImage("zuoshang", "top_left", 0, 0, 82 * scale, 92 * scale);
            AddFrameImage("shang", "top_left", 82 * scale, 0,
                Math.Max(1, viewportWidth - (82 + 400) * scale), 9 * scale);
            AddFrameImage("youshang", "top_right", 0, 0, 400 * scale, 96 * scale);
            AddFrameImage("zuozhong", "top_left", 0, 92 * scale,
                25 * scale, Math.Max(1, viewportHeight - (92 + 92) * scale));
            AddFrameImage("youzhong", "top_right", 0, 96 * scale,
                26 * scale, Math.Max(1, viewportHeight - (96 + 173) * scale));
            AddFrameImage("zuoxia", "bottom_left", 0, 0, 72 * scale, 92 * scale);
            AddFrameImage("xia", "bottom_left", 72 * scale, 0,
                Math.Max(1, viewportWidth - (72 + 85) * scale), 9 * scale);
            AddFrameImage("youxia", "bottom_right", 0, 0, 85 * scale, 174 * scale);

            // SaveWindow0: top border, parchment list background (kuang12 is
            // authored as a 106 px tile), bottom border and the ornament
            // strip below it.
            AddDialogImage("SaveWindowshang", 0, 0, 640, 38);
            const int tileHeight = 106;
            for (int tile = 0; tile * tileHeight < 388; tile++)
            {
                int y = tile * tileHeight;
                int height = Math.Min(tileHeight, 388 - y);
                string id = $"load_bg_{tile}";
                usedImages.Add(new Pal4MenuImagePlacement(id, "kuang20", "kuang12",
                    Sx(80), Sy(96 + y), 639 * scale, height * scale,
                    0, 375, 639, height));
                children.Add(Element("image", id, "top_left",
                    Sx(80), Sy(96 + y), 639 * scale, height * scale, zorder: 0));
            }

            AddDialogImage("SaveWindowxia", 0, 426, 640, 12);
            AddDialogImage("SaveWindow2", 13, 438, 613, 17);

            // Tab strip separators from the gy0 imageset.
            AddDialogImage("anniushangtiao", 1, 451, 639, 7);
            AddDialogImage("anniuxiatiao", 1, 501, 639, 7);

            // Ten save rows inside the MultiColumnList rectangle.
            var rows = new List<Pal4LoadRowPlacement>(RowsPerPage);
            for (int slot = 0; slot < RowsPerPage; slot++)
            {
                double rowY = ListTop + slot * RowHeight;
                string suffix = slot.ToString(System.Globalization.CultureInfo.InvariantCulture);
                double rowScreenY = Sy(rowY);
                double rowScreenX = Sx(DialogLeft);
                double rowScreenWidth = 636 * scale;
                double rowScreenHeight = RowHeight * scale;

                double thumbHeight = 31 * scale;
                double thumbWidth = 40.5 * scale;
                double thumbX = Sx(DialogLeft + 5);
                double thumbY = rowScreenY + (rowScreenHeight - thumbHeight) / 2;
                double textX = Sx(DialogLeft + 52);
                double textWidth = 578 * scale;

                var row = new Pal4LoadRowPlacement(
                    Slot: slot,
                    ButtonId: "load_row_" + suffix,
                    NameId: "load_name_" + suffix,
                    InfoId: "load_info_" + suffix,
                    ThumbId: "load_thumb_" + suffix,
                    X: rowScreenX, Y: rowScreenY,
                    Width: rowScreenWidth, Height: rowScreenHeight,
                    ThumbX: thumbX, ThumbY: thumbY,
                    ThumbWidth: thumbWidth, ThumbHeight: thumbHeight,
                    NameX: textX, NameY: rowScreenY + 2 * scale,
                    NameWidth: textWidth, NameHeight: 20 * scale,
                    InfoX: textX, InfoY: rowScreenY + 19.5 * scale,
                    InfoWidth: textWidth, InfoHeight: 16 * scale);
                rows.Add(row);

                // Row thumbnail (filled with save/N.png at runtime).
                children.Add(Element("image", row.ThumbId, "top_left",
                    row.ThumbX, row.ThumbY, row.ThumbWidth, row.ThumbHeight, zorder: 1));
                children.Add(Element("text", row.NameId, "top_left",
                    row.NameX, row.NameY, row.NameWidth, row.NameHeight, zorder: 2,
                    fontSize: Math.Max(10, 16 * scale), align: "left",
                    color: new JsonArray(0.10, 0.16, 0.30, 1)));
                children.Add(Element("text", row.InfoId, "top_left",
                    row.InfoX, row.InfoY, row.InfoWidth, row.InfoHeight, zorder: 2,
                    fontSize: Math.Max(9, 12 * scale), align: "left",
                    color: new JsonArray(0.28, 0.36, 0.50, 1)));
                children.Add(new JsonObject
                {
                    ["type"] = "button",
                    ["id"] = row.ButtonId,
                    ["anchor"] = "top_left",
                    ["position"] = new JsonArray(row.X, row.Y),
                    ["size"] = new JsonArray(row.Width, row.Height),
                    ["text"] = "",
                    ["fontSize"] = Math.Max(10, 12 * scale),
                    ["normalColor"] = new JsonArray(1, 1, 1, 0),
                    ["hoverColor"] = new JsonArray(0.55, 0.75, 1, 0.18),
                    ["pressedColor"] = new JsonArray(0.30, 0.50, 0.85, 0.32),
                    ["zorder"] = 4,
                });

                // Subtle separator between consecutive rows.
                if (slot + 1 < RowsPerPage)
                {
                    children.Add(new JsonObject
                    {
                        ["type"] = "border",
                        ["id"] = "load_sep_" + suffix,
                        ["anchor"] = "top_left",
                        ["position"] = new JsonArray(Sx(DialogLeft + 6),
                            Sy(rowY + RowHeight) - Math.Max(1, scale)),
                        ["size"] = new JsonArray(624 * scale, Math.Max(1, scale)),
                        ["color"] = new JsonArray(0.40, 0.55, 0.70, 0.30),
                        ["zorder"] = 1,
                    });
                }
            }

            JsonObject empty = Element("text", "load_empty", "top_left",
                Sx(DialogLeft), Sy(ListTop + 150), 636 * scale, 40 * scale, zorder: 3,
                fontSize: Math.Max(11, 18 * scale), align: "center",
                color: new JsonArray(0.20, 0.28, 0.42, 1));
            empty["text"] = "";
            children.Add(empty);

            JsonObject error = Element("text", "load_error", "top_left",
                Sx(DialogLeft), Sy(ListTop + 320), 636 * scale, 60 * scale, zorder: 6,
                fontSize: Math.Max(10, 14 * scale), align: "center",
                color: new JsonArray(0.55, 0.16, 0.12, 1));
            error["text"] = "";
            error["wrap"] = true;
            children.Add(error);

            // Original buttons: BtnClose and the ten page tabs, with their
            // normal/hover/pressed atlas slices.
            var buttons = new List<Pal4MenuButtonPlacement>();
            foreach (Pal4MenuButtonPlacement button in source.Buttons)
            {
                if (string.Equals(button.Id, "BtnClose", StringComparison.OrdinalIgnoreCase))
                {
                    JsonObject element = Element("button", "BtnClose", "bottom_right",
                        -6 * scale, -5 * scale, 40 * scale, 40 * scale, zorder: 5);
                    element["text"] = "";
                    element["fontSize"] = Math.Max(10, 14 * scale);
                    element["zorder"] = 5;
                    children.Add(element);
                    buttons.Add(button);
                }
                else if (button.Id.StartsWith("BtnLoad", StringComparison.OrdinalIgnoreCase))
                {
                    double x = Sx(button.X);
                    double y = Sy(button.Y);
                    JsonObject element = Element("button", button.Id, "top_left",
                        x, y, button.Width * scale, button.Height * scale, zorder: 5);
                    element["text"] = button.Text ?? string.Empty;
                    element["fontSize"] = Math.Max(8, 11 * scale);
                    element["color"] = new JsonArray(0.06, 0.10, 0.20, 1);
                    element["zorder"] = 5;
                    children.Add(element);
                    buttons.Add(button);
                }
            }

            var json = new JsonObject
            {
                ["keyActions"] = new JsonObject { ["Escape"] = "BtnClose" },
                ["root"] = new JsonObject { ["type"] = "canvas", ["children"] = children },
            };

            return new Pal4LoadMenuLayout(json.ToJsonString(), usedImages, buttons,
                source.AtlasPaths, rows, scale, dialogX, dialogY);

            void AddFrameImage(string id, string anchor, double x, double y, double width, double height)
            {
                Pal4MenuImagePlacement image = source.Images.First(item =>
                    string.Equals(item.ElementId, id, StringComparison.OrdinalIgnoreCase));
                usedImages.Add(image);
                children.Add(Element("image", id, anchor, x, y, width, height, zorder: 1));
            }

            void AddDialogImage(string id, double logicalX, double logicalY, double width, double height)
            {
                Pal4MenuImagePlacement image = source.Images.First(item =>
                    string.Equals(item.ElementId, id, StringComparison.OrdinalIgnoreCase));
                usedImages.Add(image);
                children.Add(Element("image", id, "top_left",
                    Sx(DialogLeft + logicalX), Sy(DialogTop + logicalY),
                    width * scale, height * scale, zorder: 1));
            }
        }

        private static JsonObject Element(string type, string id, string anchor,
            double x, double y, double width, double height, int zorder,
            double? fontSize = null, string? align = null, JsonArray? color = null)
        {
            var element = new JsonObject
            {
                ["type"] = type,
                ["id"] = id,
                ["anchor"] = anchor,
                ["position"] = new JsonArray(x, y),
                ["size"] = new JsonArray(width, height),
                ["zorder"] = zorder,
            };
            if (fontSize is { } size) element["fontSize"] = size;
            if (align != null) element["align"] = align;
            if (color != null) element["color"] = color;
            return element;
        }
    }
}
