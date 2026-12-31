using Pal5.UI.Frontend;
namespace ManagedPalUnreal;

using Pal5.Core.Formats;
using Pal5.Core.Game;
using UnrealSharp.Core;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using PalUnreal.UI;
using UnrealSharp.PalUnreal;
using UnrealSharp.UMG;

/// <summary>Resolve SED textures and keep them alive for the shared player.</summary>
internal sealed class Pal5ScreenEffect : IDisposable
{
    private readonly List<UTexture2D> _textures = new();
    private ScreenEffectPlayer? _player;

    public static Pal5ScreenEffect? CreateTitle(Pal5GameData data, float scale) =>
        Create(data, 943, scale, ScreenEffectKind.Title);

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
            var plan = ScreenEffectLayout.Build(data, groupId, scale, kind);
            if (plan == null) return null;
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

            if (mapName)
            {
                foreach (var (_, tag, _) in plan.Images) Region(tag);
                if (!hasNameArt) { result.Dispose(); return null; }
            }
            result._player = new ScreenEffectPlayer(new UnrealPalUi(Region), plan);
            UnrealSharp.Log.UnrealLogger.Log("Pal5", $"[pal5] screen effect {groupId}: {plan.Images.Count} layers, {plan.Duration:0.00}s");
            return result;
        }
        catch (Exception error)
        {
            result.Dispose();
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] screen effect {groupId} skipped: {error.Message}");
            return null;
        }
    }

    public void AdvanceAnimations(float delta) => _player?.Advance(delta);

    public bool ShouldDismiss() => _player == null || _player.Done;

    public void Dispose()
    {
        _player?.Dispose();
        _player = null;
        foreach (var texture in _textures) UPal3AssetHelper.ReleaseTransientAsset(texture);
        _textures.Clear();
    }
}
