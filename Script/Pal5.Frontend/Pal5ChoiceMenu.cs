namespace ManagedSharpDemo;

using System.Text.Json.Nodes;
using Pal5.Core.Game;
using UnrealSharp;
using UnrealSharp.Core;
using UnrealSharp.CoreUObject;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.Engine;
using UnrealSharp.InputCore;
using UnrealSharp.UMG;

/// <summary>Retail bottom dialogue strip with larger, separated touch targets.</summary>
internal sealed class Pal5ChoiceMenu : IDisposable
{
    private const float LogicalWidth = 1280f;

    private readonly FName[] _buttons;
    private bool _touchReady;
    private int _pressed = -1;

    private Pal5ChoiceMenu(URuntimeJsonWidget widget, int count)
    {
        Widget = widget;
        _buttons = Enumerable.Range(0, count).Select(i => new FName(ButtonId(i))).ToArray();
    }

    private static string ButtonId(int i) => $"pal5_dialog_option_{i}";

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
                ["position"] = new JsonArray(260f * scale, 14f * scale),
                ["size"] = new JsonArray(760f * scale, 38f * scale),
                ["text"] = choice.Prompt,
                ["fontSize"] = MathF.Max(14f, 23f * scale),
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
                ["id"] = ButtonId(i),
                ["anchor"] = "top_left",
                ["position"] = new JsonArray(260f * scale, (60f + 76f * i) * scale),
                ["size"] = new JsonArray(760f * scale, 62f * scale),
                ["text"] = choice.Options[i],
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
                        ["size"] = new JsonArray(LogicalWidth * scale, (68f + 76f * count) * scale),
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
        return widget == null ? null : new Pal5ChoiceMenu(widget, count);
    }

    public bool TryOption(FName id, out int index)
    {
        // A cooked FName can return a different display case. Compare the
        // actual name and number rather than parsing a case-sensitive prefix.
        for (int i = 0; i < _buttons.Length; i++)
        {
            if (id.CompareTo(_buttons[i]) != 0) continue;
            index = i;
            return true;
        }
        index = -1;
        return false;
    }

    public bool ConsumeClicked(out int index)
    {
        index = -1;
        if (Widget.ConsumeClickedButton(out var id) && TryOption(id, out index)) return true;
        // Some mobile viewports consume the pointer before Slate emits
        // OnClicked. Accept only a fresh press and release on the same row.
        if (UGameplayStatics.PlatformName is not ("Android" or "IOS") ||
            UGameplayStatics.GetPlayerController(0) is not { } pc) return false;
        pc.GetInputTouchState(ETouchIndex.Touch1, out float x, out float y, out bool down);
        if (!down)
        {
            _touchReady = true;
            index = _pressed;
            _pressed = -1;
            return index >= 0;
        }
        if (!_touchReady && _pressed < 0) return false;
        int row = -1;
        for (int i = 0; i < _buttons.Length; i++)
            if (Widget.TryGetElementViewportRect(ButtonId(i), out var origin, out var size) &&
                x >= origin.X && x < origin.X + size.X && y >= origin.Y && y < origin.Y + size.Y)
            {
                row = i;
                break;
            }
        if (_touchReady || row != _pressed) _pressed = _touchReady ? row : -1;
        _touchReady = false;
        return false;
    }

    public void Dispose() => URuntimeJsonWidgetLibrary.RemoveJsonWidget(Widget);
}
