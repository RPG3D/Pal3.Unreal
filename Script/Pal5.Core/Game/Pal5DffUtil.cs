namespace Pal5.Core.Game
{
    using System;
    using System.Collections.Generic;
    using System.Numerics;
    using Pal4.Core.Formats;

    /// <summary>RenderWare frame math exposed to the UE frontend.</summary>
    public static class Pal5DffUtil
    {
        // Keep rendered vertices and ground queries in the same PAL5 space.
        public static Matrix4x4 NodeMatrix(Vector3 position, Vector3 scale, Vector3 rotation, Vector3 root = default)
        {
            const float toRadians = MathF.PI / 180f;
            return Matrix4x4.CreateScale(scale, root) *
                   Matrix4x4.CreateRotationZ(-rotation.X * toRadians) *
                   Matrix4x4.CreateRotationY(rotation.Y * toRadians) *
                   Matrix4x4.CreateRotationX(-rotation.Z * toRadians) *
                   Matrix4x4.CreateTranslation(position);
        }

        public static Matrix4x4 FrameWorld(IReadOnlyList<DffFrame> frames, int frame)
        {
            var world = new Matrix4x4[frames.Count];
            var order = new List<int>(frames.Count);
            var state = new byte[frames.Count];
            for (int i = 0; i < frames.Count; i++) Visit(i);

            for (int i = 0; i < frames.Count; i++)
            {
                int parent = frames[i].Parent;
                world[i] = parent < 0 || parent == i
                    ? DffTransforms.Local(frames[i])
                    : DffTransforms.Local(frames[i]) * world[parent];
            }

            return frame >= 0 && frame < world.Length ? world[frame] : Matrix4x4.Identity;

            void Visit(int i)
            {
                if (state[i] == 2) return;
                if (state[i] == 1) return;
                state[i] = 1;
                int parent = frames[i].Parent;
                if (parent >= 0 && parent != i) Visit(parent);
                order.Add(i);
                state[i] = 2;
            }
        }

        public static Vector3 Vector(Vec3f value) => DffTransforms.Vector(value);
    }
}
