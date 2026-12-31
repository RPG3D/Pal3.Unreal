using PalUiFramework;
using UnrealSharp;
using UnrealSharp.Core;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.PalUnreal;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.UMG;

namespace PalUnreal.UI;

/// <summary>One shared UI document per UMG tree. The native builder retains Slate input,
/// localization, brush lifetimes and a fallback for native-only animation tracks.</summary>
public sealed partial class PalWidget : IUiSurface, IUiScrollTarget, IUiLayoutBackend, IUiTextMetrics, IUiThemeBackend, IUiListBackend
{
    // Only mounted flow and list pages need frame updates. The host samples
    // logical dimensions once, independent of each page's animation clock.
    private static readonly List<WeakReference<PalWidget>> ActivePages = new();

    private static System.Numerics.Vector2? Viewport()
    {
        var size = UWidgetLayoutLibrary.ViewportSize;
        double dpi = Math.Max(.001, UWidgetLayoutLibrary.ViewportScale);
        return size.X > 0 && size.Y > 0
            ? new System.Numerics.Vector2((float)(size.X / dpi), (float)(size.Y / dpi)) : null;
    }

    public static void UpdateViewport()
    {
        if (ActivePages.Count == 0 || Viewport() is not { } viewport) return;
        for (int i = ActivePages.Count - 1; i >= 0; --i)
        {
            if (!ActivePages[i].TryGetTarget(out var page) || !page.IsValid())
            {
                ActivePages.RemoveAt(i);
                continue;
            }
            page.Document.RequestLayout(viewport);
            page.Document.FlushLayout();
            foreach (var list in page.Document.Layout.Lists.Values)
                page.Document.ListScrolled(list.Id, page._widget.ReadListOffset(list.Id));
        }
    }

    void IUiLayoutBackend.ApplyLayout(in UiPlacement previous, in UiPlacement next)
    {
        if (!_widget.ApplyFlowSlot(next.Id, new FVector2D(next.Position.X, next.Position.Y),
                new FVector2D(next.Size.X, next.Size.Y), previous.FontSize == next.FontSize ? 0 : next.FontSize))
            throw new InvalidOperationException($"Missing UMG canvas slot for {next.Id}");
    }

    System.Numerics.Vector2 IUiTextMetrics.MeasureText(string id, int fontSize, float wrapWidth)
    {
        var result = _widget.MeasureLabel(id, fontSize, wrapWidth);
        return new System.Numerics.Vector2((float)result.X, (float)result.Y);
    }

    void IUiThemeBackend.ApplyPalette(string id, in UiPalette palette)
    {
        static FLinearColor Tint(System.Numerics.Vector4 c) => new() { R = c.X, G = c.Y, B = c.Z, A = c.W };
        if (!_widget.ApplyPalette(id, Tint(palette.Color), Tint(palette.Normal), Tint(palette.Hovered),
                Tint(palette.Pressed), Tint(palette.Disabled)))
            throw new InvalidOperationException($"Cannot apply palette to {id}");
    }

    private readonly URuntimeJsonWidget _widget;
    private readonly Dictionary<string, UWidget> _resolved = new();
    private bool _disposed;

    public UiDocument Document { get; }
    public float RenderOpacity { get => _widget.RenderOpacity; set => _widget.RenderOpacity = value; }
    public UWidgetTree WidgetTree => _widget.WidgetTree;
    public ESlateVisibility Visibility { get => _widget.Visibility; set => _widget.Visibility = value; }
    public bool IsValid() => !_disposed && _widget.IsValid();

    private PalWidget(URuntimeJsonWidget widget, UiLayout layout)
    {
        _widget = widget;
        Document = new UiDocument(layout, this);
        if (layout.MinimumSize.HasValue || layout.Lists.Count > 0) ActivePages.Add(new WeakReference<PalWidget>(this));
    }

    public static PalWidget Mount(string json, int zOrder, UiInteraction interaction)
    {
        var page = Mount(json, zOrder, interaction != UiInteraction.Passive)
            ?? throw new InvalidOperationException("Could not mount PalUI page");
        if (interaction == UiInteraction.Modal) page.Visibility = ESlateVisibility.Visible;
        return page;
    }

    public void EnsureScrollElementVisible(string scroll, string element)
    {
        if (Resolve(scroll) is UScrollBox box && Resolve(element) is { } child)
            box.ScrollWidgetIntoView(child, false);
    }

    public static PalWidget? CreateJsonWidgetFromFile(string path, int zOrder, bool interactive)
    {
        if (!UProjectFileLibrary.ReadText(Path.Combine(UProjectFileLibrary.ProjectDirectory, path), out string json))
            return null;
        return Mount(json, zOrder, interactive, path);
    }

    public static PalWidget? CreateJsonWidget(string json, int zOrder = 0) => Mount(json, zOrder, true);
    public static PalWidget? CreatePassiveJsonWidget(string json, int zOrder = 0) => Mount(json, zOrder, false);

    private static PalWidget? Mount(string json, int zOrder, bool interactive, string source = "generated layout")
    {
        // Preserve the nullable native factory contract so optional screens can use their fallback.
        UiLayout layout;
        try { layout = UiLayout.Parse(json, Viewport()); }
        catch (System.Text.Json.JsonException error)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("PalUI", $"{source}: {error.Message}");
            return null;
        }
        if (layout.IsResolved) json = layout.Source.GetRawText();
        var widget = interactive ? URuntimeJsonWidgetLibrary.CreateJsonWidget(json, zOrder)
                                 : URuntimeJsonWidgetLibrary.CreatePassiveJsonWidget(json, zOrder);
        return widget == null ? null : new PalWidget(widget, layout);
    }

    public static void RemoveJsonWidget(PalWidget? widget) => widget?.Dispose();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Document.Dispose();
        _resolved.Clear();
        if (_widget.IsValid()) URuntimeJsonWidgetLibrary.RemoveJsonWidget(_widget);
    }

    public bool SetElementText(string id, string text) => Document.SetText(id, text);
    public bool SetElementTextValue(string id, FText text)
    {
        Document.Invalidate(id, UiChannel.Text);
        bool applied = _widget.SetElementTextValue(id, text);
        if (applied) Document.InvalidateText(id);
        return applied;
    }

    public bool SetElementVisible(string id, bool visible) => Document.SetVisible(id, visible);
    public bool SetElementProgress(string id, float value) => Document.SetProgress(id, value);
    public bool SetElementRenderOpacity(string id, float value) => Document.SetOpacity(id, value);
    public bool SetElementRenderTranslation(string id, FVector2D delta) =>
        Document.Set(id, UiChannel.Translation, new UiValue((float)delta.X, (float)delta.Y));
    public bool TryGetElementViewportRect(string id, out FVector2D origin, out FVector2D size) =>
        _widget.TryGetElementViewportRect(id, out origin, out size);
    public bool SetElementImage(string id, UTexture2D? image, float u0 = 0, float v0 = 0, float u1 = 1, float v1 = 1) =>
        _widget.SetElementImage(id, image!, u0, v0, u1, v1);
    public bool SetElementButtonImage(string id, int state, UTexture2D image, float u0 = 0, float v0 = 0, float u1 = 1, float v1 = 1) =>
        _widget.SetElementButtonImage(id, state, image, u0, v0, u1, v1);
    public bool SetElementMaterial(string id, UMaterialInterface material)
    {
        return _widget.SetElementMaterial(id, material);
    }

    public bool SetSwitcherPage(string id, string page)
    {
        if (Resolve(id) is not UWidgetSwitcher switcher) return false;
        int before = switcher.ActiveWidgetIndex;
        if (!_widget.SetSwitcherPage(id, page)) return false;
        // Native switching clears its own FIFO. PumpInput may already have
        // forwarded older clicks to the document before the page changed.
        if (before != switcher.ActiveWidgetIndex) Document.ClearClicks();
        return true;
    }
    void IUiListBackend.SetListExtent(UiListLayout list, int count, float height)
    {
        if (!_widget.SetListExtent(list.Id, list.EndId, count, height))
            throw new InvalidOperationException($"Missing list extent for {list.Id}");
    }

    void IUiListBackend.SetListOffset(UiListLayout list, float offset) => _widget.SetListOffset(list.Id, offset);

    void IUiListBackend.BindListRow(UiListLayout list, string row, int index, float top, string action)
    {
        if (!_widget.BindListRow(list.Id, row, index, top, action))
            throw new InvalidOperationException($"Missing list row {row}");
    }

    public bool ScrollScrollBoxBy(string id, float delta) => _widget.ScrollScrollBoxBy(id, delta);
    public bool ResetScrollBox(string id) => _widget.ResetScrollBox(id);
    void IUiContainers.ScrollScrollBoxBy(string id, float delta) => ScrollScrollBoxBy(id, delta);
    void IUiContainers.ResetScrollBox(string id) => ResetScrollBox(id);
    public bool ConsumeClickedButton(out FName name) => _widget.ConsumeClickedButton(out name);

    public bool PlayJsonAnimation(FName name) =>
        Document.Animations.Play(name.ToString()) || _widget.PlayJsonAnimation(name);

    public bool IsJsonAnimationActive(FName name) =>
        Document.Animations.IsActive(name.ToString()) || _widget.IsJsonAnimationActive(name);

    // For host-specific styling and native extensions only. Resolve by layout id, never by child index.
    public T? Native<T>(string id) where T : UWidget => Resolve(id) as T;

    private UWidget? Resolve(string id)
    {
        if (_disposed || !_widget.IsValid()) return null;
        if (_resolved.TryGetValue(id, out var existing) && existing.IsValid()) return existing;
        var widget = _widget.ResolveElement(id);
        if (widget != null) _resolved[id] = widget;
        return widget;
    }

    bool IUiBackend.TryRead(string id, string property, out UiValue value)
    {
        value = default;
        var widget = Resolve(id);
        if (widget == null) return false;
        switch (property)
        {
            case UiChannel.Visible: value = new UiValue(widget.Visibility.ToString()); break;
            case UiChannel.Opacity: value = new UiValue(widget.RenderOpacity); break;
            case UiChannel.Angle: value = new UiValue(widget.RenderTransformAngle); break;
            case UiChannel.Scale: value = Pair(widget.Transform.Scale); break;
            case UiChannel.Translation: value = Pair(widget.Transform.Translation); break;
            case UiChannel.Pivot: value = Pair(widget.Pivot); break;
            case UiChannel.Shear: value = Pair(widget.Transform.Shear); break;
            case UiChannel.Color when widget is UImage image:
                var color = image.ColorAndOpacity;
                value = new UiValue(new System.Numerics.Vector4(color.R, color.G, color.B, color.A));
                break;
            case UiChannel.Progress when widget is UProgressBar bar: value = new UiValue(bar.Percent); break;
            case UiChannel.Fill when widget is UProgressBar progress:
                var c = progress.FillColorAndOpacity;
                value = new UiValue(new System.Numerics.Vector4(c.R, c.G, c.B, c.A));
                break;
            default: return false;
        }
        return true;
        static UiValue Pair(FVector2D pair) => new((float)pair.X, (float)pair.Y);
    }

    bool IUiBackend.Apply(string id, string property, UiValue value)
    {
        // Direct channel writes also work without a preceding animation capture.
        var v = value.Data;
        switch (property)
        {
            case UiChannel.Enabled when Resolve(id) is UButton button:
                button.IsEnabled = v.X != 0;
                button.Visibility = v.X != 0 ? ESlateVisibility.Visible : ESlateVisibility.HitTestInvisible;
                break;
            case UiChannel.Order when Resolve(id)?.Slot is UCanvasPanelSlot slot:
                slot.ZOrder = (int)v.X;
                break;
            case UiChannel.Text: return _widget.SetElementText(id, value.Text!);
            case UiChannel.Visible:
                if (value.Text is "Visible" or "Collapsed") return _widget.SetElementVisible(id, value.IsShown);
                if (Resolve(id) is not { } item || !Enum.TryParse<ESlateVisibility>(value.Text, out var visibility)) return false;
                item.Visibility = visibility;
                return true;
            case UiChannel.Opacity: return _widget.SetElementRenderOpacity(id, v.X);
            case UiChannel.Translation: return _widget.SetElementRenderTranslation(id, new FVector2D(v.X, v.Y));
            case UiChannel.Color when Resolve(id) is UImage image:
                image.ColorAndOpacity = new FLinearColor { R = v.X, G = v.Y, B = v.Z, A = v.W };
                break;
            case UiChannel.Progress: return _widget.SetElementProgress(id, v.X);
            case UiChannel.Scale when Resolve(id) is { } element: element.RenderScale = new FVector2D(v.X, v.Y); break;
            case UiChannel.Pivot when Resolve(id) is { } element: element.Pivot = new FVector2D(v.X, v.Y); break;
            case UiChannel.Shear when Resolve(id) is { } element: element.RenderShear = new FVector2D(v.X, v.Y); break;
            case UiChannel.Angle when Resolve(id) is { } element: element.RenderTransformAngle = v.X; break;
            case UiChannel.Fill when Resolve(id) is UProgressBar bar:
                bar.FillColorAndOpacity = new FLinearColor { R = v.X, G = v.Y, B = v.Z, A = v.W };
                break;
            default: return false;
        }
        return true;
    }
}
