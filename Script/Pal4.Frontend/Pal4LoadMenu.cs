using Pal4.Core.Archive;
using Pal4.Core.Game;
using Pal4.Core.UI;
using UnrealSharp;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.SharpDemo;

namespace ManagedSharpDemo;

/// <summary>
/// The original PAL4 "旧的回忆" load screen (<c>layouts/loadWindow.xml</c>)
/// with its biaoti0/kuang/gy atlas artwork, the ten page tabs and ten save
/// rows per page filled from <c>save/*.dat</c>.
/// </summary>
internal sealed class Pal4LoadMenu : IDisposable
{
    private readonly Pal4CpkArchive _archive;
    private readonly string _dataRoot;
    private readonly IReadOnlyList<Pal4SaveSlot> _slots;
    private readonly Dictionary<int, Pal4SaveSlot> _slotsByIndex = new();
    private readonly Dictionary<string, UTexture2D?> _atlases = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Pal4MenuButtonPlacement> _buttons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, UTexture2D?> _thumbnails = new();
    private readonly List<UTexture2D> _owned = new();

    private Pal4LoadMenu(Pal4CpkArchive archive, string dataRoot,
        IReadOnlyList<Pal4SaveSlot> slots, URuntimeJsonWidget widget, Pal4LoadMenuLayout layout)
    {
        _archive = archive;
        _dataRoot = dataRoot;
        _slots = slots;
        Widget = widget;
        Layout = layout;
        foreach (Pal4SaveSlot slot in slots) _slotsByIndex[slot.Index] = slot;
        foreach (Pal4MenuButtonPlacement button in layout.Buttons) _buttons[button.Id] = button;
    }

    public URuntimeJsonWidget Widget { get; }
    public Pal4LoadMenuLayout Layout { get; }
    public int Page { get; private set; }

    public static Pal4LoadMenu? TryCreate(string? dataRoot, double viewportWidth, double viewportHeight)
    {
        if (string.IsNullOrWhiteSpace(dataRoot)) return null;
        string uiPath = Path.Combine(dataRoot, "ui.cpk");
        if (!File.Exists(uiPath)) return null;

        Pal4CpkArchive? archive = null;
        URuntimeJsonWidget? widget = null;
        try
        {
            IReadOnlyList<Pal4SaveSlot> slots = Pal4SaveFile.Enumerate(dataRoot);
            archive = Pal4CpkArchive.Open(uiPath);
            Pal4LoadMenuLayout layout = Pal4LoadMenuLayout.Build(archive, viewportWidth, viewportHeight);
            widget = URuntimeJsonWidgetLibrary.CreateJsonWidget(layout.Json, 100);
            if (widget == null)
            {
                archive.Dispose();
                return null;
            }

            var menu = new Pal4LoadMenu(archive, dataRoot, slots, widget, layout);
            menu.ApplyImages();
            menu.HideAllRows();
            menu.Widget.SetElementVisible("load_empty", slots.Count == 0);
            if (slots.Count == 0)
            {
                menu.Widget.SetElementText("load_empty", "没有找到存档（save 目录为空）");
            }

            menu.Widget.SetElementVisible("load_error", false);
            menu.ShowPage(0);
            return menu;
        }
        catch (Exception error)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning(
                "Pal4", "[pal4] original load window unavailable: " + error.Message);
            if (widget is { } created && created.IsValid())
            {
                URuntimeJsonWidgetLibrary.RemoveJsonWidget(created);
            }
            archive?.Dispose();
            return null;
        }
    }

    /// <summary>The save in the given visible row of the current page.</summary>
    public Pal4SaveSlot? SlotAtRow(int row)
    {
        if (row < 0 || row >= Pal4LoadMenuLayout.RowsPerPage) return null;
        int index = Page * Pal4LoadMenuLayout.RowsPerPage + row;
        return _slotsByIndex.TryGetValue(index, out Pal4SaveSlot? slot) ? slot : null;
    }

    public void ShowPage(int page)
    {
        if (_slots.Count == 0) return;
        Page = Math.Clamp(page, 0, 9);
        for (int row = 0; row < Pal4LoadMenuLayout.RowsPerPage; row++)
        {
            Pal4LoadRowPlacement placement = Layout.Rows[row];
            Pal4SaveSlot? slot = SlotAtRow(row);
            bool visible = slot != null;
            Widget.SetElementVisible(placement.ButtonId, visible);
            Widget.SetElementVisible(placement.NameId, visible);
            Widget.SetElementVisible(placement.InfoId, visible);
            Widget.SetElementVisible(placement.ThumbId, visible);
            Widget.SetElementVisible("load_sep_" + row, visible);
            if (slot == null) continue;

            Widget.SetElementText(placement.NameId, $"#{slot.Index + 1}  {slot.Title}");
            Widget.SetElementText(placement.InfoId,
                $"进度 {slot.Progress}   ·   时长 {FormatPlayTime(slot.PlaySeconds)}");
            if (GetThumbnail(slot) is { } thumbnail)
            {
                Widget.SetElementImage(placement.ThumbId, thumbnail, 0f, 0f, 1f, 1f);
            }
            else
            {
                Widget.SetElementImage(placement.ThumbId, null!, 0f, 0f, 1f, 1f);
            }
        }

        Widget.SetElementVisible("load_error", false);
        HighlightPageTab(Page);
    }

    public void SetError(string message)
    {
        Widget.SetElementText("load_error", message);
        Widget.SetElementVisible("load_error", true);
    }

    private void HideAllRows()
    {
        for (int row = 0; row < Pal4LoadMenuLayout.RowsPerPage; row++)
        {
            Pal4LoadRowPlacement placement = Layout.Rows[row];
            Widget.SetElementVisible(placement.ButtonId, false);
            Widget.SetElementVisible(placement.NameId, false);
            Widget.SetElementVisible(placement.InfoId, false);
            Widget.SetElementVisible(placement.ThumbId, false);
            Widget.SetElementVisible("load_sep_" + row, false);
        }
    }

    private void ApplyImages()
    {
        foreach (Pal4MenuImagePlacement image in Layout.Images)
        {
            if (!TryGetAtlas(image.Set, out UTexture2D? texture) || texture == null) continue;
            float u0 = image.AtlasX / (float)texture.SizeX;
            float v0 = image.AtlasY / (float)texture.SizeY;
            float u1 = (image.AtlasX + image.AtlasWidth) / (float)texture.SizeX;
            float v1 = (image.AtlasY + image.AtlasHeight) / (float)texture.SizeY;
            Widget.SetElementImage(image.ElementId, texture, u0, v0, u1, v1);
        }

        foreach (Pal4MenuButtonPlacement button in Layout.Buttons)
        {
            ApplyButtonState(button.Id, 0, button.Normal);
            ApplyButtonState(button.Id, 1, button.Hover ?? button.Normal);
            ApplyButtonState(button.Id, 2, button.Pressed ?? button.Normal);
            ApplyButtonState(button.Id, 3, button.Normal);
        }
    }

    /// <summary>Highlights the active page tab with the original hover art.</summary>
    private void HighlightPageTab(int page)
    {
        for (int tab = 0; tab < 10; tab++)
        {
            string id = "BtnLoad" + tab.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!_buttons.TryGetValue(id, out Pal4MenuButtonPlacement? button)) continue;
            Pal4MenuImageRef normal = button.Normal;
            Pal4MenuImageRef hover = button.Hover ?? normal;
            if (tab == page)
            {
                ApplyButtonState(id, 0, hover);
                ApplyButtonState(id, 1, hover);
                ApplyButtonState(id, 2, hover);
            }
            else
            {
                ApplyButtonState(id, 0, normal);
                ApplyButtonState(id, 1, hover);
                ApplyButtonState(id, 2, button.Pressed ?? normal);
            }
        }
    }

    private void ApplyButtonState(string id, int state, Pal4MenuImageRef image)
    {
        if (!TryGetAtlas(image.Set, out UTexture2D? texture) || texture == null) return;
        float u0 = image.AtlasX / (float)texture.SizeX;
        float v0 = image.AtlasY / (float)texture.SizeY;
        float u1 = (image.AtlasX + image.AtlasWidth) / (float)texture.SizeX;
        float v1 = (image.AtlasY + image.AtlasHeight) / (float)texture.SizeY;
        Widget.SetElementButtonImage(id, state, texture, u0, v0, u1, v1);
    }

    private bool TryGetAtlas(string set, out UTexture2D? texture)
    {
        if (_atlases.TryGetValue(set, out texture)) return texture != null;
        if (!Layout.AtlasPaths.TryGetValue(set, out string? entryPath)) return false;

        Pal4CpkEntry? entry = _archive.FindByPath(entryPath) ?? _archive.Find(Path.GetFileName(entryPath));
        if (entry == null) return false;

        texture = RenderingLibrary.ImportBufferAsTexture2D(_archive.ReadAllBytes(entry));
        _atlases[set] = texture;
        if (texture != null) _owned.Add(texture);
        return texture != null;
    }

    private UTexture2D? GetThumbnail(Pal4SaveSlot slot)
    {
        if (_thumbnails.TryGetValue(slot.Index, out UTexture2D? cached)) return cached;
        UTexture2D? texture = null;
        string? path = Pal4SaveFile.ScreenshotPath(_dataRoot, slot.Index);
        if (path != null)
        {
            try
            {
                texture = RenderingLibrary.ImportBufferAsTexture2D(File.ReadAllBytes(path));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                UnrealSharp.Log.UnrealLogger.LogWarning(
                    "Pal4", $"[pal4] save screenshot '{path}' unavailable: {error.Message}");
            }
        }

        _thumbnails[slot.Index] = texture;
        if (texture != null) _owned.Add(texture);
        return texture;
    }

    private static string FormatPlayTime(int seconds)
    {
        if (seconds <= 0) return "--:--";
        return $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}";
    }

    public void Dispose()
    {
        _owned.Clear();
        _thumbnails.Clear();
        _atlases.Clear();
        _archive.Dispose();
    }
}
