using Pal4.Core.Archive;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeWidgetLayout;

namespace ManagedSharpDemo;

/// <summary>
/// Original PAL4 jump feedback: the three-frame yellow arrow above the head
/// (gy0:tiaoyuetishi1..3) and the charge bar from layouts/JumpHintWindow.xml.
/// Display-only, so it never takes input away from the touch controls.
/// </summary>
internal sealed class Pal4JumpHint : IDisposable
{
    private const string LayoutPath = "Script/Pal4.Frontend/Layouts/Pal4JumpHint.json";
    private const float BarWidth = 262f;

    private static readonly (int X, int Y, int W, int H)[] ArrowRects =
    [
        (714, 528, 56, 42),
        (968, 809, 56, 42),
        (967, 910, 56, 42),
    ];

    private static readonly float[] ArrowDurations = [0.2f, 0.2f, 0.4f];

    private readonly URuntimeJsonWidget _widget;
    private readonly UTexture2D _hudAtlas;
    private readonly UTexture2D _barAtlas;
    private int _arrowFrame;
    private float _arrowTimer;
    private bool _arrowVisible;
    private bool _barVisible;

    private Pal4JumpHint(URuntimeJsonWidget widget, UTexture2D hudAtlas, UTexture2D barAtlas)
    {
        _widget = widget;
        _hudAtlas = hudAtlas;
        _barAtlas = barAtlas;

        // RuntimeWidgetLayout creates every element visible. Hide the charge
        // bar and arrow up front: the caches below start at false, so a later
        // SetBar/SetArrow(false) would compare equal and skip the hide,
        // leaving the bar permanently on screen.
        _widget.SetElementVisible("jump_bar_frame", false);
        _widget.SetElementVisible("jump_bar_fill", false);
        _widget.SetElementVisible("jump_bar_mask", false);
        _widget.SetElementVisible("jump_arrow", false);
    }

    public static Pal4JumpHint? TryCreate(string? dataRoot)
    {
        if (string.IsNullOrWhiteSpace(dataRoot)) return null;
        string uiPath = Path.Combine(dataRoot, "ui.cpk");
        if (!File.Exists(uiPath)) return null;

        Pal4CpkArchive? archive = null;
        try
        {
            archive = Pal4CpkArchive.Open(uiPath);
            UTexture2D? barAtlas = LoadAtlas(archive, "zhujiemian0.png");
            UTexture2D? hudAtlas = LoadAtlas(archive, "gy0.png");
            if (barAtlas == null || hudAtlas == null)
            {
                archive.Dispose();
                return null;
            }

            URuntimeJsonWidget? widget = URuntimeJsonWidgetLibrary.CreateJsonWidgetFromFile(
                LayoutPath, 140, false);
            if (widget == null)
            {
                archive.Dispose();
                return null;
            }

            var hint = new Pal4JumpHint(widget, hudAtlas, barAtlas);
            hint.ApplyImage("jump_bar_frame", barAtlas, 289, 259, 296, 23);
            hint.ApplyImage("jump_bar_fill", barAtlas, 136, 716, 262, 16);
            hint.ApplyImage("jump_bar_mask", barAtlas, 1017, 20, 7, 7);
            hint.ApplyArrowFrame(0);
            hint.SetBar(false, 0);
            hint.SetArrow(false);
            archive.Dispose();
            return hint;
        }
        catch (Exception error)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning(
                "Pal4", "[pal4] jump hint unavailable: " + error.Message);
            archive?.Dispose();
            return null;
        }
    }

    private static UTexture2D? LoadAtlas(Pal4CpkArchive archive, string fileName)
    {
        Pal4CpkEntry? entry = archive.FindByPath("imagesets/" + fileName) ?? archive.Find(fileName);
        return entry == null ? null : RenderingLibrary.ImportBufferAsTexture2D(archive.ReadAllBytes(entry));
    }

    private void ApplyImage(string id, UTexture2D texture, int x, int y, int w, int h)
    {
        float u0 = x / (float)texture.SizeX;
        float v0 = y / (float)texture.SizeY;
        float u1 = (x + w) / (float)texture.SizeX;
        float v1 = (y + h) / (float)texture.SizeY;
        _widget.SetElementImage(id, texture, u0, v0, u1, v1);
    }

    private void ApplyArrowFrame(int index)
    {
        (int x, int y, int w, int h) = ArrowRects[Math.Clamp(index, 0, ArrowRects.Length - 1)];
        ApplyImage("jump_arrow", _hudAtlas, x, y, w, h);
    }

    public void SetBar(bool visible, float charge)
    {
        if (_barVisible != visible)
        {
            _widget.SetElementVisible("jump_bar_frame", visible);
            _widget.SetElementVisible("jump_bar_fill", visible);
            _widget.SetElementVisible("jump_bar_mask", visible);
            _barVisible = visible;
        }

        if (visible)
        {
            _widget.SetElementRenderTranslation("jump_bar_mask",
                new FVector2D(Math.Clamp(charge, 0f, 1f) * BarWidth, 0));
        }
    }

    public void SetArrow(bool visible)
    {
        if (_arrowVisible == visible) return;
        _widget.SetElementVisible("jump_arrow", visible);
        _arrowVisible = visible;
        if (visible)
        {
            _arrowFrame = 0;
            _arrowTimer = 0;
            ApplyArrowFrame(0);
        }
    }

    public void SetArrowScreenPosition(FVector2D screen)
    {
        _widget.SetElementRenderTranslation("jump_arrow", new FVector2D(screen.X - 28, screen.Y - 42));
    }

    public void Tick(float deltaTime)
    {
        if (!_arrowVisible) return;
        _arrowTimer += deltaTime;
        if (_arrowTimer < ArrowDurations[_arrowFrame]) return;
        _arrowTimer = 0;
        _arrowFrame = (_arrowFrame + 1) % ArrowRects.Length;
        ApplyArrowFrame(_arrowFrame);
    }

    public void Dispose()
    {
        if (_widget.IsValid()) URuntimeJsonWidgetLibrary.RemoveJsonWidget(_widget);
    }
}
