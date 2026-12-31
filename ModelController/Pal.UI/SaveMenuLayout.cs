using System.Text.Json;

namespace ManagedSharpDemo;

/// <summary>
/// Builds the unified save/load screen (PAL3-style): one scrollable slot list
/// with the selected slot's actions on the right. Slot 0 is the auto save.
/// </summary>
public static class SaveMenuLayout
{
    private const int RowHeight = 128;
    private const int RowSpacing = 140;
    private const int SlotWidth = 1000;
    private const int ActionX = SlotWidth + 76;
    private const int ActionWidth = 368;
    private const int PanelWidth = ActionX + ActionWidth + 36;
    private static readonly double[] LabelColor = [0.96, 0.89, 0.74, 1];
    private static readonly double[] ButtonColor = [0.11, 0.22, 0.29, 1];

    public static string Build(double viewportWidth, double viewportHeight, int manualSlots)
    {
        // Fit the larger design to small PIE/phone viewports. Bake font sizes
        // into JSON instead of render-scaling the text (which blurs glyphs).
        double scale = Math.Clamp(Math.Min((viewportWidth - 48) / PanelWidth,
            (viewportHeight - 32) / 820), 0.25, 1.045);
        double[] Size(double x, double y) => [x * scale, y * scale];
        int Font(int size) => Math.Max(12, (int)Math.Round((size + 1) * Math.Min(1, scale)));
        object Text(string id, string text, int x, int y, int width, int height, int fontSize) => new
        {
            type = "text", id, text, fontSize = Font(fontSize), align = "left", wrap = true,
            color = LabelColor, position = Size(x, y), size = Size(width, height),
        };
        object Button(string id, int x, int y, int width, string text = "", int height = 70,
            int font = 30, bool row = false) => new
        {
            type = "button", id, text, fontSize = Font(font), align = row ? "left" : "center",
            wrap = row, position = Size(x, y), size = Size(width, height), normalColor = ButtonColor,
        };
        if (manualSlots < 0 || manualSlots == int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(manualSlots));

        return JsonSerializer.Serialize(new
        {
            keyActions = new { Escape = "save_close" },
            lists = new
            {
                save_slots = new
                {
                    stride = RowSpacing * scale,
                    row = Button("", 0, 0, SlotWidth, height: RowHeight, row: true)
                }
            },
            touchScroll = new
            {
                target = "save_slots",
                rowPrefix = "slot_",
                rowSpacing = RowSpacing * scale,
                // The touch hit test uses the real row band, not the spacing;
                // taps in the gap between rows select nothing.
                rowHeight = RowHeight * scale,
                rowCount = manualSlots + 1,
            },
            root = new
            {
                type = "canvas",
                children = new object[]
                {
                    new
                    {
                        type = "border", anchor = "center", size = Size(PanelWidth, 820),
                        color = new[] { 0.035, 0.055, 0.075, 0.98 },
                        child = new
                        {
                            type = "canvas",
                            children = new object[]
                            {
                                Text("saves_title", "存档与读档", 32, 22, PanelWidth - 64, 60, 42),
                                new
                                {
                                    type = "scrollbox", id = "save_slots", position = Size(32, 102),
                                    size = Size(SlotWidth + 24, 596), scrollbar = true, scrollbarThickness = 14 * scale,
                                },
                                Text("selected_slot_title", "", ActionX, 108, ActionWidth, 58, 36),
                                Text("selected_slot_status", "", ActionX, 174, ActionWidth, 180, 24),
                                Button("load_selected", ActionX, 374, ActionWidth, "读取存档"),
                                Button("save_selected", ActionX, 460, ActionWidth, "写入存档"),
                                Text("save_hint", "进入游戏后可存档", ActionX, 460, ActionWidth, 70, 28),
                                Button("saves_original", ActionX, 546, ActionWidth, "原版存档"),
                                Button("save_scroll_up", ActionX, 634, 176, "列表上翻", 56, 24),
                                Button("save_scroll_down", ActionX + 192, 634, 176, "列表下翻", 56, 24),
                                Text("menu_status", "", 32, 732, PanelWidth - 330, 64, 26),
                                Button("saves_back", PanelWidth - 256, 726, 220, "返回")
                            }
                        }
                    }
                }
            }
        });
    }

}
