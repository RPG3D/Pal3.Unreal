using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pal.UI;

public static class Pal3ChoiceLayout
{
    private const int MaxPageSize = 4;
    private const int PanelWidth = 840;
    private const int Inset = 24;
    private const int RowHeight = 84;
    private const int RowGap = 16;
    private const int PageButtonHeight = 64;
    // Dialog.json reserves 252 px plus a 24 px bottom margin.
    private const int DialogueOffset = 252 + 24 + RowGap;

    public static int PageSize(int choiceCount, double height, bool hasPrompt)
    {
        if (height <= 0 || !double.IsFinite(height)) return MaxPageSize;
        int bottomOffset = hasPrompt ? DialogueOffset : Inset;
        double available = height - bottomOffset - Inset * 2;
        int rows = Math.Clamp((int)(available / (RowHeight + RowGap)), 1, MaxPageSize);
        return choiceCount <= rows ? rows :
            Math.Clamp((int)((available - PageButtonHeight - RowGap) / (RowHeight + RowGap)), 1, rows);
    }

    public static string Build(IReadOnlyList<string> choices, int page, int pageSize, bool hasPrompt)
    {
        if (pageSize is < 1 or > MaxPageSize) throw new ArgumentOutOfRangeException(nameof(pageSize));
        if (page < 0 || (long)page * pageSize >= choices.Count) throw new ArgumentOutOfRangeException(nameof(page));
        int first = page * pageSize;
        int count = Math.Min(pageSize, choices.Count - first);
        var rows = new List<object>();
        for (int i = 0; i < count; i++)
        {
            int index = first + i;
            rows.Add(Button(index.ToString(), $"{index + 1}. {choices[index]}",
                Inset, Inset + i * (RowHeight + RowGap), PanelWidth - Inset * 2));
        }

        int height = Inset + count * (RowHeight + RowGap);
        if (choices.Count > pageSize)
        {
            const int pageButtonWidth = 164;
            if (page > 0) rows.Add(Button("previous", "上一页", Inset, height, pageButtonWidth, PageButtonHeight));
            if (first + count < choices.Count)
                rows.Add(Button("next", "下一页", PanelWidth - Inset - pageButtonWidth, height,
                    pageButtonWidth, PageButtonHeight));
            height += PageButtonHeight + RowGap;
        }

        return JsonSerializer.Serialize(new
        {
            root = new
            {
                type = "canvas",
                children = new[]
                {
                    new
                    {
                        type = "border", anchor = "bottom_center", size = new[] { PanelWidth, height },
                        position = new[] { 0, -(hasPrompt ? DialogueOffset : Inset) },
                        color = new[] { 0.035, 0.055, 0.075, 0.98 },
                        child = new { type = "canvas", children = rows }
                    }
                }
            }
        });
    }

    private static object Button(string id, string text, int x, int y, int width, int height = RowHeight) => new
    {
        type = "button", id, text, fontSize = 25, wrap = true,
        position = new[] { x, y }, size = new[] { width, height },
        normalColor = new[] { 0.11, 0.22, 0.29, 1.0 },
        hoverColor = new[] { 0.18, 0.36, 0.43, 1.0 }
    };
}

public static class Pal5ChoiceLayout
{
    private const float LogicalWidth = 1280f;
    public static string ButtonId(int i) => $"pal5_dialog_option_{i}";

    public static string Build(string prompt, IReadOnlyList<string> options, double width) =>
        Build(prompt, options, width, 0);

    public static string Build(string prompt, IReadOnlyList<string> options, double width, double height)
    {
        // PopoChoose can supply up to seven rows in the retail scripts.
        // Keep every original index and fit the strip on wide phone screens.
        float panelHeight = 68f + 76f * options.Count;
        float scale = Math.Clamp((float)width / LogicalWidth, 0.5f, 2f);
        if (height > 0) scale = Math.Min(scale, (float)height / panelHeight);
        var children = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "text",
                ["id"] = "choice_prompt",
                ["anchor"] = "top_left",
                ["position"] = new JsonArray(260f * scale, 14f * scale),
                ["size"] = new JsonArray(760f * scale, 38f * scale),
                ["text"] = prompt,
                ["fontSize"] = MathF.Max(14f, 23f * scale),
                ["align"] = "left",
                ["color"] = new JsonArray(0.95, 0.85, 0.62, 1),
            },
        };

        for (int i = 0; i < options.Count; i++)
        {
            children.Add(new JsonObject
            {
                ["type"] = "button",
                ["id"] = ButtonId(i),
                ["anchor"] = "top_left",
                ["position"] = new JsonArray(260f * scale, (60f + 76f * i) * scale),
                ["size"] = new JsonArray(760f * scale, 62f * scale),
                ["text"] = options[i],
                ["fontSize"] = MathF.Max(14f, 26f * scale),
                ["align"] = "left",
                ["color"] = new JsonArray(0.93, 0.93, 0.86, 1),
                ["normalColor"] = new JsonArray(0.07f, 0.13f, 0.13f, 0.94f),
                ["hoverColor"] = new JsonArray(0.16f, 0.34f, 0.30f, 0.97f),
                ["pressedColor"] = new JsonArray(0.24f, 0.48f, 0.40f, 1),
            });
        }

        var document = new JsonObject
        {
            ["root"] = new JsonObject
            {
                ["type"] = "canvas",
                ["children"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["type"] = "border",
                        ["id"] = "choice_panel",
                        ["anchor"] = "bottom_center",
                        ["position"] = new JsonArray(0, 0),
                        ["size"] = new JsonArray(LogicalWidth * scale, panelHeight * scale),
                        ["color"] = new JsonArray(0.04f, 0.05f, 0.045f, 0.93f),
                        ["child"] = new JsonObject
                        {
                            ["type"] = "canvas",
                            ["children"] = children,
                        },
                    },
                },
            },
        };

        return document.ToJsonString();
    }
}
