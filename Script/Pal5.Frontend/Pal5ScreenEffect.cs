namespace ManagedSharpDemo;

using System.Text.Json.Nodes;
using Pal4.Core.Formats;
using Pal5.Core.Formats;
using Pal5.Core.Game;
using UnrealSharp.Core;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.SharpDemo;
using UnrealSharp.UMG;

/// <summary>Compile retail screen-effect groups to JSON UMG tracks once per playback.</summary>
internal sealed class Pal5ScreenEffect : IDisposable
{
    private static readonly FName Enter = new("Enter");
    private readonly List<UTexture2D> _textures = new();
    private URuntimeJsonWidget? _overlay;

    public static Pal5ScreenEffect? CreateTitle(Pal5GameData data, float scale) =>
        Create(data, 943, scale, true);

    public static Pal5ScreenEffect? CreateMapName(Pal5GameData data, int id)
    {
        var size = UWidgetLayoutLibrary.ViewportSize;
        float scale = (float)(Math.Min(size.X / 1440, size.Y / 900) / Math.Max(0.001, UWidgetLayoutLibrary.ViewportScale));
        return Create(data, id, scale, false);
    }

    private static Pal5ScreenEffect? Create(Pal5GameData data, int groupId, float scale, bool title)
    {
        var result = new Pal5ScreenEffect();
        try
        {
            var (duration, cues) = data.Flash.Group(groupId);
            if (cues.Count == 0) return null;
            var children = new JsonArray();
            var tracks = new JsonArray();
            var images = new List<(string Id, UTexture2D Sheet, UTexture2D? Mask)>();
            var atlases = new Dictionary<string, DdsImage>(StringComparer.OrdinalIgnoreCase);
            var regions = new Dictionary<uint, UTexture2D>();
            float nameWidth = 0;
            UTexture2D Region(uint tag)
            {
                if (regions.TryGetValue(tag, out var cached)) return cached;
                // The atlas stored in uvlist wins over the Flash label. Two
                // main location titles overflow changjingMC into changjingF.
                var art = data.UvList.ResolveCard(tag) ?? throw new InvalidDataException($"Missing UV {tag}");
                string name = Path.GetFileName(art.Atlas.Replace('\\', '/'));
                if (!atlases.TryGetValue(name, out var image))
                {
                    byte[] bytes = data.LoadUiImage(name) ?? throw new InvalidDataException(name);
                    atlases[name] = image = DdsReader.Read(bytes);
                }
                int x0 = (int)Math.Round(art.U0 * image.Width), y0 = (int)Math.Round(art.V0 * image.Height);
                int width = (int)Math.Round((art.U1 - art.U0) * image.Width);
                int height = (int)Math.Round((art.V1 - art.V0) * image.Height);
                var region = Pal5TitleMenu.CreateRegion(image, x0, y0, width, height, result._textures)
                    ?? throw new InvalidDataException($"Invalid region {tag}");
                if (!title && name.StartsWith("changjing", StringComparison.OrdinalIgnoreCase))
                {
                    int first = width, last = -1;
                    for (int row = y0; row < y0 + height; row++)
                    for (int x = 0; x < width; x++)
                    {
                        if (image.Pixels[(row * image.Width + x0 + x) * 4 + 3] <= 32) continue;
                        first = Math.Min(first, x);
                        last = Math.Max(last, x);
                    }
                    nameWidth = Math.Max(nameWidth, last - first + 1);
                }
                return regions[tag] = region;
            }

            void Track(string id, string property, JsonArray keys) =>
                tracks.Add(new JsonObject { ["target"] = id, ["property"] = property, ["keys"] = keys });
            void Plate(string id, int value) => children.Add(new JsonObject
            {
                ["type"]="border", ["id"]=id, ["anchor"]="full",
                ["color"]=new JsonArray(value,value,value,1)
            });

            void Sprite(Pal5FlashLayer layer, bool hideAtTransition = false)
            {
                string id = $"sprite_{layer.Sprite}_{images.Count}";
                var first = layer.Keys[0];
                if (first.Width <= 0 || first.Height <= 0) return;
                images.Add((id, Region(layer.Sprite), layer.Mask == 0 ? null : Region(layer.Mask)));
                children.Add(new JsonObject
                {
                    ["type"]="image", ["id"]=id, ["anchor"]="center",
                    ["position"]=new JsonArray(first.X * scale, first.Y * scale),
                    ["size"]=new JsonArray(first.Width * scale, first.Height * scale)
                });
                var opacity = new JsonArray();
                var position = new JsonArray();
                var size = new JsonArray();
                var visibility = new JsonArray();
                if (first.Time > 0) visibility.Add(new JsonArray(0, "Collapsed"));
                visibility.Add(new JsonArray(first.Time, "HitTestInvisible"));
                if (hideAtTransition) visibility.Add(new JsonArray(duration, "Collapsed"));
                Track(id, "Visibility", visibility);
                foreach (var k in layer.Keys)
                {
                    // PAL5Q keeps static poses until frame 900 even though
                    // the entrance ends at 16s. UMG rejects out-of-clip keys.
                    if (hideAtTransition && k.Time > duration) break;
                    opacity.Add(new JsonArray(k.Time, k.Alpha));
                    position.Add(new JsonArray(k.Time, new JsonArray((k.X - first.X) * scale, (k.Y - first.Y) * scale)));
                    size.Add(new JsonArray(k.Time, new JsonArray(k.Width / first.Width, k.Height / first.Height)));
                }
                Track(id, "RenderOpacity", opacity);
                if (position.Count > 1)
                {
                    Track(id, "RenderTransform.Translation", position);
                    Track(id, "RenderTransform.Scale", size);
                }
                if (layer.Mask != 0)
                {
                    // The shader's reveal rate is estimated; the start times come from SED.
                    float span = title ? (data.Profile.ScriptedTitle ? 3.2f : 1.6f) : 1f;
                    Track(id, "Material.Threshold", [new JsonArray(first.Time, 1), new JsonArray(first.Time + span, 0)]);
                }
            }

            if (title)
            {
                // Both editions use 943 for the entrance and 944 for the
                // completed logo. Keep authored order within each group.
                Plate("black", 0);
                Track("black", "Visibility", [new JsonArray(0,"HitTestInvisible"), new JsonArray(duration,"Collapsed")]);
                bool prequel = data.Profile.ScriptedTitle;
                var entrance = prequel ? cues.Where(c => c.Id is >= 271 and <= 283)
                    : new[] { 21, 20, 22, 23 }.Select(id => cues.First(c => c.Id == id));
                foreach (var cue in entrance)
                {
                    var layers = data.Flash.Read(cue).OrderBy(l => l.Depth).ToArray();
                    if (layers.Length == 0) throw new InvalidDataException($"Missing title cue {cue.Id}");
                    foreach (var layer in layers) Sprite(layer, true);
                }

                // Bridge both groups at full white. LOGO3 is already on the menu beneath us.
                var next = data.Flash.Group(944).Cues;
                var glow = next.First(c => c.Id == (prequel ? 284 : 28));
                var highlight = data.Flash.Read(glow with { Start = duration + glow.Start }).Single();
                Sprite(highlight);
                Plate("white", 1);
                var fade = new JsonArray { new JsonArray(0, 0) };
                foreach (var k in data.Flash.Read(cues.First(c => c.Id == 30)).Single().Keys)
                    if (k.Time < duration) fade.Add(new JsonArray(k.Time, k.Alpha));
                var white = next.First(c => c.Id == 32);
                foreach (var k in data.Flash.Read(white with { Start = duration + white.Start }).Single().Keys)
                    fade.Add(new JsonArray(k.Time, k.Alpha));
                Track("white", "RenderOpacity", fade);
                duration = highlight.Keys[^1].Time;
                children.Add(new JsonObject { ["type"]="button", ["id"]="skip", ["anchor"]="full", ["text"]="",
                    ["normalColor"]=new JsonArray(0,0,0,0), ["hoverColor"]=new JsonArray(0,0,0,0),
                    ["pressedColor"]=new JsonArray(0,0,0,0) });
            }
            else
            {
                // Fit the two decorative cues to the ink, not the transparent
                // 512px title cell. Keep the lettering and its travel untouched.
                var layers = cues.SelectMany(c => data.Flash.Read(c).OrderBy(l => l.Depth)
                    .Select(layer => (c.Id, Layer: layer))).ToArray();
                foreach (var item in layers)
                    if (item.Id is not (16 or 17)) Region(item.Layer.Sprite);
                if (nameWidth <= 0)
                {
                    result.Dispose();
                    return null;
                }
                // The strip has about 1550 active texels. Leave a short tail on either side.
                var strip = layers.FirstOrDefault(item => item.Id == 16).Layer?.Keys[0] ?? default;
                float fit = Math.Min(1f, (nameWidth + 72) / 1550f);
                foreach (var (id, layer) in layers)
                {
                    if (id is 16 or 17)
                    {
                        float yScale = id == 17 ? MathF.Sqrt(fit) : 1;
                        for (int i = 0; i < layer.Keys.Count; i++)
                        {
                            var k = layer.Keys[i];
                            layer.Keys[i] = k with
                            {
                                X = strip.X + (k.X - strip.X) * fit, Width = k.Width * fit,
                                Y = strip.Y + (k.Y - strip.Y) * yScale, Height = k.Height * yScale
                            };
                        }
                    }
                    Sprite(layer);
                }
            }

            var layout = new JsonObject
            {
                ["root"] = new JsonObject { ["type"]="canvas", ["children"]=children },
                ["animations"] = new JsonObject { ["Enter"]=new JsonObject { ["duration"]=duration, ["tracks"]=tracks } }
            };
            string json = layout.ToJsonString();
            result._overlay = title ? URuntimeJsonWidgetLibrary.CreateJsonWidget(json, 210)
                : URuntimeJsonWidgetLibrary.CreatePassiveJsonWidget(json, 105);
            if (result._overlay == null) throw new InvalidOperationException("Cannot create effect overlay");
            foreach (var (id, sheet, mask) in images)
            {
                if (mask == null)
                {
                    if (!result._overlay.SetElementImage(id, sheet, 0, 0, 1, 1)) throw new InvalidOperationException(id);
                    continue;
                }
                var parent = UObject.StaticLoadObject<UMaterialInterface>(
                    "/Game/PAL5/Materials/M_Pal5TitleReveal.M_Pal5TitleReveal");
                if (parent == null) throw new InvalidDataException("Missing reveal material");
                var mid = MaterialLibrary.CreateDynamicMaterialInstance(parent)
                    ?? throw new InvalidOperationException("Missing reveal instance");
                mid.SetTextureParameterValue(new FName("Sheet"), sheet);
                mid.SetTextureParameterValue(new FName("Silhouette"), mask);
                if (!result._overlay.SetElementMaterial(id, mid)) throw new InvalidOperationException(id);
            }
            if (!result._overlay.PlayJsonAnimation(Enter)) throw new InvalidOperationException("Cannot play effect");
            UnrealSharp.Log.UnrealLogger.Log("Pal5", $"[pal5] screen effect {groupId}: {images.Count} layers, {duration:0.00}s");
            return result;
        }
        catch (Exception error)
        {
            result.Dispose();
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] screen effect {groupId} skipped: {error.Message}");
            return null;
        }
    }

    public bool ShouldDismiss() => _overlay == null || _overlay.ConsumeClickedButton(out _) ||
        !_overlay.IsJsonAnimationActive(Enter);

    public void Dispose()
    {
        if (_overlay != null) URuntimeJsonWidgetLibrary.RemoveJsonWidget(_overlay);
        _overlay = null;
        foreach (var texture in _textures) UPal3AssetHelper.ReleaseTransientAsset(texture);
        _textures.Clear();
    }
}
