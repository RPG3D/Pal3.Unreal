namespace ManagedSharpDemo;

using System.Text.Json.Nodes;
using Pal4.Core.Formats;
using Pal5.Core.Game;
using UnrealSharp;
using UnrealSharp.Core;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.SharpDemo;
using UnrealSharp.UMG;

/// <summary>
/// PAL5 start menu laid out from <c>UI/StartMenuDlg1280.xml</c>. The retail
/// banners are 128x512 cells inside 16x4 sprite sheets (button01..04); the
/// engine's private NormalPic table is unavailable, so each action uses the
/// fully lit cell whose baked label matches it.
/// </summary>
internal sealed class Pal5TitleMenu : IDisposable
{
    public const string NewGame = "title_new";
    public const string LoadGame = "title_load";
    public const string Gallery = "title_gallery";
    public const string About = "title_about";
    public const string Quit = "title_quit";

    private const float LogicalWidth = 1280f;
    private const float LogicalHeight = 1024f;
    private const int CellWidth = 128;
    private const int CellHeight = 512;

    // (atlas, column, row) of a fully lit banner frame:
    // button01 (1,1) 故事初始, button02 (0,0) 往事重现,
    // button02 (8,2) 仙剑起源, button03 (8,1) 制作讯息,
    // button04 (8,3) 离开游戏.
    private static readonly (string Atlas, int Column, int Row)[] BannerArt =
    [
        ("button01@", 1, 1),
        ("button02@", 0, 0),
        ("button02@", 8, 2),
        ("button03@", 8, 1),
        ("button04@", 8, 3),
    ];

    private readonly List<UTexture2D> _owned;

    private Pal5TitleMenu(URuntimeJsonWidget widget, List<UTexture2D> owned)
    {
        Widget = widget;
        _owned = owned;
    }

    public URuntimeJsonWidget Widget { get; }

    public static Pal5TitleMenu? Create(Pal5GameData? data = null)
    {
        FVector2D viewport = UWidgetLayoutLibrary.ViewportSize;
        double viewportScale = Math.Max(0.001, UWidgetLayoutLibrary.ViewportScale);
        float logicalWidth = (float)(viewport.X / viewportScale);
        float logicalHeight = (float)(viewport.Y / viewportScale);
        float scale = MathF.Min(logicalWidth / LogicalWidth, logicalHeight / LogicalHeight);
        if (!float.IsFinite(scale) || scale <= 0.1f) scale = 1f;
        UnrealSharp.Log.UnrealLogger.Log("Pal5",
            $"[pal5] title viewport={viewport.X:0}x{viewport.Y:0} dpi={viewportScale:0.00} " +
            $"logical={logicalWidth:0}x{logicalHeight:0} scale={scale:0.00}");

        var root = new JsonArray();

        root.Add(new JsonObject
        {
            ["type"] = "border",
            ["id"] = "title_bg",
            ["anchor"] = "full",
            ["color"] = new JsonArray(0.015, 0.055, 0.065, 1),
        });

        root.Add(Text("title_name", "仙剑奇侠传五", 68 * scale, 72 * scale, 52 * scale,
            760 * scale, new JsonArray(0.93, 0.86, 0.64, 1)));
        root.Add(Text("title_sub", "PAL5 · SharpDemo story port", 22 * scale,
            72 * scale, 132 * scale, 520 * scale, new JsonArray(0.52, 0.72, 0.66, 1)));

        // Original StartMenuDlg1280 banner row: x=698..1082, y=455, 128x512.
        // The 75px pitch intentionally overlaps the transparent sides.
        string[] actions = [NewGame, LoadGame, Gallery, About, Quit];
        float[] slots = [698f, 773f, 850f, 1004f, 1082f];
        string[] fallback = ["新\n的\n开\n始", "旧\n的\n回\n忆", "前\n尘\n忆\n梦", "关\n于", "退\n出"];
        float[][] fallbackColors =
        [
            [0.93f, 0.86f, 0.64f], [0.60f, 0.78f, 0.72f], [0.52f, 0.68f, 0.66f],
            [0.52f, 0.68f, 0.66f], [0.72f, 0.58f, 0.58f],
        ];

        var atlasCache = new Dictionary<string, UTexture2D?>();
        var owned = new List<UTexture2D>();
        var placed = new List<(string Id, UTexture2D Texture)>();
        for (int i = 0; i < actions.Length; i++)
        {
            (string atlas, int column, int row) = BannerArt[i];
            UTexture2D? texture = LoadBanner(data, atlas, column, row, atlasCache, owned);
            float x = slots[i] * scale;
            float y = 455f * scale;
            float width = CellWidth * scale;
            float height = CellHeight * scale;
            if (texture != null)
            {
                string imageId = "title_img_" + actions[i];
                root.Add(new JsonObject
                {
                    ["type"] = "image",
                    ["id"] = imageId,
                    ["anchor"] = "top_left",
                    ["position"] = new JsonArray(x, y),
                    ["size"] = new JsonArray(width, height),
                    ["color"] = new JsonArray(1, 1, 1, 1),
                });
                placed.Add((imageId, texture));
                AddHitButton(root, actions[i], x, y, width, height);
            }
            else
            {
                float[] rgb = fallbackColors[i];
                AddButton(root, actions[i], fallback[i], slots[i], scale, rgb[0], rgb[1], rgb[2]);
            }
        }

        root.Add(Text("title_hint", "Enter / 点击「故事初始」开始游戏", 18 * scale,
            72 * scale, 940 * scale, 620 * scale, new JsonArray(0.58f, 0.70f, 0.66f, 1)));
        root.Add(Text("title_error", "", 18 * scale,
            72 * scale, 968 * scale, 760 * scale, new JsonArray(0.95f, 0.66f, 0.50f, 1)));

        var document = new JsonObject
        {
            ["root"] = new JsonObject
            {
                ["type"] = "canvas",
                ["children"] = root,
            },
        };

        URuntimeJsonWidget? widget = URuntimeJsonWidgetLibrary.CreateJsonWidget(
            document.ToJsonString(), 200);
        if (widget == null)
        {
            foreach (UTexture2D texture in owned) UPal3AssetHelper.ReleaseTransientAsset(texture);
            return null;
        }

        foreach ((string id, UTexture2D texture) in placed)
            widget.SetElementImage(id, texture, 0f, 0f, 1f, 1f);
        return new Pal5TitleMenu(widget, owned);
    }

    public void SetStatus(string text) => Widget.SetElementText("title_error", text);

    public bool ConsumeClicked(out string action)
    {
        if (Widget.ConsumeClickedButton(out FName id))
        {
            action = id.ToString();
            return true;
        }

        action = string.Empty;
        return false;
    }

    public void Dispose()
    {
        URuntimeJsonWidgetLibrary.RemoveJsonWidget(Widget);
        foreach (UTexture2D texture in _owned) UPal3AssetHelper.ReleaseTransientAsset(texture);
        _owned.Clear();
    }

    private static UTexture2D? LoadBanner(Pal5GameData? data, string atlas, int column, int row,
        Dictionary<string, UTexture2D?> cache, List<UTexture2D> owned)
    {
        string key = $"{atlas}#{column}#{row}";
        if (cache.TryGetValue(key, out UTexture2D? cached)) return cached;

        UTexture2D? texture = null;
        if (data != null)
        {
            byte[]? bytes = data.LoadUiImage(atlas);
            if (bytes != null)
            {
                try
                {
                    DdsImage image = DdsReader.Read(bytes);
                    int x0 = column * CellWidth;
                    int y0 = row * CellHeight;
                    if (x0 + CellWidth <= image.Width && y0 + CellHeight <= image.Height)
                    {
                        var pixels = new byte[CellWidth * CellHeight * 4];
                        for (int y = 0; y < CellHeight; y++)
                        {
                            Buffer.BlockCopy(image.Pixels,
                                ((y0 + y) * image.Width + x0) * 4,
                                pixels, y * CellWidth * 4, CellWidth * 4);
                        }

                        texture = UPal3AssetHelper.CreateMippedTextureFromRgba(
                            CellWidth, CellHeight, pixels);
                        if (texture != null) owned.Add(texture);
                    }
                }
                catch (InvalidDataException)
                {
                    texture = null;
                }
            }
        }

        cache[key] = texture;
        return texture;
    }

    private static void AddHitButton(JsonArray root, string id, float x, float y,
        float width, float height)
    {
        root.Add(new JsonObject
        {
            ["type"] = "button",
            ["id"] = id,
            ["anchor"] = "top_left",
            ["position"] = new JsonArray(x, y),
            ["size"] = new JsonArray(width, height),
            ["text"] = string.Empty,
            ["color"] = new JsonArray(1, 1, 1, 0),
            ["normalColor"] = new JsonArray(0, 0, 0, 0),
            ["hoverColor"] = new JsonArray(0, 0, 0, 0),
            ["pressedColor"] = new JsonArray(1, 1, 1, 0.08f),
        });
    }

    private static void AddButton(JsonArray root, string id, string text, float logicalX,
        float scale, float r, float g, float b)
    {
        var button = new JsonObject
        {
            ["type"] = "button",
            ["id"] = id,
            ["anchor"] = "top_left",
            ["position"] = new JsonArray((logicalX + 28f) * scale, 455f * scale),
            ["size"] = new JsonArray(72f * scale, 512f * scale),
            ["text"] = text,
            ["fontSize"] = MathF.Max(14f, 24f * scale),
            ["wrap"] = true,
            ["align"] = "center",
            ["color"] = new JsonArray(r, g, b, 1),
            ["normalColor"] = new JsonArray(0.08f, 0.22f, 0.22f, 0.92f),
            ["hoverColor"] = new JsonArray(0.16f, 0.42f, 0.36f, 0.95f),
            ["pressedColor"] = new JsonArray(0.22f, 0.54f, 0.42f, 1),
        };
        root.Add(button);
    }

    private static JsonObject Text(string id, string text, float fontSize, float x, float y,
        float width, JsonArray color) => new()
    {
        ["type"] = "text",
        ["id"] = id,
        ["anchor"] = "top_left",
        ["position"] = new JsonArray(x, y),
        ["size"] = new JsonArray(width, fontSize * 2.2f),
        ["text"] = text,
        ["fontSize"] = fontSize,
        ["wrap"] = true,
        ["color"] = color,
        ["shadowOffset"] = new JsonArray(2, 2),
        ["shadowColor"] = new JsonArray(0, 0, 0, 0.8f),
    };
}
