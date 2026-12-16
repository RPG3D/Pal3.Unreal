using Engine.Core.Abstraction;
using Pal3.Core.Primitives;
using Color = Pal3.Core.Primitives.Color;
using Pal3.Game.Data;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.SharpDemo;

namespace Pal3.Game.Rendering.Material;

/// <summary>One live mesh section owns one UE material instance. No prefab or clone pool.</summary>
public sealed class Pal3Surface : IDisposable
{
    // Order matches CreatePal3MaterialBlend and make_pal3_materials.py respectively.
    private enum Blend { Opaque, Additive, Translucent, Masked }
    private enum Lighting { Sprite, Baked, Actor, Geometry, Prop }
    private readonly Lighting _lighting;
    private readonly RendererType _renderer;
    private readonly UTexture2D? _lightmap;
    private readonly Color _tint;
    private Blend _blend;
    internal UMaterialInterface? UeMaterial { get; private set; }
    internal bool UsesMv3TextureCoordinates => _renderer == RendererType.Mv3;
    internal bool IsCvd => _renderer == RendererType.Cvd;
    internal bool FlipMainTextureV { get; private set; }
    internal event Action? MeshBindingChanged;
    public static int SetTextureCalls { get; private set; }
    public static int BindFailures { get; private set; }

    private Pal3Surface(RendererType renderer, ITexture2D? lightmap, Color tint, Blend blend)
    {
        _renderer = renderer;
        _tint = tint;
        _lightmap = lightmap?.NativeObject as UTexture2D;
        _lighting = _lightmap != null ? Lighting.Baked : renderer switch
        {
            RendererType.Mv3 or RendererType.Msh => Lighting.Actor,
            RendererType.Cvd => Lighting.Prop,
            _ => Lighting.Geometry
        };
        CreateInstance(blend);
    }

    public static Pal3Surface Create(RendererType renderer,
        (string name, ITexture2D texture) mainTexture, (string name, ITexture2D texture) shadowTexture,
        Color tintColor, GameBoxBlendFlag blendFlag)
    {
        var material = new Pal3Surface(renderer, shadowTexture.texture, tintColor,
            SelectBlend(renderer, mainTexture.name, blendFlag));
        material.FlipMainTextureV = renderer switch
        {
            RendererType.Mv3 => TextureCoordinates.FlipCharacterV(mainTexture.texture, fallback: true),
            RendererType.Msh => TextureCoordinates.FlipCharacterV(mainTexture.texture,
                fallback: mainTexture.name?.EndsWith(".tga", StringComparison.OrdinalIgnoreCase) == true),
            _ => false
        };
        material.SetMainTexture(mainTexture.texture);
        return material;
    }

    private static Blend SelectBlend(RendererType renderer, string? name, GameBoxBlendFlag flag)
    {
        if (flag == GameBoxBlendFlag.InvertColorBlend) return Blend.Additive;
        if (flag != GameBoxBlendFlag.AlphaBlend) return Blend.Opaque;
        // The original PAL3 material table marks a few translucent surfaces as cutouts.
        if (renderer == RendererType.Cvd || (!ActivePal3.IsPal3A &&
            name?.ToLowerInvariant() is "m23-3-05.tga" or "q08qn10-05.tga" or "m25-2-05.tga"))
            return Blend.Translucent;
        return Blend.Masked;
    }

    public static Pal3Surface Water(ITexture2D texture, ITexture2D? lightmap, bool opaque)
    {
        var material = new Pal3Surface(RendererType.Pol, lightmap, Color.White,
            opaque || texture.FirstPixelAlpha >= 0.9f ? Blend.Opaque : Blend.Translucent);
        material.SetMainTexture(texture);
        return material;
    }

    private void CreateInstance(Blend blend)
    {
        var next = UPal3AssetHelper.CreatePal3MaterialBlend((int)blend)
            ?? throw new InvalidOperationException($"PAL3 material unavailable: {blend}");
        Pal3TransientAssets.Track(this, next);
        Pal3TransientAssets.Release(UeMaterial);
        UeMaterial = next;
        _blend = blend;
        if (_lightmap != null) UPal3AssetHelper.BindTexture(next, new("ShadowTex"), _lightmap);
        UPal3AssetHelper.SetScalarParameter(next, new("LightingMode"), (float)_lighting);
        BindColor("TintColor", _tint);
    }

    internal void SetPropColors(GameBoxMaterial source)
    {
        BindColor("PropDiffuse", source.Diffuse);
        BindColor("PropAmbient", source.Ambient);
        BindColor("PropEmission", source.Emissive);
    }

    private void BindColor(string name, Color c)
        => UPal3AssetHelper.SetVectorParameter(UeMaterial, new(name), new(c.R, c.G, c.B, c.A));

    internal void SetMainTexture(ITexture2D? texture)
    {
        if (UeMaterial == null) return;
        ++SetTextureCalls;
        if (texture?.NativeObject is UTexture2D native)
            UPal3AssetHelper.BindTexture(UeMaterial, new("Pal3Tex"), native);
        else
            ++BindFailures;
    }

    internal void ChangeMv3Texture(ITexture2D texture, bool hasAlpha)
    {
        if (UeMaterial == null || texture == null) return;
        var blend = hasAlpha ? Blend.Masked : Blend.Opaque;
        if (blend != _blend) CreateInstance(blend);
        SetMainTexture(texture);
        FlipMainTextureV = TextureCoordinates.FlipCharacterV(texture, fallback: true);
        MeshBindingChanged?.Invoke();
    }

    public void Dispose()
    {
        MeshBindingChanged = null;
        Pal3TransientAssets.Release(UeMaterial);
        UeMaterial = null;
    }
}
