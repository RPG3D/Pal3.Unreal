using UnrealSharp;
using UnrealSharp.Engine;
using UnrealSharp.InputCore;

namespace ManagedSharpDemo;

internal static class DialogInput
{
    public static bool ConsumeTap(DialogView? view) =>
        view != null && view.Widget.ConsumeClickedButton(out var id) &&
        string.Equals(id.ToString(), "dialog_advance_area", StringComparison.OrdinalIgnoreCase);

    // Drain clicks even when paused so a click on an old line can't advance the next one.
    public static bool Consume(DialogView? view, bool enabled, bool movie = false)
    {
        bool clicked = ConsumeTap(view);
        var widget = view?.Widget;
        if (!enabled && !movie) return false;
        if (enabled && clicked) return true;
        if (UGameplayStatics.GetPlayerController(0) is not { } controller) return false;
        if (controller.WasInputKeyJustPressed(Keys.SpaceBar) ||
            controller.WasInputKeyJustPressed(Keys.Enter) ||
            controller.WasInputKeyJustPressed(Keys.Gamepad_FaceButton_Bottom)) return true;

        // Within the button Slate (or the embedded PIE fallback) owns the click.
        // Handling the same pointer on press and release could skip the next line.
        if (!controller.WasInputKeyJustPressed(Keys.LeftMouseButton)) return false;
        return movie || widget == null || !controller.GetMousePosition(out float x, out float y) ||
            !widget.TryGetElementViewportRect("dialog_advance_area", out var pos, out var size) ||
            x < pos.X || y < pos.Y || x >= pos.X + size.X || y >= pos.Y + size.Y;
    }
}
