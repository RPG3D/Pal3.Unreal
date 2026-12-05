using System;
using System.Collections.Generic;
using System.Numerics;

namespace Pal4.Core.Formats;

/// <summary>A bounded, fixed billboard track that can be evaluated in a vertex shader.</summary>
/// <remarks>Unsupported tasks keep using the CPU renderer. No game or engine state is baked here.</remarks>
public sealed class Pal4GpuBillboardTrack
{
    public const int MaxTasks = 8;
    public sealed record TaskData(Vector4 Meta, Vector4 Value, Vector4 EndColor, Vector4 StartColor);

    private Pal4GpuBillboardTrack(Pal4EffectObject definition, TaskData[] tasks, float maxScale)
    {
        Definition = definition;
        Tasks = tasks;
        MaxScale = maxScale;
    }

    public Pal4EffectObject Definition { get; }
    public IReadOnlyList<TaskData> Tasks { get; }
    public float CycleSeconds => Definition.CycleSeconds;
    public Vector3 BaseScale => Definition.ObjectScale;
    public Vector4 BaseColor => Definition.Tint;
    public float RollDegrees => Definition.Rotation.X;
    public float MaxScale { get; }

    public static Pal4GpuBillboardTrack? TryCreate(Pal4EffectObject definition)
    {
        // A larger static bound can affect standard-alpha sorting. Start with
        // additive glows, whose ordering is independent of that bound.
        if (definition.Kind != Pal4EffectObjectKind.Billboard || definition.AlphaBlend || definition.Tasks.Count > MaxTasks || definition.HasAnimatedParents)
            return null;
        var tasks = new List<TaskData>();
        float scaleEnd = float.NegativeInfinity;
        float maxScale = Math.Max(Math.Abs(definition.ObjectScale.X), Math.Abs(definition.ObjectScale.Y));
        foreach (var task in definition.Tasks)
        {
            if (task.Rollback) return null;
            // The first batch covers persistent, fixed glows. Moving pivots,
            // arbitrary rotation and hide tracks deliberately stay on CPU.
            int kind;
            float flag = 0;
            switch (task.Kind)
            {
                case "ShowobjTask" when task.Start == 0: kind = 1; break;
                case "ScaleTask" when task.Duration >= 0:
                    // The fixed shader evaluates scale rows cumulatively; it
                    // cannot reproduce an overlapping task's bound start pose.
                    if (task.Start < scaleEnd) return null;
                    scaleEnd = task.Start + task.Duration;
                    kind = 3; flag = task.Relative ? 1 : 0;
                    float extent = Math.Max(Math.Abs(task.Value.X), Math.Abs(task.Value.Y));
                    maxScale = task.Relative ? maxScale + extent : Math.Max(maxScale, extent);
                    break;
                case "ChangeColorTask" when task.Duration >= 0:
                    kind = 4; flag = task.StartColor.HasValue ? 1 : 0; break;
                default: return null;
            }
            tasks.Add(new(new Vector4(kind, task.Start, task.Duration, flag), new Vector4(task.Value, 0),
                task.Color, task.StartColor ?? Vector4.Zero));
        }
        if (!float.IsFinite(maxScale) || maxScale > 10000 || !float.IsFinite(definition.CycleSeconds))
            return null;
        return new(definition, tasks.ToArray(), maxScale);
    }
}
