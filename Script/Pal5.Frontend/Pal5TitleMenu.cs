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

using System.Globalization;
using System.Xml.Linq;
using Pal5.Core.Formats;

/// <summary>Retail title layout with a separate hit area for each idle badge.</summary>
internal sealed class Pal5TitleMenu : IDisposable
{
    public const string NewGame = "title_new";
    public const string LoadGame = "title_load";
    public const string Gallery = "title_gallery";
    public const string History = "title_history";
    public const string Dlc = "title_dlc";
    public const string Music = "title_music";
    public const string About = "title_about";
    public const string Quit = "title_quit";

    // NormalPic -> atlas cell in the retail title frame (see PAL5_RETAIL_REFERENCE).
    private static readonly (int Pic, string Id, string Label, string Sheet, int Col, int Row)[] Buttons =
    [
        (9200, Dlc, "扩", "DLC", 12, 2),
        (2721, NewGame, "初", "01", 12, 2),
        (2792, LoadGame, "续", "04", 0, 2),
        (2780, Gallery, "现", "02", 9, 1),
        (2784, History, "源", "03", 6, 0),
        (2788, About, "讯", "03", 3, 3),
        (2796, Quit, "离", "05", 13, 0),
    ];

    private readonly List<UTexture2D> _owned;
    private Pal5ScreenEffect? _intro;

    private Pal5TitleMenu(URuntimeJsonWidget widget, List<UTexture2D> owned)
    {
        Widget = widget;
        _owned = owned;
    }

    public URuntimeJsonWidget Widget { get; }

    private static XElement? ReadPlane(Pal5GameData data, bool wide)
    {
        string path = wide ? "/UI/StartMenuDlg1440.xml" : "/UI/StartMenuDlg1280.xml";
        try
        {
            return XDocument.Parse(Pal5Gbk.Decode(data.Vfs.ReadAllBytes(path))).Root?.Element("Plane");
        }
        catch (Exception e) when (e is IOException or System.Xml.XmlException)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] {path}: {e.Message}");
            return null;
        }
    }

    private static (float X, float Y, float W, float H) LogoBounds(Pal5GameData data)
    {
        string path = data.Profile.ScriptedTitle ? "/flash/EXW_BTJM_LOGO3.log" : "/flash/EXJ_BTJM_nvwoLOGO_2_logo.log";
        try
        {
            using var reader = new StreamReader(data.Vfs.OpenRead(path));
            while (reader.ReadLine() is { } header)
            {
                string[] fields = header.Split(';');
                if (fields.Length < 6 || fields[4] != "99999999" || fields[5] == "0") continue;
                float Read() => float.Parse(reader.ReadLine() ?? "", CultureInfo.InvariantCulture);
                float bottom = Read(), top = Read(), right = Read(), left = Read();
                if (right > left && bottom > top && float.IsFinite(right - left + bottom - top))
                    return (left, top, right - left, bottom - top);
            }
        }
        catch (Exception e) when (e is IOException or FormatException)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] {path}: {e.Message}");
        }
        // Same final key as the Steam edition, for installs missing the Flash logs.
        return data.Profile.ScriptedTitle ? (-480.15f, -362.05f, 1024f, 512f) : (-520.05f, -382f, 1024f, 512f);
    }

    public static Pal5TitleMenu? Create(Pal5GameData data)
    {
        FVector2D viewport = UWidgetLayoutLibrary.ViewportSize;
        double dpi = Math.Max(0.001, UWidgetLayoutLibrary.ViewportScale);
        float w = (float)(viewport.X / dpi), h = (float)(viewport.Y / dpi);
        XElement? plane = ReadPlane(data, w >= h * 1.5f);
        static int Number(XElement? e, string key, int fallback) =>
            int.TryParse(e?.Attribute(key)?.Value, out int n) && n > 0 ? n : fallback;
        int designWidth = Number(plane, "Width", 1440), designHeight = Number(plane, "Height", 900);
        float scale = Math.Min(w / designWidth, h / designHeight);
        float dx = (w - designWidth * scale) / 2, dy = (h - designHeight * scale) / 2;
        UnrealSharp.Log.UnrealLogger.Log("Pal5",
            $"[pal5] title viewport={viewport.X:0}x{viewport.Y:0} dpi={dpi:0.000} design={designWidth}x{designHeight} scale={scale:0.000}");

        var root = new JsonArray();
        var hits = new List<JsonObject>();
        var owned = new List<UTexture2D>();
        var placed = new List<(string Id, UTexture2D Texture, float Alpha)>();

        void AddImage(string id, UTexture2D texture, float x, float y, float width, float height, float alpha = 1)
        {
            root.Add(new JsonObject
            {
                ["type"] = "image",
                ["id"] = id,
                ["anchor"] = "top_left",
                ["position"] = new JsonArray(x, y),
                ["size"] = new JsonArray(width, height),
                ["color"] = new JsonArray(1, 1, 1, 1),
            });
            placed.Add((id, texture, alpha));
        }

        var bounds = LogoBounds(data);
        bool prequel = data.Profile.ScriptedTitle;
        if (prequel)
        {
            // The permanent edge lights sit behind the logo in group 944.
            try
            {
                var bytes = data.LoadUiImage("EXW_BTJM_lvguang@");
                if (bytes != null)
                {
                    var atlas = DdsReader.Read(bytes);
                    foreach (var cue in data.Flash.Group(944).Cues.Where(c => c.Id is >= 286 and <= 288))
                    foreach (var layer in data.Flash.Read(cue))
                    {
                        if (layer.Keys.Count == 0 || data.UvList.ResolveCard(layer.Sprite) is not { } uv) continue;
                        var k = layer.Keys[0];
                        var image = CreateRegion(atlas, (int)(uv.U0 * atlas.Width), (int)(uv.V0 * atlas.Height),
                            (int)((uv.U1 - uv.U0) * atlas.Width), (int)((uv.V1 - uv.V0) * atlas.Height), owned);
                        // UMG uses source-over for these images. Attenuate the
                        // additive light artwork to avoid obscuring the pier.
                        if (image != null) AddImage("title_light_" + layer.Sprite, image,
                            w / 2 + (k.X - k.Width / 2) * scale, h / 2 + (k.Y - k.Height / 2) * scale,
                            k.Width * scale, k.Height * scale, k.Alpha * 0.52f);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException)
            {
                UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] title lights unavailable: {ex.Message}");
            }
        }
        var logo = LoadAtlasRegion(data, prequel ? "EXW_BTJM_nvwoLOGO3@" : "EXJ_BTJM_nvwoLOGO3@", 0, 0, 1024, 512, owned);
        if (logo != null)
            AddImage("title_logo", logo, w / 2 + bounds.X * scale, h / 2 + bounds.Y * scale,
                bounds.W * scale, bounds.H * scale);

        for (int i = 0; i < Buttons.Length; i++)
        {
            var (pic, id, label, sheet, col, row) = Buttons[i];
            // The prequel XML still contains a stale DLC button overlapping
            // New Game. The retail menu displays Music in its place.
            if (prequel && id == Dlc) (pic, id, label, sheet, col, row) = (13299, Music, "曲", "10", 12, 2);
            XElement? button = plane?.Elements().FirstOrDefault(e => Number(e, "NormalPic", 0) == pic);
            float width = Number(button, "Width", 128) * scale;
            float height = Number(button, "Height", 512) * scale;
            float x = dx + Number(button, "Left", designWidth / 2 - 17 + 76 * i) * scale;
            float y = dy + Number(button, "Top", designHeight / 2 - 57) * scale;
            var texture = LoadAtlasRegion(data, $"button{sheet}@", col * 128, row * 512, 128, 512, owned);
            // The transparent cells overlap. Only the opaque badge is interactive.
            float hit = 72 * scale;
            float left = x + width * 78 / 128 - hit / 2, top = y + height * 198 / 512 - hit / 2;
            if (texture != null)
            {
                AddImage("title_img_" + id, texture, x, y, width, height);
                AddHitButton(hits, id, left, top, hit, hit);
            }
            else AddButton(hits, id, label, left, top, hit, 0.93f, 0.86f, 0.64f);
        }
        foreach (var hit in hits) root.Add(hit);
        root.Add(Text("title_error", "", 18 * scale, dx + 60 * scale, h - 55 * scale,
            w - 120 * scale, new JsonArray(0.95f, 0.86f, 0.68f, 1)));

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

        foreach (var (id, texture, alpha) in placed)
        {
            widget.SetElementImage(id, texture, 0f, 0f, 1f, 1f);
            if (alpha < 1) widget.SetElementRenderOpacity(id, alpha);
        }
        var menu = new Pal5TitleMenu(widget, owned);
        if (logo != null && Environment.GetEnvironmentVariable("PAL5_TITLE_INTRO") != "0")
            menu._intro = Pal5ScreenEffect.CreateTitle(data, scale);
        return menu;
    }

    public bool TickIntro(bool skip)
    {
        if (_intro == null) return false;
        if (skip || _intro.ShouldDismiss())
        {
            _intro.Dispose();
            _intro = null;
        }
        return true;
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
        _intro?.Dispose();
        _intro = null;
        URuntimeJsonWidgetLibrary.RemoveJsonWidget(Widget);
        foreach (UTexture2D texture in _owned) UPal3AssetHelper.ReleaseTransientAsset(texture);
        _owned.Clear();
    }

    internal static UTexture2D? LoadAtlasRegion(Pal5GameData? data, string atlas,
        int x0, int y0, int width, int height, List<UTexture2D> owned)
    {
        if (data == null) return null;
        byte[]? bytes = data.LoadUiImage(atlas);
        if (bytes == null) return null;
        try
        {
            return CreateRegion(DdsReader.Read(bytes), x0, y0, width, height, owned);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    internal static UTexture2D? CreateRegion(DdsImage image, int x0, int y0, int width, int height,
        List<UTexture2D> owned)
    {
        if (x0 < 0 || y0 < 0 || width <= 0 || height <= 0 ||
            x0 + width > image.Width || y0 + height > image.Height) return null;
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            Buffer.BlockCopy(image.Pixels, ((y0 + y) * image.Width + x0) * 4, pixels, y * width * 4, width * 4);
        UTexture2D? texture = UPal3AssetHelper.CreateMippedTextureFromRgba(width, height, pixels);
        if (texture != null) owned.Add(texture);
        return texture;
    }

    private static void AddHitButton(List<JsonObject> root, string id, float x, float y,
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

    private static void AddButton(List<JsonObject> root, string id, string text, float x, float y,
        float size, float r, float g, float b)
    {
        var button = new JsonObject
        {
            ["type"] = "button",
            ["id"] = id,
            ["anchor"] = "top_left",
            ["position"] = new JsonArray(x, y),
            ["size"] = new JsonArray(size, size),
            ["text"] = text,
            ["fontSize"] = MathF.Max(14f, size * 0.45f),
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
