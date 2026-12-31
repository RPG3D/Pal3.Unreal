using PalUiFramework;
using System.Text.Json.Nodes;
using Pal5.Core.Formats;
using Pal5.Core.Game;

namespace Pal5.UI.Frontend;

public enum ScreenEffectKind { Title, MapName, CameraSe }

/// <summary>Compile the original SED groups to the same named channels on all hosts.</summary>
public sealed class ScreenEffectLayout
{
    public const string TitleReveal = "UI.TitleReveal";

    // One instance per masked layer, including repeated references to the same sheet.
    public UiPageSpec Page()
    {
        var images = new Dictionary<string, UiImageSource>(StringComparer.Ordinal);
        foreach (var (id, sheet, mask) in Images)
        {
            UiMaterial? material = null;
            if (mask != 0)
            {
                material = new UiMaterial(TitleReveal);
                material.SetTexture("Mask", mask);
                material.SetFloat("Threshold", 1f);
            }
            images.Add(id, new UiImageSource(sheet, material));
        }
        // Bind images and sample frame zero before showing the page. Story time drives this clip.
        var layer = Kind switch
        {
            ScreenEffectKind.Title => UiLayer.Transition,
            ScreenEffectKind.MapName => UiLayer.SceneLabel,
            _ => UiLayer.SceneEffect
        };
        return new UiPageSpec(Kind == ScreenEffectKind.Title ? "TitleIntro" : Kind.ToString(), Json, layer,
            Kind == ScreenEffectKind.Title ? UiInteraction.Modal : UiInteraction.Passive,
            images: images, initialClip: "Enter");
    }

    public ScreenEffectKind Kind { get; }
    public string Json { get; }
    public float Duration { get; }
    public IReadOnlyList<(string Id, uint Sheet, uint Mask)> Images { get; }

    private ScreenEffectLayout(ScreenEffectKind kind, string json, float duration, List<(string, uint, uint)> images)
    {
        Kind = kind;
        Json = json;
        Duration = duration;
        Images = images;
    }

    // The white silhouette in group 944 has the same bounds as the completed logo.
    // The HUD can replay just this layer without the title's full-screen flash.
    public static Pal5FlashLayer LogoHighlight(Pal5GameData data, float? transition = null)
    {
        int id = data.Profile.ScriptedTitle ? 284 : 28;
        var cue = data.Flash.Group(944).Cues.First(c => c.Id == id);
        return data.Flash.Read(cue with { Start = transition is float t ? t + cue.Start : 0 }).Single();
    }

    public static ScreenEffectLayout? Build(Pal5GameData data, int groupId, float scale, ScreenEffectKind kind)
    {
        bool title = kind == ScreenEffectKind.Title;
        var images = new List<(string, uint, uint)>();
        var (duration, cues) = data.Flash.Group(groupId);
        if (cues.Count == 0 || duration <= 0) return null;
        var children = new JsonArray();
        var tracks = new JsonArray();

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
            if (first.Width <= 0 || first.Height <= 0 || (hideAtTransition && first.Time >= duration)) return;
            images.Add((id, layer.Sprite, layer.Mask));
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
                // A short SED can end before a reveal completes. Keep its rate and sample
                // the last in-range value so both managed and native parsers accept the clip.
                float end = Math.Min(first.Time + span, duration);
                var threshold = new JsonArray { new JsonArray(first.Time, 1) };
                if (end > first.Time)
                    threshold.Add(new JsonArray(end, end >= first.Time + span ? 0 : 1 - (end - first.Time) / span));
                Track(id, "Material.Threshold", threshold);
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

            if (images.Count == 0) return null; // Never leave the black plate up with no entrance art.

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
            // Do not suppress the textual map name for an effect containing only smoke.
            if (kind == ScreenEffectKind.MapName && !layers.Any(layer => IsNameArt(layer.Sprite))) return null;
            // SED cue order can put one location-lettering cue before the
            // cloud and smoke cues (e.g. group 1674); keep name art on top.
            foreach (var layer in layers.Where(l => !IsNameArt(l.Sprite)).Concat(layers.Where(l => IsNameArt(l.Sprite))))
                Sprite(layer);
            if (images.Count == 0) return null;
        }

        var layout = new JsonObject
        {
            ["root"] = new JsonObject { ["type"]="canvas", ["children"]=children },
            ["animations"] = new JsonObject { ["Enter"]=new JsonObject { ["duration"]=duration, ["tracks"]=tracks } }
        };
        string json = layout.ToJsonString();
        return new ScreenEffectLayout(kind, json, duration, images);
    }
}
