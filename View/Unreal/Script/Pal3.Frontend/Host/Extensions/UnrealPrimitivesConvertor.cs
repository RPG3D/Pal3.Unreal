using System;
using System.Runtime.CompilerServices;
using Pal3.Core.Primitives;
using Pal3.Runtime.Navigation;
using global::Pal3.Presentation;

namespace Engine.Extensions
{
    public static class UnrealPrimitivesConvertor
    {
        public const float GameBoxUnitToEngineUnit = Pal3.Runtime.Navigation.SceneUnits.UnitsPerMetre;
        public const float GameBoxMv3UnitToEngineUnit = SceneUnits.Mv3UnitsPerMetre;
        public const uint GameBoxTicksPerSecond = 4800;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 ToEnginePosition(this GameBoxVector3 p, float s = GameBoxUnitToEngineUnit)
            => ToEngineVector3(p, s);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3[] ToEnginePositions(this GameBoxVector3[] ps, float s = GameBoxUnitToEngineUnit)
        {
            if (ps == null) return null!;
            var r = new Vector3[ps.Length];
            for (int i = 0; i < ps.Length; i++) r[i] = ToEngineVector3(ps[i], s);
            return r;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float ToEngineDistance(this float d) => SceneUnits.FromGameBoxDistance(d);
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float ToEngineXPosition(this float x) => SceneUnits.FromGameBoxX(x);
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float ToEngineYPosition(this float y) => SceneUnits.FromGameBoxY(y);
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float ToEngineZPosition(this float z) => SceneUnits.FromGameBoxZ(z);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Quaternion ToEngineQuaternion(this GameBoxVector3 euler)
        {
            System.Numerics.Vector3 angles = SceneUnits.FromGameBoxEulerAngles(euler);
            return Quaternion.Euler(angles.X, angles.Y, angles.Z);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static GameBoxVector3 ToGameBoxPosition(this Vector3 p, float s = GameBoxUnitToEngineUnit)
            => SceneUnits.ToGameBox(new System.Numerics.Vector3(p.X, p.Y, p.Z), s);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 CvdPositionToEnginePosition(this GameBoxVector3 p, float s = GameBoxUnitToEngineUnit)
            => ToPresentation(SceneUnits.FromCvd(p, s));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 CvdScaleToEngineScale(this GameBoxVector3 s)
            => ToPresentation(SceneUnits.FromCvdScale(s));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 ToEngineNormal(this GameBoxVector3 n)
            => ToPresentation(SceneUnits.FromGameBoxNormal(n));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3[] ToEngineNormals(this GameBoxVector3[] ns)
        {
            if (ns == null) return null!;
            var r = new Vector3[ns.Length];
            for (int i = 0; i < ns.Length; i++) r[i] = ToEngineNormal(ns[i]);
            return r;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Quaternion CvdQuaternionToEngineQuaternion(this GameBoxQuaternion q)
            => ToPresentation(SceneUnits.FromCvdQuaternion(q));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Quaternion Mv3QuaternionToEngineQuaternion(this GameBoxQuaternion q)
            => new(-q.X, q.Y, q.Z, q.W);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Quaternion MovQuaternionToEngineQuaternion(this GameBoxQuaternion q)
            => new(-q.X, q.Y, q.Z, q.W);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Quaternion MshQuaternionToEngineQuaternion(this GameBoxQuaternion q)
            => new(-q.X, q.Y, q.Z, q.W);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Quaternion LgtQuaternionToEngineQuaternion(this GameBoxQuaternion q)
        {
            var r = new Quaternion(q.X, q.Y, -q.Z, q.W);
            var e = r.eulerAngles;
            return Quaternion.Euler(new Vector3(e.X + 90f, -e.Y, e.Z));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Quaternion ToEngineQuaternion(float pitch, float yaw, float roll)
            => Quaternion.Euler(pitch - 180, yaw, roll - 180);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int[] ToEngineTriangles(this int[] tris)
        {
            if (tris == null) return null!;
            var r = new int[tris.Length];
            for (int i = 0; i < tris.Length; i++) r[i] = tris[tris.Length - 1 - i];
            return r;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Matrix4x4 ToEngineMatrix4x4(this GameBoxMatrix4x4 m)
            => new(new Vector4(m.Xx, m.Xy, m.Xz, m.Xw), new Vector4(m.Yx, m.Yy, m.Yz, m.Yw),
                   new Vector4(m.Zx, m.Zy, m.Zz, m.Zw), new Vector4(m.Tx, m.Ty, m.Tz, m.Tw));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector2 ToEngineVector2(this GameBoxVector2 v) => new(v.X, v.Y);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TileCoord ToEngineVector2Int(this GameBoxVector2Int v) => new(v.X, v.Y);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static GameBoxVector2Int ToGameBoxVector2Int(this TileCoord v) => new(v.X, v.Y);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint SecondsToGameBoxTick(this float s) => (uint)(s * GameBoxTicksPerSecond);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float GameBoxTickToSeconds(this uint t) => (float)t / GameBoxTicksPerSecond;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static global::Pal3.Presentation.Color32 ToEngineColor32(this Pal3.Core.Primitives.Color32 c) => new global::Pal3.Presentation.Color32(c.R, c.G, c.B, c.A);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static global::Pal3.Presentation.Color ToEngineColor(this Pal3.Core.Primitives.Color c) => new global::Pal3.Presentation.Color(c.R, c.G, c.B, c.A);

        public static Quaternion ToEngineQuaternion(this GameBoxQuaternion q) => CvdQuaternionToEngineQuaternion(q);

        // --- In-place buffer variants (Pal3.Game mesh rendering writes into pooled buffers) ---
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3[] ToEnginePositions(this GameBoxVector3[] ps, Vector3[] buffer, float s = GameBoxUnitToEngineUnit)
        {
            for (int i = 0; i < ps.Length; i++) buffer[i] = ToEngineVector3(ps[i], s);
            return buffer;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int[] ToEngineTriangles(this int[] tris, int[] buffer)
        {
            for (int i = 0; i < tris.Length; i++) buffer[i] = tris[tris.Length - 1 - i];
            return buffer;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3[] ToEngineNormals(this GameBoxVector3[] ns, Vector3[] buffer)
        {
            for (int i = 0; i < ns.Length; i++) buffer[i] = ToEngineNormal(ns[i]);
            return buffer;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector2[] ToEngineVector2s(this GameBoxVector2[] vs, Vector2[] buffer)
        {
            for (int i = 0; i < vs.Length; i++) buffer[i] = new Vector2(vs[i].X, vs[i].Y);
            return buffer;
        }

        // --- Allocating variants (mesh builders call these directly) ---

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector2[] ToEngineVector2s(this GameBoxVector2[] vs)
        {
            if (vs == null) return null!;
            var r = new Vector2[vs.Length];
            for (int i = 0; i < vs.Length; i++) r[i] = ToEngineVector2(vs[i]);
            return r;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int[] ToEngineTrianglesInPlace(this int[] tris)
        {
            if (tris == null) return null!;
            Array.Reverse(tris);
            return tris;
        }

        // --- Remaining alias names the ported Pal3.Game code expects ---
        public static float ToGameBoxYEulerAngle(this float engineYaw) => -engineYaw;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector3 ToEngineVector3(GameBoxVector3 v, float s)
            => ToPresentation(SceneUnits.FromGameBox(v, s));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector3 ToPresentation(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Quaternion ToPresentation(System.Numerics.Quaternion q) => new(q.X, q.Y, q.Z, q.W);
    }
}
