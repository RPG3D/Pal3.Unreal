namespace Pal5.Core.Game;

using System;
using System.Numerics;

/// <summary>Camera-relative drops, in PAL coordinates. The host supplies the scene clock.</summary>
public sealed class Pal5Weather
{
    public const int MaxDrops = 800;
    private struct Drop { public float X, Y, Z, Phase; }
    private Drop[] _drops = [];
    private float _lastUpdate = -1;
    public int Type { get; private set; }
    public int Count => _drops.Length;
    public Vector3 this[int index]
    {
        get
        {
            ref var drop = ref _drops[index];
            return new(drop.X, drop.Y, drop.Z);
        }
    }

    public void Reset(int type, int count)
    {
        Type = Math.Clamp(type, 0, 3);
        _lastUpdate = -1;
        _drops = new Drop[Type == 0 ? 0 : Math.Clamp(count, 0, MaxDrops)];
        for (int i = 0; i < Count; i++)
        {
            float t = i * 0.618034f;
            _drops[i] = new Drop
            {
                X = (t * 2400f % 2400f) - 1200f,
                Y = (i * 137f % 1200f) - 300f,
                Z = ((i * 613f + 211f) % 2400f) - 1200f,
                Phase = (i * 0.37f) % (MathF.PI * 2f)
            };
        }
    }

    public bool Advance(float time, float speed)
    {
        if (Count == 0 || !float.IsFinite(time) || !float.IsFinite(speed)) return false;
        if (time - _lastUpdate < 1f / 30f) return false;
        float dt = _lastUpdate < 0f ? 1f / 30f : Math.Min(time - _lastUpdate, 0.1f);
        _lastUpdate = time;
        foreach (ref var drop in _drops.AsSpan())
        {
            if (Type == 1)
            {
                drop.Y -= 1800f * speed * dt;
                drop.X += 260f * speed * dt;
            }
            else if (Type == 2)
            {
                drop.Y -= 180f * speed * dt;
                drop.X += MathF.Sin(time * 0.8f + drop.Phase) * 55f * dt;
                drop.Z += MathF.Cos(time * 0.6f + drop.Phase) * 35f * dt;
            }
            else
            {
                drop.Y -= 130f * speed * dt;
                drop.X += MathF.Sin(time * 1.3f + drop.Phase) * 90f * dt;
                drop.Z += MathF.Cos(time * 0.9f + drop.Phase) * 55f * dt;
            }

            if (drop.Y < -350f)
            {
                drop.Y = 900f + (drop.Phase * 137f % 300f);
                drop.X = (drop.Phase * 431f % 2400f) - 1200f;
                drop.Z = (drop.Phase * 613f % 2400f) - 1200f;
            }

        }
        return true;
    }
}
