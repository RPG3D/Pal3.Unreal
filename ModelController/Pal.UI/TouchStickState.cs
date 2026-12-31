using System.Numerics;

namespace Pal.UI;

/// <summary>One floating stick. Input is zone-relative, positive Y up; hiding the art never cancels input.</summary>
public sealed class TouchStickState
{
    public const float Diameter = 320;
    private const float Range = 180;
    private int? _pointer;
    public bool Active => _pointer.HasValue;
    public Vector2 Center { get; private set; }
    public Vector2 Displacement { get; private set; }
    public Vector2 Value => Displacement / Range;

    public bool Poll(int finger, Vector2 point, bool justPressed)
    {
        if (!float.IsFinite(point.LengthSquared())) return false;
        bool startsHere = justPressed && MathF.Abs(point.X) <= Diameter * 0.75f &&
            MathF.Abs(point.Y) <= Diameter * 0.5f;
        if (!Active && startsHere)
        {
            _pointer = finger;
            Center = point;
        }
        if (_pointer == finger)
        {
            var delta = point - Center;
            float length = delta.Length();
            Displacement = length > Range ? delta * (Range / length) : delta;
        }
        return startsHere;
    }

    public void Release(int finger)
    {
        if (_pointer == finger) Cancel();
    }

    public void Cancel()
    {
        _pointer = null;
        Center = Displacement = default;
    }
}
