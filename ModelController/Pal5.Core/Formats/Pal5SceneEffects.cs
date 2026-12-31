namespace Pal5.Core.Formats;

using System;
using System.Collections.Generic;
using System.Numerics;
using Pal4.Core.Formats;

/// <summary>RenderWare linear UV tracks, linked by the material's UV animation plugin.</summary>
public static class Pal5UvAnimation
{
    public static Dictionary<string, Vector2> Read(byte[] data)
    {
        var tracks = new Dictionary<string, Vector2>(StringComparer.OrdinalIgnoreCase);
        RwbsChunk dictionary = RwbsReader.ReadChunk(data, 0);
        if (dictionary.Type != 0x2b) return tracks;
        foreach (RwbsChunk track in RwbsReader.ReadChildren(data, dictionary))
        {
            int p = track.PayloadOffset;
            if (track.Type != 0x1b || track.PayloadLength is not (152 or 216) ||
                BitConverter.ToUInt32(data, p + 4) != 0x1c1) continue;
            uint count = BitConverter.ToUInt32(data, p + 8);
            if (count != (track.PayloadLength - 88) / 32) continue;
            string name = Pal5Gbk.ReadFixedString(data, p + 24, 32);
            float duration = BitConverter.ToSingle(data, p + 16);
            if (name.Length == 0 || !float.IsFinite(duration) || duration <= 0) continue;
            int first = p + 88;
            // Dual UV: two interleaved start/end pairs. Only animate UV0
            // when UV1 stays fixed (title scan, duluv.vsh).
            int last = first + (count == 4 ? 64 : 32);
            if (count == 4 && (!data.AsSpan(first, 28).SequenceEqual(data.AsSpan(first + 32, 28)) ||
                BitConverter.ToSingle(data, last + 32) != duration ||
                !data.AsSpan(first + 36, 24).SequenceEqual(data.AsSpan(last + 36, 24)) ||
                BitConverter.ToInt32(data, last + 28) != 0 || BitConverter.ToInt32(data, last + 60) != 1)) continue;
            if (BitConverter.ToSingle(data, first) != 0 || BitConverter.ToSingle(data, last) != duration ||
                !data.AsSpan(first + 4, 16).SequenceEqual(data.AsSpan(last + 4, 16)) ||
                BitConverter.ToSingle(data, first + 20) != 0 || BitConverter.ToSingle(data, first + 24) != 0) continue;
            var speed = new Vector2(BitConverter.ToSingle(data, last + 20), BitConverter.ToSingle(data, last + 24)) / duration;
            if (float.IsFinite(speed.X + speed.Y) && speed != Vector2.Zero) tracks[name] = speed;
        }
        return tracks;
    }

    public static Vector2? Speed(byte[] model, DffMaterial material, Dictionary<string, Vector2> tracks)
    {
        foreach (RwbsChunk extension in material.Extensions)
        {
            if (extension.Type != 0x135 || extension.PayloadLength != 48) continue;
            string name = Pal5Gbk.ReadFixedString(model, extension.PayloadOffset + 16, 32);
            if (tracks.TryGetValue(name, out Vector2 speed)) return speed;
        }
        return null;
    }
}

/// <summary>Known box emitters in PAL5's RenderWare particle extension.</summary>
public sealed record Pal5Spray(Matrix4x4 Frame, Vector3 Box, int Count, float Life, float LifeSpread,
    float Velocity, float Spread, float Gravity, float StartSize, float EndSize, float Alpha, string Texture)
{
    public readonly record struct Drop(Vector3 Position, float Phase, float Lifetime,
        float StartSize, float EndSize, float Speed, float Gravity, float Alpha);

    // The host uploads these initial conditions once. Time evolution stays on the GPU.
    public static IEnumerable<Drop> Sample(Pal5Node node, IEnumerable<Pal5Spray> emitters, Matrix4x4 transform)
    {
        var rng = new Random((int)node.Id);
        float RandomSigned() => 2f * rng.NextSingle() - 1f;
        float scale = MathF.Abs(node.Scale.Y);
        foreach (Pal5Spray emitter in emitters)
        {
            Matrix4x4 frame = emitter.Frame * transform;
            for (int i = 0; i < emitter.Count; i++)
            {
                var offset = new Vector3(RandomSigned(), RandomSigned(), RandomSigned()) * emitter.Box * 0.5f;
                Vector3 p = Vector3.Transform(offset, frame);
                float lifetime = emitter.Life + emitter.LifeSpread * RandomSigned();
                float speed = emitter.Velocity + emitter.Spread * RandomSigned();
                float phase = rng.NextSingle();
                yield return new(p, phase, lifetime, emitter.StartSize, emitter.EndSize,
                    speed * scale, emitter.Gravity, emitter.Alpha);
            }
        }
    }

    public static Pal5Spray? Read(byte[] data, RwbsChunk chunk, Matrix4x4 frame)
    {
        if (chunk.Type != 0x130 || chunk.PayloadLength is not (637 or 681)) return null;
        int flags = BitConverter.ToInt32(data, chunk.PayloadOffset + 4);
        int p = (chunk.PayloadLength, flags) switch
        {
            (637, 0x233) => 196,
            (681, 0x1233) => 212,
            _ => 0,
        };
        if (p == 0) return null;
        p += chunk.PayloadOffset;
        string texture = Pal5Gbk.ReadFixedString(data, p + 188, 32);
        if (!texture.Equals("zs_fxsmoke_A", StringComparison.OrdinalIgnoreCase)) return null;
        float F(int offset) => BitConverter.ToSingle(data, p + offset);
        var box = new Vector3(F(28), F(32), F(36));
        int burst = BitConverter.ToInt32(data, p + 48);
        float interval = F(40), life = F(64), spread = F(68);
        if (burst <= 0 || interval <= 0 || life <= spread || spread < 0 ||
            !float.IsFinite(box.X + box.Y + box.Z + F(8) + interval + life + spread + F(56) +
                            F(60) + F(345) + F(361) + F(421))) return null;
        int count = (int)MathF.Round(burst * life / interval);
        if (count is < 1 or > 1024) return null;
        return new Pal5Spray(frame, box, count, life, spread, F(56), F(60), F(8),
            F(345), F(361), Math.Clamp(F(421) / 255f, 0f, 1f), texture);
    }
}
