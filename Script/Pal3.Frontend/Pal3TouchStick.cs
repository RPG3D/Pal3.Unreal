using UnityEngine;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.InputCore;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.UMG;

namespace ManagedSharpDemo;

internal sealed class Pal3TouchStick : IDisposable
{
    private const float BaseDiameter = 320f; // Slate units in Pal3TouchStick.json
    private readonly Stick _movement = new("stick_base", "stick_float", "stick_thumb");
    private readonly Stick _camera = new("camera_base", "camera_float", "camera_thumb");
    private URuntimeJsonWidget? _widget;
    private bool _visible;
    private bool _cameraVisible;
    private bool _hidden;
    private int _pressedPointers;

    public static bool IsSupported { get; } = UGameplayStatics.PlatformName is "Android" or "IOS" ||
            Environment.GetEnvironmentVariable("PAL3_TOUCH_STICK") == "1";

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

    /// <summary>Legacy start-menu toggle; same state as <see cref="Hidden"/>.</summary>
    public bool FullyTransparent
    {
        get => Hidden;
        set => Hidden = value;
    }

    public (Vector2 Movement, float CameraX) Tick(APlayerController pc, bool enabled, bool cameraEnabled)
    {
        if (!IsSupported) return default;
        if (enabled && _widget == null)
        {
            _widget = Pal3UiLayout.Create("Pal3TouchStick", 60);
            if (_widget != null)
            {
                _movement.ResetVisualState();
                _camera.ResetVisualState();
                _widget.RenderOpacity = _hidden ? 0f : 1f;
                SetCameraVisible(cameraEnabled);
            }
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
        return (_movement.Value, _camera.Value.x);
    }

    private void SetCameraVisible(bool visible)
    {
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
    /// PAL4-style floating-origin stick: the 320-unit base rect is the
    /// activation zone, while a small ring and dot move under the finger on
    /// each press. Drag distance keeps the original 180-unit full-speed range.
    /// </summary>
    private sealed class Stick(string zoneId, string floatId, string thumbId)
    {
        private const float MovementRange = BaseDiameter * (90f / 160f);
        // The visible base is 320 units, but thumb travel on phones works best
        // with a wider activation band: allow a horizontal 480-unit rectangle.
        private const float ActivationHalfWidth = BaseDiameter * 0.75f;
        private FVector2D _zoneOrigin;
        private FVector2D _zoneSize;
        private Vector2 _float;
        private Vector2 _thumb;
        private bool _canDrag;
        private bool _shown = true;
        private int? _pointer;
        private Vector2 _center;

        public Vector2 Value { get; private set; }

        private Vector2 Displacement { get; set; }

        public void ReadGeometry(URuntimeJsonWidget? widget, bool enabled)
        {
            _canDrag = enabled && widget != null &&
                widget.TryGetElementViewportRect(zoneId, out _zoneOrigin, out _zoneSize);
            if (!_canDrag) CancelInteraction();
        }

        public bool Poll(int finger, float x, float y, bool justPressed)
        {
            if (!_canDrag) return false;

            // Map viewport pixels to the stick's UI units, with Y pointing up.
            var point = new Vector2(
                (float)((x - _zoneOrigin.X) / _zoneSize.X - 0.5) * BaseDiameter,
                (float)(0.5 - (y - _zoneOrigin.Y) / _zoneSize.Y) * BaseDiameter);
            bool startsHere = justPressed &&
                Mathf.Abs(point.x) <= ActivationHalfWidth &&
                Mathf.Abs(point.y) <= BaseDiameter * 0.5f;
            if (startsHere) Begin(finger, point);
            Move(finger, point);
            return startsHere;
        }

        private void Begin(int finger, Vector2 point)
        {
            if (_pointer != null) return;
            _pointer = finger;
            // The press point becomes the new center of the ring.
            _center = point;
        }

        private void Move(int finger, Vector2 point)
        {
            if (_pointer != finger) return;

            Vector2 delta = point - _center;
            float length = delta.magnitude;
            if (length > MovementRange) delta *= MovementRange / length;
            Displacement = delta;
            Value = delta / MovementRange;
        }

        public void EndInteraction(int finger)
        {
            if (_pointer == finger) CancelInteraction();
        }

        public void CancelInteraction()
        {
            _pointer = null;
            Displacement = Vector2.zero;
            Value = Vector2.zero;
            _center = Vector2.zero;
        }

        public void ResetVisualState()
        {
            _shown = true;
            _float = Vector2.zero;
            _thumb = Vector2.zero;
        }

        public void UpdateVisuals(URuntimeJsonWidget? widget)
        {
            if (widget == null) return;

            bool active = _pointer != null;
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

            if (_center != _float)
            {
                widget.SetElementRenderTranslation(floatId, new FVector2D(_center.x, -_center.y));
                _float = _center;
            }

            Vector2 thumb = _center + Displacement;
            if (thumb != _thumb)
            {
                widget.SetElementRenderTranslation(thumbId, new FVector2D(thumb.x, -thumb.y));
                _thumb = thumb;
            }
        }

        private static void ResetTranslation(URuntimeJsonWidget widget, string elementId, ref Vector2 current)
        {
            if (current == Vector2.zero) return;
            widget.SetElementRenderTranslation(elementId, new FVector2D(0, 0));
            current = Vector2.zero;
        }
    }
}
