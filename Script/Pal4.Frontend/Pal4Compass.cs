using UnrealSharp.CoreUObject;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.UMG;

namespace ManagedSharpDemo;

/// <summary>
/// PAL4 HUD compass (v1). A small rotating cardinal rose plus an 8-way
/// heading label. The caller supplies the heading in degrees from the
/// original minimap's north; the card places that heading under the top
/// pointer.
/// </summary>
internal sealed class Pal4Compass : IDisposable
{
    private const float OrbitRadius = 64f;
    private static readonly (string Id, float Degrees)[] Cardinal =
    {
        ("compass_n", 0f),
        ("compass_e", 90f),
        ("compass_s", 180f),
        ("compass_w", 270f),
    };
    private static readonly string[] Names =
    {
        "北", "东北", "东", "东南", "南", "西南", "西", "西北",
    };

    private readonly URuntimeJsonWidget _widget;
    private string _name = string.Empty;

    public Pal4Compass(string layoutPath)
    {
        _widget = URuntimeJsonWidgetLibrary.CreateJsonWidgetFromFile(layoutPath, 86, false)
            ?? throw new InvalidOperationException("compass layout failed to load");
        _widget.Visibility = ESlateVisibility.HitTestInvisible;
    }

    public void Update(float headingDegrees, bool visible)
    {
        ESlateVisibility visibility = visible ? ESlateVisibility.HitTestInvisible : ESlateVisibility.Collapsed;
        if (_widget.Visibility != visibility) _widget.Visibility = visibility;
        if (!visible) return;

        float heading = float.IsFinite(headingDegrees) ? headingDegrees % 360f : 0f;
        if (heading < 0f) heading += 360f;

        // Re-apply every frame: the JSON widget builds its Slate tree after
        // creation, which discards a render translation applied too early.
        float radians = heading * (MathF.PI / 180f);
        foreach ((string id, float degrees) in Cardinal)
        {
            float angle = degrees * (MathF.PI / 180f) - radians;
            _widget.SetElementRenderTranslation(id, new FVector2D(
                MathF.Sin(angle) * OrbitRadius,
                -MathF.Cos(angle) * OrbitRadius));
        }

        // 8-way label only changes every 45 degrees, so text updates stay rare.
        int index = (int)MathF.Floor((heading + 22.5f) / 45f) % 8;
        string name = Names[index];
        if (!string.Equals(name, _name, StringComparison.Ordinal))
        {
            _name = name;
            _widget.SetElementText("compass_heading", name);
        }
    }

    public void Dispose() => URuntimeJsonWidgetLibrary.RemoveJsonWidget(_widget);
}
