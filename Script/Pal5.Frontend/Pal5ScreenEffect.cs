namespace ManagedSharpDemo;

using System.Text.Json.Nodes;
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

    private enum ScreenEffectKind { Title, MapName, CameraSe }

    public static Pal5ScreenEffect? CreateTitle(Pal5GameData data, float scale) =>
        Create(data, 943, scale, ScreenEffectKind.Title);

    // The white silhouette in group 944 has the same bounds as the completed logo.
    // The HUD can replay just this layer without the title's full-screen flash.
    internal static Pal5FlashLayer LogoHighlight(Pal5GameData data, float? transition = null)
    {
        int id = data.Profile.ScriptedTitle ? 284 : 28;
        var cue = data.Flash.Group(944).Cues.First(c => c.Id == id);
        return data.Flash.Read(cue with { Start = transition is float t ? t + cue.Start : 0 }).Single();
    }

    public static Pal5ScreenEffect? CreateMapName(Pal5GameData data, int id) =>
        Create(data, id, ViewportScale(), ScreenEffectKind.MapName);

    public static Pal5ScreenEffect? CreateCameraEffect(Pal5GameData data, int id) =>
        Create(data, id, ViewportScale(), ScreenEffectKind.CameraSe);

    private static float ViewportScale()
    {
        var size = UWidgetLayoutLibrary.ViewportSize;
        return (float)(Math.Min(size.X / 1440, size.Y / 900) / Math.Max(0.001, UWidgetLayoutLibrary.ViewportScale));
    }

    private static Pal5ScreenEffect? Create(Pal5GameData data, int groupId, float scale, ScreenEffectKind kind)
    {
        bool title = kind == ScreenEffectKind.Title;
        bool mapName = kind == ScreenEffectKind.MapName;
        var result = new Pal5ScreenEffect();
        try
        {
            var (duration, cues) = data.Flash.Group(groupId);
            if (cues.Count == 0) return null;
            var children = new JsonArray();
            var tracks = new JsonArray();
            var images = new List<(string Id, UTexture2D Sheet, UTexture2D? Mask)>();
            var regions = new Dictionary<uint, UTexture2D>();
            bool hasNameArt = false;
            UTexture2D Region(uint tag)
            {
                if (regions.TryGetValue(tag, out var cached)) return cached;
                // The atlas stored in uvlist wins over the Flash label. Two
                // main location titles overflow changjingMC into changjingF.
                var art = data.UvList.ResolveCard(tag) ?? throw new InvalidDataException($"Missing UV {tag}");
                string atlas = art.Atlas.Replace('\\', '/');
                string name = Path.GetFileName(atlas);
                var region = Pal5NativeTexture.Region(data, atlas,
                    new FVector4(art.U0, art.V0, art.U1 - art.U0, art.V1 - art.V0), true, result._textures, out var info)
                    ?? throw new InvalidDataException($"Invalid region {tag}");
                if (!title && name.StartsWith("changjing", StringComparison.OrdinalIgnoreCase))
                    hasNameArt |= info.VisibleWidth > 0;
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
                // PAL5Q keeps static poses until frame 900/3000 even though
                // the screen-effect clip ends earlier. UMG rejects keys past
                // the clip duration, so clip non-title layers to the SED time.
                var keys = title ? layer.Keys : layer.Keys.Where(k => k.Time >= 0 && k.Time <= duration).ToList();
                if (keys.Count == 0) return;
                var first = keys[0];
                if (first.Width <= 0 || first.Height <= 0) return;
                images.Add((id, Region(layer.Sprite), layer.Mask == 0 ? null : Region(layer.Mask)));
                var image = new JsonObject
                {
                    ["type"]="image", ["id"]=id, ["anchor"]="center",
                    ["position"]=new JsonArray(first.X * scale, first.Y * scale),
                    ["size"]=new JsonArray(first.Width * scale, first.Height * scale)
                };
                // Only camera SED effects consume the Flash colour transform;
                // map names/title art keep their previously verified tint.
                if (kind == ScreenEffectKind.CameraSe)
                    image["color"] = new JsonArray(layer.Tint.X, layer.Tint.Y, layer.Tint.Z, 1);
                children.Add(image);
                var opacity = new JsonArray();
                var position = new JsonArray();
                var size = new JsonArray();
                var visibility = new JsonArray();
                if (first.Time > 0) visibility.Add(new JsonArray(0, "Collapsed"));
                visibility.Add(new JsonArray(first.Time, "HitTestInvisible"));
                if (hideAtTransition) visibility.Add(new JsonArray(duration, "Collapsed"));
                Track(id, "Visibility", visibility);
                foreach (var k in keys)
                {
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
                var highlight = LogoHighlight(data, duration);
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
                // Keep the authored travel and extent of both the strip and
                // smoke. The atlas alpha only determines whether a title exists.
                bool IsNameArt(uint sprite)
                {
                    var art = data.UvList.ResolveCard(sprite);
                    if (art == null) return false;
                    string atlas = art.Atlas.Replace('\\', '/');
                    return Path.GetFileName(atlas).StartsWith("changjing", StringComparison.OrdinalIgnoreCase);
                }
                var layers = new List<Pal5FlashLayer>();
                foreach (var cue in cues)
                    layers.AddRange(data.Flash.Read(cue).OrderBy(l => l.Depth));
                // SED cue order can put one location-lettering cue before the
                // cloud and smoke cues (e.g. group 1674); keep name art on top.
                foreach (var layer in layers.Where(l => !IsNameArt(l.Sprite)).Concat(layers.Where(l => IsNameArt(l.Sprite))))
                    Sprite(layer);
                if (images.Count == 0 || (mapName && !hasNameArt))
                {
                    result.Dispose();
                    return null;
                }
            }

            var layout = new JsonObject
            {
                ["root"] = new JsonObject { ["type"]="canvas", ["children"]=children },
                ["animations"] = new JsonObject { ["Enter"]=new JsonObject { ["duration"]=duration, ["tracks"]=tracks } }
            };
            string json = layout.ToJsonString();
            result._overlay = title ? URuntimeJsonWidgetLibrary.CreateJsonWidget(json, 210)
                : URuntimeJsonWidgetLibrary.CreatePassiveJsonWidget(json, mapName ? 105 : 106);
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
