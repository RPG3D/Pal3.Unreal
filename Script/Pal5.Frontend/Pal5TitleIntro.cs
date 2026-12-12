namespace ManagedSharpDemo;

using System.Globalization;
using System.Text.Json.Nodes;
using Pal5.Core.Game;
using UnrealSharp.Core;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.SharpDemo;

/// <summary>Opening reveal (trace 2500634), then the white transition over LOGO3.</summary>
internal sealed class Pal5TitleIntro : IDisposable
{
    private static readonly FName Enter = new("Enter");
    private readonly List<UTexture2D> _textures = new();
    private URuntimeJsonWidget? _overlay;
    private readonly record struct Key(float Frame, float Alpha, float Width, float Height);

    private static Key[] Read(Pal5GameData data, string layer)
    {
        using var reader = new StreamReader(data.Vfs.OpenRead($"/flash/EXJ_BTJM_nvwoLOGO_{layer}.log"));
        var keys = new List<Key>();
        while (reader.ReadLine() is { } header)
        {
            if (string.IsNullOrWhiteSpace(header)) continue;
            string[] fields = header.Split(';');
            if (fields.Length < 6) throw new InvalidDataException(layer);
            float Parse(string? value) => float.Parse(value ?? "", CultureInfo.InvariantCulture);
            float bottom = Parse(reader.ReadLine()), top = Parse(reader.ReadLine());
            float right = Parse(reader.ReadLine()), left = Parse(reader.ReadLine());
            if (fields[4] == "99999999") break;
            keys.Add(new Key(Parse(fields[4]), Parse(fields[5]) / 100, right - left, bottom - top));
        }
        if (keys.Count < 2) throw new InvalidDataException(layer);
        return keys.ToArray();
    }

    private static JsonObject Animation(Pal5GameData data)
    {
        // Draw 2500634 uses the first 15 frames of nvwo1. Timing is an
        // estimate; the subsequent white/glow tracks use the retail keys.
        const float reveal = 1.6f;
        static float Time(Key k) => reveal + (k.Frame - 1) / 30f;
        var bird = Read(data, "nvwo1");
        var flash = Read(data, "2_baiguang2");
        var glow = Read(data, "2_logobai");
        var tracks = new JsonArray();
        void Add(string id, string property, JsonArray keys, string ease = "Linear") =>
            tracks.Add(new JsonObject { ["target"] = id, ["property"] = property, ["ease"] = ease, ["keys"] = keys });

        var scaleKeys = new JsonArray();
        for (int i = 1; i < bird.Length; i++)
        {
            var a = bird[i - 1];
            var b = bird[i];
            if (i == 1) scaleKeys.Add(new JsonArray(0, new JsonArray(a.Width / 1024, a.Height / 512)));
            float frame = Math.Min(16, b.Frame);
            float t = (frame - a.Frame) / Math.Max(1, b.Frame - a.Frame);
            scaleKeys.Add(new JsonArray((frame - 1) * reveal / 15,
                new JsonArray(float.Lerp(a.Width, b.Width, t) / 1024, float.Lerp(a.Height, b.Height, t) / 512)));
            if (frame >= 16) break;
        }
        Add("phoenix", "Material.Threshold", [new JsonArray(0, 1), new JsonArray(reveal, 0)]);
        Add("phoenix", "RenderTransform.Scale", scaleKeys);
        foreach (string layer in new[] { "black", "phoenix" })
            Add(layer, "Visibility", [new JsonArray(0, "HitTestInvisible"), new JsonArray(reveal, "Collapsed")]);

        var whiteKeys = new JsonArray { new JsonArray(0, 0), new JsonArray(reveal * 0.88f, 0) };
        foreach (var k in flash) whiteKeys.Add(new JsonArray(Time(k), k.Alpha));
        Add("white", "RenderOpacity", whiteKeys);
        var glowKeys = new JsonArray();
        foreach (var k in glow) glowKeys.Add(new JsonArray(Time(k), k.Alpha));
        Add("glow", "RenderOpacity", glowKeys);
        return new JsonObject { ["duration"] = Time(glow[^1]), ["tracks"] = tracks };
    }

    public static Pal5TitleIntro? Create(Pal5GameData data, float scale, float x, float y, float w, float h)
    {
        var intro = new Pal5TitleIntro();
        try
        {
            var parent = UObject.StaticLoadObject<UMaterialInterface>(
                "/Game/PAL5/Materials/M_Pal5TitleReveal.M_Pal5TitleReveal");
            if (parent == null) throw new InvalidDataException("Missing title reveal material");
            var sheet = Pal5TitleMenu.LoadAtlasRegion(data, "EXJ_BTJM_nvwoLOGO1@", 1024, 0, 1024, 512, intro._textures);
            var mask = Pal5TitleMenu.LoadAtlasRegion(data, "EXJ_BTJM_nvwoLOGO2@", 1024, 0, 1024, 512, intro._textures);
            var glow = Pal5TitleMenu.LoadAtlasRegion(data, "EXJ_BTJM_nvwoLOGO_bai@", 0, 0, 1024, 512, intro._textures);
            if (sheet == null || mask == null || glow == null) throw new InvalidDataException("Missing title sheet");
            var reveal = MaterialLibrary.CreateDynamicMaterialInstance(parent)
                ?? throw new InvalidOperationException("Missing reveal instance");
            reveal.SetTextureParameterValue(new FName("Sheet"), sheet);
            reveal.SetTextureParameterValue(new FName("Silhouette"), mask);

            // Transparent skip button consumes the tap without activating a menu item.
            var layout = new JsonObject { ["animations"] = new JsonObject { ["Enter"] = Animation(data) }, ["root"] = new JsonObject
            {
                ["type"] = "canvas",
                ["children"] = new JsonArray
                {
                    new JsonObject { ["type"]="border", ["id"]="black", ["anchor"]="full",
                        ["color"]=new JsonArray(0,0,0,1) },
                    new JsonObject { ["type"]="image", ["id"]="phoenix", ["anchor"]="center",
                        ["position"]=new JsonArray(-8 * scale, -126 * scale), ["size"]=new JsonArray(w,h) },
                    new JsonObject { ["type"]="image", ["id"]="glow", ["position"]=new JsonArray(x,y),
                        ["size"]=new JsonArray(w,h) },
                    new JsonObject { ["type"]="border", ["id"]="white", ["anchor"]="full",
                        ["color"]=new JsonArray(1,1,1,1) },
                    new JsonObject { ["type"]="button", ["id"]="skip", ["anchor"]="full", ["text"]="",
                        ["normalColor"]=new JsonArray(0,0,0,0), ["hoverColor"]=new JsonArray(0,0,0,0),
                        ["pressedColor"]=new JsonArray(0,0,0,0) }
                }
            }};
            intro._overlay = URuntimeJsonWidgetLibrary.CreateJsonWidget(layout.ToJsonString(), 210)
                ?? throw new InvalidOperationException("Missing intro overlay");
            if (!intro._overlay.SetElementMaterial("phoenix", reveal) ||
                !intro._overlay.SetElementImage("glow", glow, 0, 0, 1, 1) ||
                !intro._overlay.PlayJsonAnimation(Enter))
                throw new InvalidOperationException("Cannot bind title animation");
            return intro;
        }
        catch (Exception error)
        {
            intro.Dispose();
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] intro skipped: {error.Message}");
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
