using System.Numerics;
using Pal4.Core.Formats;
using UnrealSharp;
using UnrealSharp.Core;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;

namespace ManagedSharpDemo;

/// <summary>Immutable vertex data and material parameters for fixed EFT billboard tracks.</summary>
internal sealed class Pal4GpuBillboard
{
    public required Pal4GpuBillboardTrack Track;
    public required FVector[] BoundsVertices;
    public required FVector2D[] Uv1;
    public required FVector2D[] Uv2;
    public required FVector2D[] Uv3;
    public FLinearColor[] NeutralColors { get; } = [new(1, 1, 1, 1), new(1, 1, 1, 1), new(1, 1, 1, 1), new(1, 1, 1, 1)];

    public static Pal4GpuBillboard? Create(Pal4GpuBillboardTrack track, Vector3 rotation, float scale)
    {
        var definition = track.Definition;
        var pose = definition.Sample(0, false);
        Vector3 p = Vector3.Transform(Vector3.Zero, Pal4EffectTransforms.Object(definition, pose, rotation, scale));
        FVector center = Pal4WorldView.ToUnreal(p.X, p.Y, p.Z);
        float parentScale = Vector3.TransformNormal(Vector3.UnitX, definition.ParentTransform).Length();
        float factor = parentScale * scale;
        // Procedural mesh UVs use half precision. Keep the CPU path if packing
        // would visibly displace a pivot or distort its authored dimensions.
        static (float High, float Low)? Pack(double value)
        {
            float high = (float)(Half)value;
            float low = (float)(Half)(value - high);
            return double.IsFinite(value) && float.IsFinite(high) && Math.Abs((double)high + low - value) < .001
                ? (high, low) : null;
        }
        if (Pack(center.X) is not { } x || Pack(center.Y) is not { } y || Pack(center.Z) is not { } z ||
            !float.IsFinite(factor) || !float.IsFinite(definition.Width) || !float.IsFinite(definition.Height)) return null;
        float radius = Math.Max(1, MathF.Sqrt(definition.Width * definition.Width + definition.Height * definition.Height) *
            track.MaxScale * Math.Abs(factor) * .5f);
        // Four arbitrary static positions give a conservative 3D box. The
        // shader replaces them with the camera-facing quad. No per-frame bounds upload.
        return new Pal4GpuBillboard
        {
            Track = track,
            BoundsVertices = [center+new FVector(radius,radius,radius),center+new FVector(-radius,-radius,radius),
                center+new FVector(-radius,radius,-radius),center+new FVector(radius,-radius,-radius)],
            Uv1 = Enumerable.Repeat(new FVector2D(x.High, y.High), 4).ToArray(),
            Uv2 = Enumerable.Repeat(new FVector2D(z.High, z.Low), 4).ToArray(),
            Uv3 = Enumerable.Repeat(new FVector2D(x.Low, y.Low), 4).ToArray(),
        };
    }

    public void Configure(UMaterialInstanceDynamic material)
    {
        void Vector(string name, Vector4 value) => material.SetVectorParameterValue(new FName(name),
            new FLinearColor(value.X, value.Y, value.Z, value.W));
        Vector("BaseScale", new Vector4(Track.BaseScale, 0));
        Vector("BaseColor", Track.BaseColor);
        Vector("Info", new Vector4(Track.CycleSeconds, 0, Track.Definition.UprightBillboard ? 1 : 0, Track.RollDegrees));
        Vector("Shape", new Vector4(Track.Definition.Width * .5f, Track.Definition.Height * .5f,
            Vector3.TransformNormal(Vector3.UnitX, Track.Definition.ParentTransform).Length(), 0));
        for (int i = 0; i < Pal4GpuBillboardTrack.MaxTasks; i++)
        {
            var task = i < Track.Tasks.Count ? Track.Tasks[i] : null;
            Vector("Meta" + i, task?.Meta ?? Vector4.Zero); Vector("Value" + i, task?.Value ?? Vector4.Zero);
            Vector("End" + i, task?.EndColor ?? Vector4.Zero); Vector("Start" + i, task?.StartColor ?? Vector4.Zero);
        }
    }
}
