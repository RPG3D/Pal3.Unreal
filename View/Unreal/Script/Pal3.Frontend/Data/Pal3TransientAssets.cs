using ManagedPalUnreal.Rendering;
using Pal.Rendering;
using UnrealSharp.CoreUObject;
using UnrealSharp.PalUnreal;

namespace Pal3.Game.Data;

public static class Pal3TransientAssets
{
    // Textures and material instances may still be in use by UI and actors
    // when the scene lookup tables are cleared.
    private static readonly OwnerTrackedResources<UObject> Assets =
        new(UPal3AssetHelper.ReleaseTransientAsset, UnrealTextureBackend.RequestCollection);

    internal static void Track(object owner, UObject? asset) => Assets.Track(owner, asset);
    internal static void Release(UObject? asset) => Assets.Release(asset);
    internal static void CollectAfterSceneUnload()
    {
        Assets.RequestCollectionAfterNextFullGc();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false);
    }

    public static void Tick() => Assets.Tick();
    public static void ReleaseSession() => Assets.Clear();
}
