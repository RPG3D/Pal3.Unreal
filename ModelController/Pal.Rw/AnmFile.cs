using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;

namespace Pal4.Core.Formats;

public readonly record struct AnmKey(float Time, Quaternion Rotation, Vector3 Translation)
{
    internal static AnmKey Interpolate(AnmKey a, AnmKey b, float weight, float time) =>
        new(time, Quaternion.Slerp(a.Rotation, b.Rotation, weight), Vector3.Lerp(a.Translation, b.Translation, weight));

    internal Matrix4x4 Matrix()
    {
        Matrix4x4 matrix = Matrix4x4.CreateFromQuaternion(Rotation);
        matrix.Translation = Translation;
        return matrix;
    }
}

public sealed record Pal4Animation(float Duration, IReadOnlyList<List<AnmKey>> Tracks)
{
    public static Pal4Animation Read(byte[] data)
    {
        RwbsChunk chunk = RwbsReader.RequireChunk(data, 0, data.Length, 0x1b);
        var reader = new RwbsPayloadReader(data, chunk);
        reader.ReadU32(); // Animation stream version
        uint keyType = reader.ReadU32();
        uint count = reader.ReadU32();
        reader.ReadU32(); // Flags
        float duration = reader.ReadF32();
        if (keyType != 1 || !float.IsFinite(duration) || duration < 0 || chunk.EndOffset != data.Length)
        {
            throw new InvalidDataException($"Unsupported PAL4 ANM stream (key type {keyType})");
        }

        const int KeySize = 36;
        reader.RequireCount(count, KeySize);
        var tracks = new List<List<AnmKey>>();
        var trackByKey = new int[(int)count];
        for (int i = 0; i < trackByKey.Length; i++)
        {
            float time = reader.ReadF32();
            var rotation = new Quaternion(reader.ReadF32(), reader.ReadF32(), reader.ReadF32(), reader.ReadF32());
            Vector3 position = DffTransforms.Vector(reader.ReadVec3());
            uint previous = reader.ReadU32();
            int track;
            if (time == 0)
            {
                track = tracks.Count;
                tracks.Add(new List<AnmKey>());
            }
            else
            {
                if (previous % KeySize != 0 || previous / KeySize >= i)
                {
                    throw new InvalidDataException($"Invalid ANM predecessor offset {previous} at key {i}");
                }

                track = trackByKey[previous / KeySize];
                if (!float.IsFinite(time) || time < tracks[track][^1].Time)
                {
                    throw new InvalidDataException($"Invalid ANM timestamp {time} at key {i}");
                }
            }

            float rotationLength = rotation.LengthSquared();
            if (!float.IsFinite(rotationLength) || rotationLength < 1e-8f ||
                !float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
            {
                throw new InvalidDataException($"Invalid ANM transform at key {i}");
            }

            tracks[track].Add(new AnmKey(time, Quaternion.Normalize(rotation), position));
            trackByKey[i] = track;
        }

        reader.RequireEnd();
        return new Pal4Animation(duration, tracks);
    }

    public Matrix4x4 Sample(int track, float time) => SampleKey(track, time).Matrix();

    internal AnmKey SampleKey(int track, float time)
    {
        var keys = Tracks[track];
        int left = 0;
        int right = keys.Count - 1;
        if (time >= keys[right].Time)
        {
            left = right;
        }
        else if (time <= keys[left].Time)
        {
            right = left;
        }
        else
        {
            while (right - left > 1)
            {
                int middle = (left + right) / 2;
                if (time < keys[middle].Time)
                {
                    right = middle;
                }
                else
                {
                    left = middle;
                }
            }
        }

        AnmKey a = keys[left];
        AnmKey b = keys[right];
        return left == right ? a : AnmKey.Interpolate(a, b, (time - a.Time) / (b.Time - a.Time), time);
    }
}
