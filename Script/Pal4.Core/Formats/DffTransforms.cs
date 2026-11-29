using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;

namespace Pal4.Core.Formats;

internal static class DffTransforms
{
    public static Vector3 Vector(Vec3f value) => new(value.X, value.Y, value.Z);

    public static Matrix4x4 Local(DffFrame frame) => Affine(
        Vector(frame.Right), Vector(frame.Up), Vector(frame.At), Vector(frame.Position));

    public static Matrix4x4 Affine(Vector3 right, Vector3 up, Vector3 at, Vector3 position) =>
        new(right.X, right.Y, right.Z, 0,
            up.X, up.Y, up.Z, 0,
            at.X, at.Y, at.Z, 0,
            position.X, position.Y, position.Z, 1);

    public static Matrix4x4 World(IReadOnlyList<DffFrame> frames, int frameIndex, bool discardRootTranslation = false)
    {
        Matrix4x4 world = Matrix4x4.Identity;
        for (int depth = 0; frameIndex >= 0; depth++)
        {
            if (depth >= frames.Count)
            {
                throw new InvalidDataException("DFF frame hierarchy contains a cycle");
            }

            DffFrame frame = frames[frameIndex];
            Matrix4x4 local = Local(frame);
            if (discardRootTranslation && frame.Parent < 0)
            {
                local.Translation = Vector3.Zero;
            }

            world *= local;
            frameIndex = frame.Parent == frameIndex ? -1 : frame.Parent;
        }

        return world;
    }
}
