using Engine.Core.Abstraction;
using Engine.Core.Implementation;
using Pal3.Game.Data;
using Pal3.Rendering;
using UnrealSharp.Core;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.PalUnreal;
using UnrealSharp.ProceduralMeshComponent;
using V3 = System.Numerics.Vector3;

namespace Engine.Renderer;

/// <summary>Keep the SCN sky centred on the camera, independent of its rotation.</summary>
internal sealed class Pal3SkyRenderer : TickableGameEntityScript
{
    internal const float RadiusCm = 200000f;
    private readonly List<UMaterialInterface> _materials = new();
    private UETransform _eye = null!;

    internal bool TryInit(UETransform eye, ITexture2D[] faces)
    {
        _eye = eye;
        Transform.Position = eye.Position;
        var mesh = GameEntity.Actor.AddComponentByClass<UProceduralMeshComponent>(false, new FTransform());
        if (!mesh.IsValid()) return false;
        mesh!.SetVisibility(false);
        mesh.CastShadow = false;
        for (int i = 0; i < faces.Length; ++i)
        {
            var face = faces[i];
            if (face.Width <= 0 || face.Height <= 0 ||
                face.NativeObject is not UTexture2D texture || !texture.IsValid()) return false;
            var material = UPal3AssetHelper.CreatePal3Material();
            if (!material.IsValid()) return false;
            _materials.Add(material!);
            Pal3TransientAssets.Track(this, material);
            UPal3AssetHelper.SetVectorParameter(material, new FName("TintColor"), new FLinearColor(1, 1, 1, 1));
            UPal3AssetHelper.SetScalarParameter(material, new FName("LightingMode"), 0f);
            UPal3AssetHelper.BindTexture(material, new FName("Pal3Tex"), texture);
            var (center, right, up) = Pal3Sky.Basis(i);
            // UE's PAL3 texture wrapper cannot clamp its sampler. Sample at texel centres.
            float left = .5f / face.Width;
            float top = .5f / face.Height;
            if (TextureCoordinates.HasBottomUpEffectRows(face)) top = 1f - top;
            UPal3DebugOverlay.CreateProceduralSection(mesh, i,
                new[] { Point(center-right+up), Point(center+right+up), Point(center+right-up), Point(center-right-up) },
                new[] { 0, 2, 1, 0, 3, 2 }, Array.Empty<FVector>(),
                new FVector2D[] { new(left, top), new(1-left, top), new(1-left, 1-top), new(left, 1-top) },
                Array.Empty<FVector2D>(), false);
            mesh.SetMaterial(i, material);
        }
        mesh.SetVisibility(true);
        return true;
    }

    private static FVector Point(V3 point) => SceneCoordinates.ToUeDirection(point * RadiusCm);

    protected override void OnLateUpdateGameEntity(float deltaTime) => Transform.Position = _eye.Position;

    protected override void OnDisableGameEntity()
    {
        foreach (var material in _materials) Pal3TransientAssets.Release(material);
        _materials.Clear();
    }
}
