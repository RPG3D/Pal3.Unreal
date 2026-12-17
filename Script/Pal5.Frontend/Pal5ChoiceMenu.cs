namespace ManagedSharpDemo;

using Pal.UI;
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
    private readonly FName[] _buttons;
    private bool _touchReady;
    private int _pressed = -1;

    private Pal5ChoiceMenu(URuntimeJsonWidget widget, Pal5ChoiceState choice)
    {
        Widget = widget;
        Choice = choice;
        _buttons = Enumerable.Range(0, choice.Options.Count).Select(i => new FName(Pal5ChoiceLayout.ButtonId(i))).ToArray();
    }

    public URuntimeJsonWidget Widget { get; }
    public Pal5ChoiceState Choice { get; }

    public static Pal5ChoiceMenu? Create(Pal5ChoiceState choice)
    {
        double viewportScale = Math.Max(0.001, UWidgetLayoutLibrary.ViewportScale);
        var size = UWidgetLayoutLibrary.ViewportSize;
        string layout = Pal5ChoiceLayout.Build(choice.Prompt, choice.Options,
            size.X / viewportScale, size.Y / viewportScale);
        var widget = URuntimeJsonWidgetLibrary.CreateJsonWidget(layout, 130);
        return widget == null ? null : new Pal5ChoiceMenu(widget, choice);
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
            if (Widget.TryGetElementViewportRect(Pal5ChoiceLayout.ButtonId(i), out var origin, out var size) &&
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
