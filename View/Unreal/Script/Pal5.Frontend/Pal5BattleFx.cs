using Pal.Rendering;
using ManagedPalUnreal.Rendering;
using System.Numerics;
using Pal5.Core.Game;
using Pal5.Runtime;
using UnrealSharp;
using UnrealSharp.Core;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeAssets;
using UnrealSharp.PalUnreal;

namespace ManagedPalUnreal;

// Reuse the warning and swing meshes and keep skill effects separate from Lua.
internal sealed class Pal5BattleFx : IDisposable
{
    private static readonly FName Tint = new("Tint");
    private readonly AActor _owner;
    private readonly UTexture2D _texture;
    private readonly Band _warning, _swing;
    private readonly Pal5EffectView _skills;
    private bool _spinning;
    private sealed record Band(UStaticMeshComponent Mesh, UMaterialInstanceDynamic Material);

    public Pal5BattleFx(AActor owner, Pal5TextureCache textures, Pal5GameData data)
    {
        _owner = owner;
        _skills = new(owner, textures, data);
        var pixels = new byte[64 * 64 * 4];
        for (int i = 0; i < 4096; i++)
        {
            float y = i / 64 / 63f;
            float glow = MathF.Exp(-MathF.Abs(y - .74f) * 8) + .42f * MathF.Pow(y, 2);
            pixels[i * 4] = pixels[i * 4 + 1] = pixels[i * 4 + 2] = 255;
            pixels[i * 4 + 3] = (byte)(255 * Math.Clamp(glow * Math.Min(1, (1 - y) * 6), 0, 1));
        }
        _texture = UnrealTextureBackend.Instance.Upload(new RgbaTexture(64, 64, pixels, mipmaps: true))
            ?? throw new InvalidOperationException("Cannot create combat gradient");
        try
        {
            _warning = Build(true);
            _swing = Build(false);
        }
        catch { Dispose(); throw; }
    }

    private Band Build(bool circle)
    {
        var material = Pal5SurfaceMaterial.Create("effect", _texture);
        const int steps = 64;
        List<FVector> vertices = [];
        List<FVector2D> uv = [];
        List<int> indices = [];
        for (int i = 0; i <= steps; i++)
        {
            float t = i / (float)steps;
            float a = (t - .5f) * (circle ? MathF.Tau : 2.85f);
            var (sin, cos) = MathF.SinCos(a);
            float width = circle ? .18f : .38f * MathF.Sin(t * MathF.PI);
            float z = circle ? 0 : sin * .14f;
            vertices.Add(new FVector(cos * (1 - width), sin * (1 - width), z));
            vertices.Add(new FVector(cos, sin, z));
            uv.Add(new FVector2D(t, 0));
            uv.Add(new FVector2D(t, 1));
            int k = i * 2;
            if (i > 0) indices.AddRange([k - 2, k - 1, k, k, k - 1, k + 1]);
        }
        var mesh = URuntimeStaticMeshLibrary.BuildStaticMesh(vertices, indices,
            Enumerable.Repeat(new FVector(0, 0, 1), vertices.Count).ToArray(),
            Enumerable.Repeat(new FVector4(1, 0, 0, 1), vertices.Count).ToArray(), uv,
            Array.Empty<FVector2D>(), Array.Empty<FVector2D>(), Array.Empty<FVector2D>(), Array.Empty<FColor>(),
            new[] { indices.Count }, new UMaterialInterface[] { material })
            ?? throw new InvalidOperationException("Cannot create combat arc");
        var part = URuntimeStaticMeshLibrary.AttachStaticMesh(_owner, mesh, new[] { FTransform.Identity }, false)
            ?? throw new InvalidOperationException("Cannot attach combat arc");
        part.CastShadow = false;
        part.SetVisibility(false);
        return new(part, material);
    }

    private static void Place(Band band, BattleFighter f, float radius, float height, float spin, FLinearColor color)
    {
        Vector3 p = f.Pose.Position;
        var facing = f.Pose.Facing;
        float half = (-MathF.Atan2(facing.X, facing.Y) + spin) / 2;
        var tr = new FTransform(new FQuat(0, 0, MathF.Sin(half), MathF.Cos(half)),
            Pal5SceneView.Pal5ToUnreal(p.X, p.Y + height, p.Z), new FVector(radius, radius, radius));
        band.Mesh.SetWorldTransform(tr, false, out _, true);
        band.Material.SetVectorParameterValue(Tint, color);
        band.Mesh.SetVisibility(true);
    }

    public void Update(Pal5Battle b)
    {
        var hero = b.Hero;
        bool spin = hero.Phase == BattlePhase.Skill && hero.Skill == BattleSkill.SpiritSpin;
        if (spin)
        {
            // Retail chain 543 runs for nine seconds. Keep the caster's opening
            // (542) and each target's impact (550) on our one-second action.
            _skills.Sample(0, 542, hero.Pose.Position, hero.Time * 3, .48f);
            if (hero.Time >= hero.Impact)
                for (int i = 0; i < b.Enemies.Count; ++i)
                {
                    var victim = b.Enemies[i];
                    if (victim.HitByLastStrike)
                        _skills.Sample(i + 1, 550, victim.Pose.Position, hero.Time - hero.Impact);
                }
        }
        else if (_spinning) _skills.HideAll();
        _spinning = spin;
        if (b.Threat is { } e && !b.Over)
        {
            var tint = e.Phase switch
            {
                BattlePhase.Yellow => new FLinearColor(5, 2.8f, .02f, 1),
                BattlePhase.Red => new FLinearColor(5, .06f, .025f, 1),
                _ => new FLinearColor(1.7f, 2, 2.5f, .94f)
            };
            Place(_warning, e, e.Radius + 10 + 35 * (1 - e.Warning), 8 + 13 * e.Warning, 0, tint);
        }
        else if (!spin && hero.Phase == BattlePhase.Skill && hero.Time < hero.Impact)
            Place(_warning, hero, 28 + 85 * hero.Time / hero.Impact, 10, 0, new FLinearColor(.1f, 2.6f, 2, .9f));
        else _warning.Mesh.SetVisibility(false);

        if (!spin && hero.Phase is BattlePhase.Slash or BattlePhase.Combo or BattlePhase.Skill)
        {
            bool skill = hero.Phase == BattlePhase.Skill;
            float t = (hero.Time / hero.Duration - .2f) * 1.65f;
            float a = Math.Max(0, MathF.Sin(Math.Clamp(t, 0, 1) * MathF.PI));
            Place(_swing, hero, skill ? 65 + 50 * t : 49 + 14 * t, 26,
                (t - .5f) * (skill ? 8 : hero.Phase == BattlePhase.Combo ? -2 : 2),
                skill ? new FLinearColor(.3f, 3, 2.4f, a) : new FLinearColor(2.6f, 1.8f, .85f, a));
        }
        else if (hero.Phase == BattlePhase.Parry || b.Feedback == BattleEvent.Deflected && b.FeedbackTime < .27f)
            Place(_swing, hero, 32, 25, 0, new FLinearColor(.48f, 2.8f, 3, 1));
        else _swing.Mesh.SetVisibility(false);
    }

    public void Dispose()
    {
        _skills.Dispose();
        _warning?.Mesh.DestroyComponent(_owner);
        _swing?.Mesh.DestroyComponent(_owner);
        UPal3AssetHelper.ReleaseTransientAsset(_texture);
    }
}
