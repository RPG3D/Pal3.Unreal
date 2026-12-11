namespace ManagedSharpDemo;

using System.Text.Json.Nodes;
using Pal5.Core.Game;
using UnrealSharp;
using UnrealSharp.Core;
using UnrealSharp.CoreUObject;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.UMG;

/// <summary>
/// Interactive PAL5 dialogue choice. Geometry mirrors
/// <c>UI/DialogChoose1280.xml</c>: a 1280x150 strip at the bottom, prompt at
/// y=894 and up to three 550x30 option buttons at y=926/958/990.
/// </summary>
internal sealed class Pal5ChoiceMenu : IDisposable
{
    private const float LogicalWidth = 1280f;

    private Pal5ChoiceMenu(URuntimeJsonWidget widget) => Widget = widget;

    public URuntimeJsonWidget Widget { get; }

    public static Pal5ChoiceMenu? Create(Pal5ChoiceState choice, double viewportWidth)
    {
        double viewportScale = Math.Max(0.001, UWidgetLayoutLibrary.ViewportScale);
        float scale = Math.Clamp((float)(viewportWidth / viewportScale) / LogicalWidth, 0.5f, 2f);
        var children = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "text",
                ["id"] = "choice_prompt",
                ["anchor"] = "top_left",
                ["position"] = new JsonArray(365f * scale, 14f * scale),
                ["size"] = new JsonArray(550f * scale, 34f * scale),
                ["text"] = choice.Prompt,
                ["fontSize"] = MathF.Max(14f, 22f * scale),
                ["align"] = "left",
                ["color"] = new JsonArray(0.95, 0.85, 0.62, 1),
            },
        };

        int count = Math.Min(3, choice.Options.Count);
        for (int i = 0; i < count; i++)
        {
            children.Add(new JsonObject
            {
                ["type"] = "button",
                ["id"] = "choice_" + i,
                ["anchor"] = "top_left",
                ["position"] = new JsonArray(365f * scale, (52f + 40f * i) * scale),
                ["size"] = new JsonArray(550f * scale, 36f * scale),
                ["text"] = choice.Options[i],
                ["fontSize"] = MathF.Max(14f, 20f * scale),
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
                        ["size"] = new JsonArray(LogicalWidth * scale, 176f * scale),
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

        URuntimeJsonWidget? widget = URuntimeJsonWidgetLibrary.CreateJsonWidget(
            document.ToJsonString(), 130);
        return widget == null ? null : new Pal5ChoiceMenu(widget);
    }

    public bool ConsumeClicked(out int index)
    {
        if (Widget.ConsumeClickedButton(out FName id))
        {
            string name = id.ToString();
            if (name.StartsWith("choice_", StringComparison.Ordinal) &&
                int.TryParse(name.AsSpan("choice_".Length), out index))
            {
                return true;
            }
        }

        index = -1;
        return false;
    }

    public void Dispose() => URuntimeJsonWidgetLibrary.RemoveJsonWidget(Widget);
}
