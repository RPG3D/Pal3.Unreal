using System.Numerics;
using Pal.UI;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.InputCore;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.UMG;

namespace ManagedSharpDemo;

/// <summary>
/// Shared on-screen movement/camera sticks. Touch devices get them automatically;
/// desktop builds can preview them with <c>PAL4_TOUCH_STICK=1</c>.
/// </summary>
internal sealed class PalTouchStick(string layoutPath = "Script/Pal4.Frontend/Layouts/Pal4TouchStick.json") : IDisposable
{
    private const float BaseDiameter = TouchStickState.Diameter; // Layout units in Pal4TouchStick.json
    private readonly Stick _movement = new("stick_base", "stick_float", "stick_thumb");
    private readonly Stick _camera = new("camera_base", "camera_float", "camera_thumb");
    private URuntimeJsonWidget? _widget;
    private bool _visible;
    private bool _cameraVisible;
    private bool _hidden = true;
    private int _pressedPointers;

    /// <summary>True while the movement stick widget is shown.</summary>
    public bool Visible => _visible;

    /// <summary>Hide both sticks everywhere (input still works).</summary>
    public bool Hidden
    {
        get => _hidden;
        set
        {
            _hidden = value;
            if (_widget != null) _widget.RenderOpacity = value ? 0f : 1f;
        }
    }

    public static bool IsSupported { get; } =
        UGameplayStatics.PlatformName is "Android" or "IOS" ||
        Environment.GetEnvironmentVariable("PAL3_TOUCH_STICK") == "1" ||
        Environment.GetEnvironmentVariable("PAL4_TOUCH_STICK") == "1";

    public (Vector2 Movement, float CameraX) Tick(APlayerController pc, bool enabled, bool cameraEnabled)
    {
        if (!IsSupported) return default;

        if (enabled && _widget == null)
        {
            _widget = URuntimeJsonWidgetLibrary.CreateJsonWidgetFromFile(layoutPath, 60, false);
            if (_widget == null) return default;
            _movement.ResetVisualState();
            _camera.ResetVisualState();
            _widget.RenderOpacity = _hidden ? 0f : 1f;
            SetCameraVisible(cameraEnabled);
        }

        if (_widget != null && _visible != enabled)
        {
            _widget.Visibility = enabled ? ESlateVisibility.HitTestInvisible : ESlateVisibility.Collapsed;
            _visible = enabled;
        }

        if (_widget != null && _cameraVisible != cameraEnabled) SetCameraVisible(cameraEnabled);
        _movement.ReadGeometry(_widget, enabled);
        _camera.ReadGeometry(_widget, cameraEnabled);

        // Remember held fingers even while hidden so a menu touch cannot start a drag.
        int pressedPointers = 0;
        for (int finger = (int)ETouchIndex.Touch1; finger <= (int)ETouchIndex.Touch10; finger++)
        {
            pc.GetInputTouchState((ETouchIndex)finger, out float x, out float y, out bool pressed);
            if (!pressed)
            {
                _movement.EndInteraction(finger);
                _camera.EndInteraction(finger);
                continue;
            }

            int mask = 1 << finger;
            pressedPointers |= mask;
            bool justPressed = (_pressedPointers & mask) == 0;
            if (!_movement.Poll(finger, x, y, justPressed)) _camera.Poll(finger, x, y, justPressed);
        }

        _pressedPointers = pressedPointers;

        _movement.UpdateVisuals(_widget);
        _camera.UpdateVisuals(_widget);
        return (_movement.Value, _camera.Value.X);
    }

    private void SetCameraVisible(bool visible)
    {
        // The base is a transparent hit zone; the floating ring is shown only
        // while a finger is down. Keep the label as the camera hint.
        _widget!.SetElementVisible("camera_base", visible);
        _cameraVisible = visible;
    }

    public void Dispose()
    {
        _movement.CancelInteraction();
        _camera.CancelInteraction();
        if (_widget != null) URuntimeJsonWidgetLibrary.RemoveJsonWidget(_widget);
        _widget = null;
    }

    /// <summary>
    /// Floating-origin stick: the 320-unit base rect stays the activation
    /// zone, while a small ring and dot move under the finger on each press.
    /// Drag distance keeps the original 180-unit full-speed range.
    /// </summary>
    private sealed class Stick(string zoneId, string floatId, string thumbId)
    {
        private readonly TouchStickState _state = new();
        private FVector2D _zoneOrigin;
        private FVector2D _zoneSize;
        private Vector2 _float;
        private Vector2 _thumb;
        private bool _canDrag;
        private bool _shown = true;
        public Vector2 Value => _state.Value;

        public void ReadGeometry(URuntimeJsonWidget? widget, bool enabled)
        {
            _canDrag = enabled && widget != null &&
                widget.TryGetElementViewportRect(zoneId, out _zoneOrigin, out _zoneSize) &&
                _zoneSize.X > 0 && _zoneSize.Y > 0;
            if (!_canDrag) CancelInteraction();
        }

        public bool Poll(int finger, float x, float y, bool justPressed)
        {
            if (!_canDrag) return false;

            // Map viewport pixels to the zone's UI units, with Y pointing up.
            var point = new Vector2(
                (float)((x - _zoneOrigin.X) / _zoneSize.X - 0.5) * BaseDiameter,
                (float)(0.5 - (y - _zoneOrigin.Y) / _zoneSize.Y) * BaseDiameter);
            return _state.Poll(finger, point, justPressed);
        }

        public void EndInteraction(int finger) => _state.Release(finger);
        public void CancelInteraction() => _state.Cancel();

        public void ResetVisualState()
        {
            _shown = true;
            _float = Vector2.Zero;
            _thumb = Vector2.Zero;
        }

        public void UpdateVisuals(URuntimeJsonWidget? widget)
        {
            if (widget == null) return;

            bool active = _state.Active;
            if (active != _shown)
            {
                widget.SetElementVisible(floatId, active);
                widget.SetElementVisible(thumbId, active);
                _shown = active;
                if (!active)
                {
                    ResetTranslation(widget, floatId, ref _float);
                    ResetTranslation(widget, thumbId, ref _thumb);
                    return;
                }
            }

            if (!active) return;

            if (_state.Center != _float)
            {
                widget.SetElementRenderTranslation(floatId, new FVector2D(_state.Center.X, -_state.Center.Y));
                _float = _state.Center;
            }

            Vector2 thumb = _state.Center + _state.Displacement;
            if (thumb != _thumb)
            {
                widget.SetElementRenderTranslation(thumbId, new FVector2D(thumb.X, -thumb.Y));
                _thumb = thumb;
            }
        }

        private static void ResetTranslation(URuntimeJsonWidget widget, string elementId, ref Vector2 current)
        {
            if (current == Vector2.Zero) return;
            widget.SetElementRenderTranslation(elementId, new FVector2D(0, 0));
            current = Vector2.Zero;
        }
    }
}
