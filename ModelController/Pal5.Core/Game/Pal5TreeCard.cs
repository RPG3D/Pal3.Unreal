namespace Pal5.Core.Game
{
    using System;
    using System.Numerics;
    using Pal4.Core.Formats;
    using Pal5.Core.Formats;

    /// <summary>A tagged leaf cluster. DFF geometry supplies the pivot, not the final quad.</summary>
    public sealed record Pal5TreeCard(Pal5UvFrame Art, Vector3 Pivot, Vector3 Root, float Scale)
    {
        public static Pal5TreeCard? Read(Pal5UvList uvList, DffGeometry geometry, Matrix4x4 frame, Vector3 root)
        {
            foreach (var array in geometry.UserData)
            foreach (string name in array.Strings)
            {
                if (!name.Contains("[w]", StringComparison.OrdinalIgnoreCase)) continue;
                if (Number(name, "{t") is not uint id || uvList.ResolveCard(id) is not { } art) continue;
                float scale = (Number(name, "{s") ?? 100) / 100f;
                return new Pal5TreeCard(art, frame.Translation, root, scale);
            }
            return null;
        }

        // Some retail names omit the closing brace between the t and s fields.
        private static uint? Number(string name, string prefix)
        {
            int index = name.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
            if (index < 0) return null;
            ReadOnlySpan<char> token = name.AsSpan(index + prefix.Length);
            int length = 0;
            while (length < token.Length && Pal.Compat.MathUtil.IsAsciiDigit(token[length])) length++;
            return uint.TryParse(token[..length], out uint value) ? value : null;
        }

        public static Matrix4x4 Rotation(Pal5Node node)
        {
            Vector3 angles = node.RotationDegrees * (MathF.PI / 180f);
            return Matrix4x4.CreateRotationY(angles.Y) * Matrix4x4.CreateRotationX(angles.X) *
                   Matrix4x4.CreateRotationZ(angles.Z);
        }

        public Matrix4x4 TreeTransform(Pal5Node node, Matrix4x4 rotation) =>
            Matrix4x4.CreateScale(node.Scale, Root) * rotation * Matrix4x4.CreateTranslation(node.Position);

        public Vector3 WorldCenter(Pal5Node node, Matrix4x4 rotation) =>
            Vector3.Transform(Pivot, TreeTransform(node, rotation));

        public float HalfSize(Pal5Node node) => 100f * Scale * MathF.Abs(node.Scale.Y);
    }
}
