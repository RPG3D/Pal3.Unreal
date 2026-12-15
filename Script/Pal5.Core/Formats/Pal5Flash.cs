namespace Pal5.Core.Formats;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Pal5.Core.Archive;

public readonly record struct Pal5FlashCue(int Id, float Start);
public readonly record struct Pal5FlashKey(float Time, float Alpha, float X, float Y, float Width, float Height);
public sealed record Pal5FlashLayer(uint Sprite, uint Mask, int Depth, float Start, List<Pal5FlashKey> Keys,
    System.Numerics.Vector3 Tint);

/// <summary>Screen effects in the Steam SED table. Only the Flash tracks of
/// group records are consumed. Particle and model cues have separate players.</summary>
public sealed class Pal5Flash
{
    private readonly Dictionary<int, string> _files = new();
    private readonly Dictionary<int, (float Duration, List<Pal5FlashCue> Cues)> _groups = new();
    private readonly Pal5Vfs _vfs;

    public Pal5Flash(Pal5Vfs vfs)
    {
        _vfs = vfs;
        if (!vfs.Exists("/Config/Data/flash.ini") || !vfs.Exists("/Config/SETable.tb")) return;
        int id = 0;
        foreach (string line in Pal5Gbk.Decode(vfs.ReadAllBytes("/Config/Data/flash.ini")).Split('\n'))
        {
            string row = line.Trim();
            if (row.StartsWith('[') && row.EndsWith(']')) int.TryParse(row[1..^1], out id);
            else if (id > 0 && row.StartsWith("FLA=", StringComparison.OrdinalIgnoreCase))
            {
                string file = row[4..].Trim();
                if (file.EndsWith(".log", StringComparison.OrdinalIgnoreCase) && file.IndexOfAny(['/', '\\', ':']) < 0)
                    _files[id] = "/flash/" + file;
            }
        }

        byte[] b = vfs.ReadAllBytes("/Config/SETable.tb");
        if (b.Length < 28 || !b.AsSpan(0, 4).SequenceEqual("SED\0"u8)) return;
        int I(int pos) => BitConverter.ToInt32(b, pos);
        int table = I(12);
        if (table < 16 || table > b.Length - 16) return;
        for (int p = table + 12; p <= b.Length - 16; p += 12)
        {
            int start = I(p + 4), length = I(p + 8);
            if (start < 16 || length < 36 || start > table - length || I(start + 4) != 7) continue;
            float duration = BitConverter.ToSingle(b, start + 8);
            if (!float.IsFinite(duration) || duration <= 0) continue;
            // Two counted lists precede the 24-byte screen effect records.
            int cursor = start + 20, end = start + length;
            bool Skip(int stride)
            {
                if (cursor > end - 4) return false;
                int count = I(cursor);
                if (count < 0 || count > (end - cursor - 4) / stride) return false;
                cursor += 4 + count * stride;
                return true;
            }
            if (!Skip(16) || !Skip(16) || cursor > end - 4) continue;
            int tracks = I(cursor);
            cursor += 4;
            if (tracks <= 0 || tracks > (end - cursor) / 24) continue;
            var cues = new List<Pal5FlashCue>();
            for (int i = 0; i < tracks; i++, cursor += 24)
            {
                if (I(cursor) != 2) continue;
                float delay = BitConverter.ToSingle(b, cursor + 20);
                if (float.IsFinite(delay) && delay >= 0 && delay < duration)
                    cues.Add(new(I(cursor + 4), delay));
            }
            if (cues.Count > 0) _groups[I(p) + 1] = (duration, cues);
        }
    }

    public (float Duration, List<Pal5FlashCue> Cues) Group(int id) =>
        _groups.TryGetValue(id, out var group) ? group : (0, new());

    private static float TransformNumber(string transform, string name, float fallback)
    {
        int start = transform.IndexOf(name, StringComparison.OrdinalIgnoreCase);
        if (start < 0) return fallback;
        int equals = transform.IndexOf('=', start + name.Length);
        if (equals < 0) return fallback;
        int end = equals + 1;
        while (end < transform.Length && transform[end] is not (',' or ')' or ' ')) end++;
        return float.TryParse(transform[(equals + 1)..end], NumberStyles.Float, CultureInfo.InvariantCulture,
            out float value) && float.IsFinite(value) ? value : fallback;
    }

    public IEnumerable<Pal5FlashLayer> Read(Pal5FlashCue cue)
    {
        if (!_files.TryGetValue(cue.Id, out var path) || !_vfs.Exists(path)) return [];
        using var reader = new StreamReader(_vfs.OpenRead(path));
        var layers = new Dictionary<int, Pal5FlashLayer>();
        while (reader.ReadLine() is { } header)
        {
            if (string.IsNullOrWhiteSpace(header)) continue;
            string[] fields = header.Split(';');
            if (fields.Length < 6) throw new InvalidDataException(path);
            string[] tag = fields[0].Split('$');
            if (tag.Length < 3) throw new InvalidDataException(path);
            static float Parse(string? v) => float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture,
                out float n) && float.IsFinite(n) ? n : throw new InvalidDataException("Invalid Flash coordinate");
            float bottom = Parse(reader.ReadLine()), top = Parse(reader.ReadLine());
            float right = Parse(reader.ReadLine()), left = Parse(reader.ReadLine());
            if (fields[4] == "99999999") continue;
            // The final Flash field carries the colour transform. The poem
            // glyph atlases are tinted to near-black by multipliers=0 plus a
            // small red offset; the smoke plate keeps multipliers=1.
            string transform = fields.Length > 9 ? fields[9] : string.Empty;
            float Mul(string name) => TransformNumber(transform, name, 1f);
            float Off(string name) => TransformNumber(transform, name, 0f);
            float red = Math.Clamp(Mul("redMultiplier") + Off("redOffset") / 255f, 0f, 1f);
            float green = Math.Clamp(Mul("greenMultiplier") + Off("greenOffset") / 255f, 0f, 1f);
            float blue = Math.Clamp(Mul("blueMultiplier") + Off("blueOffset") / 255f, 0f, 1f);
            int depth = int.Parse(fields[3], CultureInfo.InvariantCulture);
            if (!layers.TryGetValue(depth, out var layer))
            {
                uint mask = tag.Length > 3 && tag[2] == "4" ? uint.Parse(tag[3], CultureInfo.InvariantCulture) : 0;
                layers.Add(depth, layer = new(uint.Parse(tag[1], CultureInfo.InvariantCulture), mask, depth, cue.Start, new(),
                    new System.Numerics.Vector3(red, green, blue)));
            }
            float time = cue.Start + (Parse(fields[4]) - 1) / 30f;
            if (time < 0 || (layer.Keys.Count > 0 && time <= layer.Keys[^1].Time)) continue;
            // fields[5] already carries the frame alpha percentage (the
            // exporter's alphaMultiplier is its normalized form).
            layer.Keys.Add(new(time, Parse(fields[5]) / 100, (left + right) / 2, (top + bottom) / 2,
                right - left, bottom - top));
        }
        return layers.Values;
    }
}
