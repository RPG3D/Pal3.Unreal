using Pal4.Core.Archive;
using Pal4.Core.Game;
using Pal4.Core.UI;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.InputCore;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.UMG;

namespace ManagedSharpDemo;

/// <summary>
/// The original PAL4 world map (<c>ui.cpk/layouts/WorldMap.xml</c>).
/// Destinations are enabled by <c>worldMap.init</c> through
/// <c>giWorldMapSetState</c>; clicking one runs the authored
/// <c>worldMap.&lt;destination&gt;</c> function, which performs the
/// giArenaLoad / position / camera sequence.
/// </summary>
internal sealed class Pal4WorldMapMenu : IDisposable
{
    private const int ZOrder = 150;

    private Pal4CpkArchive? _archive;
    private Pal4WorldMapLayout? _layout;
    private URuntimeJsonWidget? _widget;
    private readonly string? _dataRoot;
    private readonly Dictionary<string, UTexture2D?> _atlases = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (int Width, int Height)> _atlasSizes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _buttonImages = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<UTexture2D> _owned = new();
    private int _appliedRevision = -1;
    private string? _pendingDestination;
    private string? _pendingTitle;

    public Pal4WorldMapMenu(string? dataRoot)
    {
        _dataRoot = dataRoot;
    }

    public bool Visible => _widget != null;

    /// <summary>Builds the map on first use. The caller owns input/mode.</summary>
    public bool Tick(Pal4GameSession game, APlayerController? controller)
    {
        if (!game.WorldMapOpen)
        {
            if (_widget != null) DisposeWidget();
            _pendingDestination = null;
            _pendingTitle = null;
            return false;
        }

        if (_widget == null && !Show(game))
        {
            game.CloseWorldMap();
            return true;
        }

        if ((controller != null && controller.WasInputKeyJustPressed(Keys.Escape)) ||
            (controller != null && controller.WasInputKeyJustPressed(Keys.M)))
        {
            if (_pendingDestination != null) HideConfirm();
            else game.CloseWorldMap();
            return true;
        }

        if (_widget == null) return true;
        if (game.WorldMapRevision != _appliedRevision)
        {
            ApplyStates(game);
        }

        if (!_widget.ConsumeClickedButton(out var clicked)) return true;
        string action = clicked.ToString();
        if (string.Equals(action, Pal4WorldMapLayout.ConfirmYesId, StringComparison.OrdinalIgnoreCase))
        {
            if (_pendingDestination is { } confirmed)
            {
                HideConfirm();
                game.SelectWorldMapDestination(confirmed);
            }

            return true;
        }

        if (string.Equals(action, Pal4WorldMapLayout.ConfirmNoId, StringComparison.OrdinalIgnoreCase))
        {
            HideConfirm();
            return true;
        }

        // While the confirmation is open, ignore map/close clicks behind it.
        // The dim border normally consumes them, but keep this guard so a
        // missed hit-test never starts a travel without confirmation.
        if (_pendingDestination != null) return true;

        if (string.Equals(action, Pal4WorldMapLayout.CloseButtonId, StringComparison.OrdinalIgnoreCase))
        {
            game.CloseWorldMap();
            return true;
        }

        if (!action.StartsWith("wm_", StringComparison.OrdinalIgnoreCase)) return true;
        string window = action[3..];
        if (!_buttonImages.TryGetValue(window, out string? imageName) || string.IsNullOrEmpty(imageName))
        {
            return true;
        }
        if (!Pal4WorldMapLayout.TryGetDestination(imageName, out string destination)) return true;
        if (!game.WorldMapStates.TryGetValue(destination, out int state) || state <= 0)
        {
            return true;
        }

        ShowConfirm(destination);
        return true;
    }

    private void ShowConfirm(string destination)
    {
        if (_widget == null) return;
        _pendingDestination = destination;
        _pendingTitle = Pal4WorldMapLayout.TitleForDestination(destination) ?? destination;
        _widget.SetElementText(Pal4WorldMapLayout.ConfirmTextId,
            $"是否御剑前往【{_pendingTitle}】？");
        foreach (string id in Pal4WorldMapLayout.ConfirmElementIds)
        {
            _widget.SetElementVisible(id, true);
        }
    }

    private void HideConfirm()
    {
        if (_widget != null)
        {
            foreach (string id in Pal4WorldMapLayout.ConfirmElementIds)
            {
                _widget.SetElementVisible(id, false);
            }
        }

        _pendingDestination = null;
        _pendingTitle = null;
    }

    private bool Show(Pal4GameSession game)
    {
        if (_layout == null)
        {
            string? dataRoot = ResolveDataRoot(_dataRoot);
            if (string.IsNullOrWhiteSpace(dataRoot)) return false;
            string uiPath = Path.Combine(dataRoot, "ui.cpk");
            if (!File.Exists(uiPath)) return false;

            try
            {
                _archive = Pal4CpkArchive.Open(uiPath);
                FVector2D viewport = UWidgetLayoutLibrary.ViewportSize;
                double dpi = Math.Max(0.001, UWidgetLayoutLibrary.ViewportScale);
                _layout = Pal4WorldMapLayout.Build(_archive, viewport.X / dpi, viewport.Y / dpi);
            }
            catch (Exception error)
            {
                UnrealSharp.Log.UnrealLogger.LogWarning("Pal4",
                    "[pal4] original world map unavailable: " + error.Message);
                Dispose();
                return false;
            }
        }

        try
        {
            _widget = URuntimeJsonWidgetLibrary.CreateJsonWidget(_layout.Json, ZOrder);
            if (_widget == null) return false;
            UnrealSharp.Log.UnrealLogger.Log("Pal4",
                $"[pal4] world map show: {_layout.Images.Count} images, {_layout.Buttons.Count} buttons");
            _buttonImages.Clear();
            foreach (Pal4MenuButtonPlacement button in _layout.Buttons)
            {
                _buttonImages[button.Id] = button.Normal.Image;
            }

            ApplyBackground();
            ApplyButtons(game);
            foreach (string id in Pal4WorldMapLayout.ConfirmElementIds)
            {
                _widget.SetElementVisible(id, false);
            }

            _pendingDestination = null;
            _pendingTitle = null;
            _appliedRevision = game.WorldMapRevision;
            UnrealSharp.Log.UnrealLogger.Log("Pal4", "[pal4] world map shown");
            return true;
        }
        catch (Exception error)
        {
            UnrealSharp.Log.UnrealLogger.LogError("Pal4", "[pal4] cannot open world map: " + error);
            DisposeWidget();
            return false;
        }
    }

    private void ApplyBackground()
    {
        if (_layout == null || _widget == null) return;
        Pal4MenuImagePlacement? ditu = _layout.Images
            .FirstOrDefault(image => string.Equals(image.ElementId, "ditu", StringComparison.OrdinalIgnoreCase));
        if (ditu == null) return;
        if (!TryGetAtlas(ditu.Set, out UTexture2D? texture, out int atlasWidth, out int atlasHeight)) return;

        _widget.SetElementImage(Pal4WorldMapLayout.BackgroundId, texture!,
            ditu.AtlasX / (float)atlasWidth, ditu.AtlasY / (float)atlasHeight,
            (ditu.AtlasX + ditu.AtlasWidth) / (float)atlasWidth,
            (ditu.AtlasY + ditu.AtlasHeight) / (float)atlasHeight);
    }

    private void ApplyButtons(Pal4GameSession game)
    {
        if (_layout == null || _widget == null) return;
        foreach (Pal4MenuButtonPlacement button in _layout.Buttons)
        {
            ApplyButtonState(button, game);
        }
    }

    private void ApplyStates(Pal4GameSession game)
    {
        ApplyButtons(game);
        _appliedRevision = game.WorldMapRevision;
    }

    private void ApplyButtonState(Pal4MenuButtonPlacement button, Pal4GameSession game)
    {
        bool unlocked = Pal4WorldMapLayout.TryGetDestination(button.Normal.Image, out string destination) &&
                        game.WorldMapStates.TryGetValue(destination, out int state) && state > 0;
        Pal4MenuImageRef normal = unlocked ? button.Normal : button.Disabled ?? button.Normal;
        Pal4MenuImageRef hover = unlocked ? button.Hover ?? normal : normal;
        Pal4MenuImageRef pressed = unlocked ? button.Pressed ?? normal : normal;
        ApplyButtonImage(button.Id, 0, normal);
        ApplyButtonImage(button.Id, 1, hover);
        ApplyButtonImage(button.Id, 2, pressed);
        ApplyButtonImage(button.Id, 3, normal);
    }

    private void ApplyButtonImage(string id, int state, Pal4MenuImageRef image)
    {
        if (_widget == null) return;
        if (!TryGetAtlas(image.Set, out UTexture2D? texture, out int atlasWidth, out int atlasHeight)) return;
        _widget.SetElementButtonImage("wm_" + id, state, texture!,
            image.AtlasX / (float)atlasWidth, image.AtlasY / (float)atlasHeight,
            (image.AtlasX + image.AtlasWidth) / (float)atlasWidth,
            (image.AtlasY + image.AtlasHeight) / (float)atlasHeight);
    }

    /// <summary>
    /// Resolves an atlas and its pixel size. The size comes from the shipped
    /// PNG/DDS header instead of UTexture2D.SizeX: the Blueprint getter can be
    /// a null-pointer call on a transient texture and crashed the Android
    /// GameThread immediately after opening the world map.
    /// </summary>
    private bool TryGetAtlas(string set, out UTexture2D? texture, out int width, out int height)
    {
        texture = null;
        width = 0;
        height = 0;
        if (_atlases.TryGetValue(set, out texture))
        {
            if (texture == null || !texture.IsValid()) return false;
            return _atlasSizes.TryGetValue(set, out (int Width, int Height) cached) &&
                   (width = cached.Width) > 0 && (height = cached.Height) > 0;
        }

        if (_layout == null || _archive == null ||
            !_layout.AtlasPaths.TryGetValue(set, out string? entryPath))
        {
            _atlases[set] = null;
            return false;
        }

        Pal4CpkEntry? entry = _archive.FindByPath(entryPath) ?? _archive.Find(Path.GetFileName(entryPath));
        if (entry == null)
        {
            _atlases[set] = null;
            return false;
        }

        byte[] bytes = _archive.ReadAllBytes(entry);
        if (!TryReadImageSize(bytes, out width, out height))
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal4",
                $"[pal4] worldmap atlas '{set}' has no recognized image header");
            _atlases[set] = null;
            return false;
        }

        texture = RenderingLibrary.ImportBufferAsTexture2D(bytes);
        if (texture == null || !texture.IsValid())
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal4",
                $"[pal4] worldmap atlas '{set}' import failed");
            texture = null;
            _atlases[set] = null;
            return false;
        }

        _atlases[set] = texture;
        _atlasSizes[set] = (width, height);
        _owned.Add(texture);
        UnrealSharp.Log.UnrealLogger.Log("Pal4",
            $"[pal4] worldmap atlas '{set}' {width}x{height}");
        return true;
    }

    private static bool TryReadImageSize(byte[] bytes, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (bytes.Length >= 24 &&
            bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
        {
            width = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
            height = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
            return width > 0 && height > 0;
        }

        if (bytes.Length >= 20 && bytes[0] == (byte)'D' && bytes[1] == (byte)'D' &&
            bytes[2] == (byte)'S' && bytes[3] == (byte)' ')
        {
            height = BitConverter.ToInt32(bytes, 12);
            width = BitConverter.ToInt32(bytes, 16);
            return width > 0 && height > 0;
        }

        return false;
    }

    private static string? ResolveDataRoot(string? dataRoot) => dataRoot;

    private void DisposeWidget()
    {
        if (_widget != null)
        {
            URuntimeJsonWidgetLibrary.RemoveJsonWidget(_widget);
            _widget = null;
        }
    }

    public void Dispose()
    {
        DisposeWidget();
        _owned.Clear();
        _atlases.Clear();
        _archive?.Dispose();
        _archive = null;
        _layout = null;
        _appliedRevision = -1;
    }
}
