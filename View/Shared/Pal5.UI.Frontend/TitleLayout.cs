using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Pal5.Core.Formats;
using Pal5.Core.Game;

namespace Pal5.UI.Frontend;

/// <summary>Layout and hit regions shared by the three renderers. The caller owns every texture.</summary>
public static class TitleLayout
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
    internal static readonly (int Pic, string Id, string Label, string Sheet, int Col, int Row)[] Buttons =
    [
        (9200, Dlc, "扩", "DLC", 12, 2),
        (2721, NewGame, "初", "01", 12, 2),
        (2792, LoadGame, "续", "04", 0, 2),
        (2780, Gallery, "现", "02", 9, 1),
        (2784, History, "源", "03", 6, 0),
        (2788, About, "讯", "03", 3, 3),
        (2796, Quit, "离", "05", 13, 0),
    ];

    /// <summary>Decodes the menu atlases one at a time so the title loader can spread the work.</summary>
    public static List<Action> PrewarmAtlases(Pal5GameData data, Action<string> warm, Action<string> warn)
    {
        var steps = new List<Action>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? path)
        {
            if (string.IsNullOrEmpty(path) || !seen.Add(path!)) return;
            string value = path!;
            steps.Add(() => warm(value));
        }
        bool prequel = data.Profile.ScriptedTitle;
        if (prequel)
        {
            string? lightPath = data.UiImagePath("EXW_BTJM_lvguang@");
            if (lightPath != null)
            {
                try
                {
                    bool used = false;
                    foreach (var cue in data.Flash.Group(944).Cues.Where(c => c.Id is >= 286 and <= 288))
                    foreach (var layer in data.Flash.Read(cue))
                        if (data.UvList.ResolveCard(layer.Sprite) != null) used = true;
                    if (used) Add(lightPath);
                }
                catch (Exception error)
                {
                    warn($"[DotNetPal] prequel title lights prewarm failed: {error.Message}");
                }
            }
        }
        Add(data.UiImagePath(prequel ? "EXW_BTJM_nvwoLOGO3@" : "EXJ_BTJM_nvwoLOGO3@"));
        foreach (var (pic, id, label, sheet, col, row) in Buttons)
        {
            string finalSheet = prequel && id == "title_dlc" ? "10" : sheet;
            Add(data.UiImagePath($"button{finalSheet}@"));
        }
        return steps;
    }

    private static XElement? ReadPlane(Pal5GameData data, bool wide, Action<string> warn)
    {
        string path = wide ? "/UI/StartMenuDlg1440.xml" : "/UI/StartMenuDlg1280.xml";
        try
        {
            return XDocument.Parse(Pal5Gbk.Decode(data.Vfs.ReadAllBytes(path))).Root?.Element("Plane");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Xml.XmlException)
        {
            warn($"[pal5] {path}: {e.Message}");
            return null;
        }
    }

    private static (float X, float Y, float W, float H) LogoBounds(Pal5GameData data, Action<string> warn)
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
            warn($"[pal5] {path}: {e.Message}");
        }
        // Same final key as the Steam edition, for installs missing the Flash logs.
        return data.Profile.ScriptedTitle ? (-480.15f, -362.05f, 1024f, 512f) : (-520.05f, -382f, 1024f, 512f);
    }

    public static string LogoAtlas(Pal5GameData data) =>
        data.Profile.ScriptedTitle ? "EXW_BTJM_nvwoLOGO3@" : "EXJ_BTJM_nvwoLOGO3@";

    public static (string Json, float Scale, bool HasLogo) Build<T>(Pal5GameData data, float w, float h,
        Func<string, int, int, int, int, T?> load, Func<string, Pal5UvFrame, T?> region,
        List<(string Id, T Texture, float Alpha)> placed, Action<string> warn) where T : class
    {
        XElement? plane = ReadPlane(data, w >= h * 1.5f, warn);
        static int Number(XElement? e, string key, int fallback) =>
            int.TryParse(e?.Attribute(key)?.Value, out int n) && n > 0 ? n : fallback;
        int designWidth = Number(plane, "Width", 1440), designHeight = Number(plane, "Height", 900);
        float scale = Math.Min(w / designWidth, h / designHeight);
        float dx = (w - designWidth * scale) / 2, dy = (h - designHeight * scale) / 2;
        var root = new JsonArray();
        var hits = new List<JsonObject>();

        void AddImage(string id, T texture, float x, float y, float width, float height, float alpha = 1)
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

        var bounds = LogoBounds(data, warn);
        bool prequel = data.Profile.ScriptedTitle;
        if (prequel)
        {
            // The permanent edge lights sit behind the logo in group 944.
            try
            {
                const string atlas = "EXW_BTJM_lvguang@";
                if (data.UiImagePath(atlas) != null)
                {
                    foreach (var cue in data.Flash.Group(944).Cues.Where(c => c.Id is >= 286 and <= 288))
                    foreach (var layer in data.Flash.Read(cue))
                    {
                        if (layer.Keys.Count == 0 || data.UvList.ResolveCard(layer.Sprite) is not { } uv) continue;
                        var k = layer.Keys[0];
                        var image = region(atlas, uv);
                        if (image != null) AddImage("title_light_" + layer.Sprite + "_" + placed.Count, image,
                            w / 2 + (k.X - k.Width / 2) * scale, h / 2 + (k.Y - k.Height / 2) * scale,
                            k.Width * scale, k.Height * scale, k.Alpha * 0.52f);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException)
            {
                warn($"[pal5] title lights unavailable: {ex.Message}");
            }
        }
        var logo = load(LogoAtlas(data), 0, 0, 1024, 512);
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
            var texture = load($"button{sheet}@", col * 128, row * 512, 128, 512);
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

        return (document.ToJsonString(), scale, logo != null);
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
        ["outlineSize"] = 2,
        ["outlineColor"] = new JsonArray(0.02, 0.06, 0.08, 0.95),
        ["shadowOffset"] = new JsonArray(2, 2),
        ["shadowColor"] = new JsonArray(0, 0, 0, 0.8f),
    };
}
