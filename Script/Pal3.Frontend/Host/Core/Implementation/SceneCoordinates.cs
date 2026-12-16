// Game space uses metres, X right, Y up, Z forward. UE uses centimetres,
// X forward, Y right, Z up. All native transforms pass through this boundary.
//
// Basis mapping (orientation-preserving cyclic permutation, det(M)=+1):
//     UE.X = U.Z   (Unity forward  → UE forward)
//     UE.Y = U.X   (Unity right    → UE right)
//     UE.Z = U.Y   (Unity up       → UE up)
// Translations additionally scale by 100 (m → cm); directions and rotation
// axes do not.
//
// Quaternion convention — see Host/Geometry/Quaternion.cs header for the full
// derivation. The rotation type stores UE FQuat components but gives them Unity euler
// semantics (Euler/eulerAngles round-trip FRotator with the pitch sign
// inverted relative to Unity). The rotation a shim quat represents when
// written through UETransform is:
//     applied(q) = (-q.x, -q.y, q.z, q.w)
// ("flip" — the algebraic form of FRotator(-pitch, yaw, -roll); negating the
// rotator's pitch and roll negates the quat's X and Y components). These two
// helpers are that flip, kept as plain component arithmetic so a write→read
// round trip is exact. The earlier pure component-permutation form was WRONG
// (it disagreed with the euler path and read back a different rotation).

using UnrealSharp.CoreUObject;

namespace Engine.Core.Implementation
{
    public static class SceneCoordinates
    {
        /// <summary>Unity meters → UE centimeters (with axis mapping).</summary>
        public static FVector ToUePosition(Vector3 v)
            => new(v.Z * 100f, v.X * 100f, v.Y * 100f);

        /// <summary>UE centimeters → Unity meters (inverse axis mapping).</summary>
        public static Vector3 ToEnginePosition(FVector v)
            => new((float)v.Y / 100f, (float)v.Z / 100f, (float)v.X / 100f);

        /// <summary>Direction vector: axis mapping only, no unit scale.</summary>
        public static FVector ToUeDirection(Vector3 v)
            => new(v.Z, v.X, v.Y);

        public static Vector3 ToEngineDirection(FVector v)
            => new((float)v.Y, (float)v.Z, (float)v.X);

        /// <summary>
        /// Shim quaternion → the UE rotation UETransform applies for it (flip form).
        /// Equivalent to the euler path FRotator(-e.x, e.y, -e.z) with e = canonical
        /// euler of q, but exact (no euler round trip) and roll-preserving.
        /// </summary>
        public static FQuat ToUeQuaternion(global::Pal3.Presentation.Quaternion q)
            => new(new FVector(-q.x, -q.y, q.z), q.w);

        /// <summary>
        /// UE quat as stored by the shim — exact inverse of <see cref="ToUeQuaternion"/>
        /// (flip is an involution), so write→read returns the original components.
        /// </summary>
        public static global::Pal3.Presentation.Quaternion ToEngineQuaternion(FQuat q)
            => new(-(float)q.X, -(float)q.Y, (float)q.Z, (float)q.W);

        /// <summary>Unity Euler degrees (x=pitch, y=yaw, z=roll) → UE FRotator.</summary>
        public static FRotator ToUeRotator(Vector3 unityEuler)
            => new(unityEuler.X, unityEuler.Y, unityEuler.Z);

        /// <summary>UE FRotator → Unity Euler degrees (x=pitch, y=yaw, z=roll).</summary>
        public static Vector3 ToEngineEuler(FRotator r)
            => new((float)r.Pitch, (float)r.Yaw, (float)r.Roll);
    }
}
