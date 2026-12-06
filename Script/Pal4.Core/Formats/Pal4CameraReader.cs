using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;

namespace Pal4.Core.Formats;

public readonly record struct Pal4CameraPose(Vector3 Eye, Vector3 Target, float Roll)
{
    public const float FollowRetractRate = 4.5f;
    public const float FollowExtendRate = 1.6f;
    public const float FollowDeadband = 2f;

    /// <summary>
    /// Eases the free-follow boom toward the collision-safe distance. Both
    /// directions are smoothed: retraction stays faster so a wall is not
    /// visible for long, while extension is slower to avoid pumping when an
    /// occluder flickers. <paramref name="minDistance"/> keeps the camera off
    /// the character even when the probe reports a very short boom.
    /// Scripted camera shots do not use this function.
    /// </summary>
    public static float SmoothFollowDistance(float previous, float safeDistance,
        float deltaSeconds, float minDistance = 0f)
    {
        float floor = float.IsFinite(minDistance) ? MathF.Max(0f, minDistance) : 0f;
        if (!float.IsFinite(safeDistance))
        {
            safeDistance = previous >= 0f && float.IsFinite(previous) ? previous : floor;
        }

        float target = MathF.Max(safeDistance, floor);
        if (previous < 0f || !float.IsFinite(previous)) return target;

        float dt = float.IsFinite(deltaSeconds) ? Math.Clamp(deltaSeconds, 0f, 0.1f) : 0f;
        if (dt <= 0f || MathF.Abs(target - previous) <= FollowDeadband)
        {
            // The deadband must not preserve a boom that is already below the
            // caller's floor (e.g. after raising the minimum on a mode switch).
            return MathF.Max(floor, previous);
        }

        float rate = target < previous ? FollowRetractRate : FollowExtendRate;
        float alpha = 1f - MathF.Exp(-rate * dt);
        return MathF.Max(floor, previous + (target - previous) * alpha);
    }
}

internal readonly record struct Pal4CameraShot(Pal4CameraPose Pose, float Seconds, bool Cut);

internal static class Pal4CameraReader
{
    public static IReadOnlyDictionary<string, Pal4CameraShot> Read(byte[] data)
    {
        // The compact NPC files stop at the fixed fields. Scene tracks carry
        // the authoring cache plus optional exact eye and look-at vectors.
        bool extended = data.AsSpan().IndexOf("ScriptCameraLocalDataCache"u8) >= 0;
        using var reader = new PlacementReader(data);
        int count = reader.ReadCount(extended ? 64 : 48);
        var shots = new Dictionary<string, Pal4CameraShot>(count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < count; i++)
        {
            string id = reader.ReadText();
            Vector3 target = reader.ReadVector();
            float pitch = reader.ReadSingle() * (MathF.PI / 180f);
            float yaw = reader.ReadSingle() * (MathF.PI / 180f);
            float roll = reader.ReadSingle();
            reader.ReadInt32();
            if (extended) reader.ReadInt32();
            float distance = reader.ReadSingle();
            if (extended) reader.ReadUInt32();
            float seconds = reader.ReadSingle();
            bool cut = reader.ReadUInt32() != 0;
            reader.ReadUInt32();

            Vector3 eye = target + distance * new Vector3(-MathF.Sin(yaw) * MathF.Cos(pitch),
                MathF.Sin(pitch), -MathF.Cos(yaw) * MathF.Cos(pitch));
            if (extended)
            {
                reader.ReadUInt32();
                reader.ReadUInt32();
                ReadCache(reader, ref eye, ref target);
            }
            if (!float.IsFinite(eye.LengthSquared()) ||
                !float.IsFinite(target.LengthSquared()) || !float.IsFinite(roll) || !float.IsFinite(seconds))
            {
                throw new InvalidDataException($"Invalid PAL4 camera shot '{id}'.");
            }

            shots[id] = new Pal4CameraShot(new Pal4CameraPose(eye, target, roll), Math.Max(0, seconds), cut);
        }
        reader.RequireEnd();
        return shots;
    }

    private static void ReadCache(PlacementReader reader, ref Vector3 eye, ref Vector3 target)
    {
        if (reader.ReadText() != "ScriptCameraLocalDataCache")
        {
            throw new InvalidDataException("Unsupported PAL4 camera cache node.");
        }
        reader.ReadUInt32();
        int sections = reader.ReadCount(8);
        for (int section = 0; section < sections; section++)
        {
            string name = reader.ReadText();
            int propertyCount = reader.ReadCount(8);
            for (int j = 0; j < propertyCount; j++)
            {
                var (key, property) = reader.ReadProperty();
                if (name != "SCLD_Extend" || property is not float value) continue;
                switch (key)
                {
                    case "SCLD_Extend_eye_x": eye.X = value; break;
                    case "SCLD_Extend_eye_y": eye.Y = value; break;
                    case "SCLD_Extend_eye_z": eye.Z = value; break;
                    case "SCLD_Extend_lookat_x": target.X = value; break;
                    case "SCLD_Extend_lookat_y": target.Y = value; break;
                    case "SCLD_Extend_lookat_z": target.Z = value; break;
                }
            }
        }
        if (reader.ReadUInt32() != 0) throw new InvalidDataException("Invalid PAL4 camera cache terminator.");
    }
}
