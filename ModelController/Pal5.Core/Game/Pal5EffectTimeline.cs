namespace Pal5.Core.Game;

using System;
using System.Collections.Generic;
using System.Numerics;
using Pal5.Core.Formats;

/// <summary>Position and rotation stay in PAL coordinates (authored degrees around Z, X, Y).</summary>
public readonly record struct Pal5EffectPose(Vector3 Position, Vector3 Rotation, Vector3 Scale, Vector4 Tint);

/// <summary>Compile nested SETable model components once, then sample without engine objects.</summary>
public sealed class Pal5EffectTimeline
{
    public readonly record struct Entry(Pal5EffectComponent Component, float Start, float End, Vector3 Offset);
    private readonly List<Entry> _entries = new();
    public IReadOnlyList<Entry> Entries => _entries;
    public float End { get; private set; }
    public float Age { get; private set; }

    public Pal5EffectTimeline(int effectId, Func<int, Pal5EffectDefinition?> find)
    {
        HashSet<int> path = new();
        void Add(int id, float start, float parentEnd, Vector3 offset)
        {
            // The retail reader supports a root and two levels of child effects.
            // Stack membership (not global membership) permits repeated siblings.
            if (path.Count >= 3 || find(id) is not { } effect || !path.Add(id)) return;
            float end = effect.Duration > 0 ? MathF.Min(parentEnd, start + effect.Duration) : parentEnd;
            foreach (var component in effect.Components)
            {
                float spawn = start + (float.IsFinite(component.Delay) ? component.Delay : 0f);
                var local = offset + component.Offset;
                if (component.Kind == 3) Add(component.Id, spawn, end, local);
                if (component.Kind != 1) continue;
                float until = component.Life > 0 ? MathF.Min(end, spawn + component.Life) : end;
                if (until <= spawn) continue;
                _entries.Add(new(component, spawn, until, local));
                End = MathF.Max(End, until);
            }
            path.Remove(id);
        }
        Add(effectId, 0, float.PositiveInfinity, default);
    }

    public bool Advance(float dt)
    {
        if (float.IsFinite(dt) && dt > 0) Age += dt;
        return Age < End;
    }

    // Battle effects follow the fixed-step action clock, including pause and hit stop.
    public void Seek(float seconds) => Age = float.IsFinite(seconds) ? Math.Max(0, seconds) : 0;

    public static bool ResolveOrigin(Pal5ScriptEffect source, IReadOnlyDictionary<int, Pal5NpcState> npcs,
        out Vector3 origin)
    {
        origin = source.Position;
        if (!source.Running || !source.Visible) return false;
        if (source.NpcHandle == 0) return true;
        if (!npcs.TryGetValue(source.NpcHandle, out var npc) || !npc.Visible) return false;
        origin = npc.Position;
        return true;
    }

    public bool TrySample(int index, Vector3 origin, float yaw, float scale, out Pal5EffectPose pose)
    {
        var entry = _entries[index];
        pose = default;
        if (Age < entry.Start || Age > entry.End || Age >= End) return false;
        Evaluate(entry.Component, Age - entry.Start, out var color, out var localScale, out var rotation, out var position);
        if (!(scale > 0) || !float.IsFinite(scale)) scale = 1;
        var local = entry.Offset + position;
        if (yaw != 0f) local = RotatePalY(local, yaw);
        rotation.Z += yaw;
        pose = new(origin + local * scale, rotation, localScale * scale, color);
        return true;
    }

    private static void Evaluate(Pal5EffectComponent component, float age,
        out Vector4 color, out Vector3 scale, out Vector3 rotation, out Vector3 position)
    {
        color = component.InitialColor;
        scale = component.InitialScale;
        rotation = component.InitialRotation;
        position = component.InitialPosition;
        Pal5EffectKeyframe final = component.FinalKeyframe;

        if (component.Keyframes.Count == 0)
        {
            float duration = final.Time > 0.0001f ? final.Time : 0.0001f;
            float t = age / duration;
            if (!component.ColorStatic) color = Lerp(component.InitialColor, final.Color, t);
            if (!component.ScaleStatic) scale = Vector3.Lerp(component.InitialScale, final.Scale, t);
            if (!component.RotationStatic) rotation = Vector3.Lerp(component.InitialRotation, final.Rotation, t);
            if (!component.PositionStatic) position = Vector3.Lerp(component.InitialPosition, final.Position, t);
        }
        else
        {
            float cycle = final.Time > 0.0001f ? final.Time : 0.0001f;
            float t = age % cycle;
            float previousTime = 0f;
            Vector4 previousColor = component.InitialColor;
            Vector3 previousScale = component.InitialScale;
            Vector3 previousRotation = component.InitialRotation;
            Vector3 previousPosition = component.InitialPosition;
            Vector4 targetColor = final.Color;
            Vector3 targetScale = final.Scale;
            Vector3 targetRotation = final.Rotation;
            Vector3 targetPosition = final.Position;
            float targetTime = final.Time;
            for (int i = 0; i < component.Keyframes.Count; i++)
            {
                Pal5EffectKeyframe key = component.Keyframes[i];
                if (t <= key.Time)
                {
                    targetColor = key.Color; targetScale = key.Scale;
                    targetRotation = key.Rotation; targetPosition = key.Position;
                    targetTime = key.Time; break;
                }
                previousTime = key.Time;
                previousColor = key.Color; previousScale = key.Scale;
                previousRotation = key.Rotation; previousPosition = key.Position;
            }
            float span = targetTime - previousTime;
            float f = span > 0.00001f ? Math.Clamp((t - previousTime) / span, 0f, 1f) : 1f;
            if (!component.ColorStatic) color = Lerp(previousColor, targetColor, f);
            if (!component.ScaleStatic) scale = Vector3.Lerp(previousScale, targetScale, f);
            if (!component.RotationStatic) rotation = Vector3.Lerp(previousRotation, targetRotation, f);
            if (!component.PositionStatic) position = Vector3.Lerp(previousPosition, targetPosition, f);
        }
        color = new Vector4(Math.Clamp(color.X, 0f, 1f), Math.Clamp(color.Y, 0f, 1f),
            Math.Clamp(color.Z, 0f, 1f), Math.Clamp(color.W, 0f, 1f));
    }

    private static Vector4 Lerp(Vector4 a, Vector4 b, float t) => new(
        a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t,
        a.Z + (b.Z - a.Z) * t, a.W + (b.W - a.W) * t);

    private static Vector3 RotatePalY(Vector3 v, float degrees)
    {
        float r = degrees * (MathF.PI / 180f);
        float c = MathF.Cos(r), s = MathF.Sin(r);
        return new Vector3(v.X * c + v.Z * s, v.Y, -v.X * s + v.Z * c);
    }
}
