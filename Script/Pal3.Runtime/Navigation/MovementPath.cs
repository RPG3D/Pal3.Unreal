// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

using System.Numerics;
using Pal3.Core.Primitives;

namespace Pal3.Runtime.Navigation
{
    using System.Collections.Generic;
    using Pal3.Core.Contract.Enums;

    public readonly record struct TileCoord(int X, int Y)
    {
        public static TileCoord operator +(TileCoord a, TileCoord b) => new(a.X + b.X, a.Y + b.Y);
        public static TileCoord operator -(TileCoord a, TileCoord b) => new(a.X - b.X, a.Y - b.Y);
        public static TileCoord operator -(TileCoord a) => new(-a.X, -a.Y);
        public static implicit operator Vector2(TileCoord value) => new(value.X, value.Y);
        public static float Distance(TileCoord a, TileCoord b) => Vector2.Distance(a, b);
    }

    /// <summary>
    /// Canonical PAL3 scene coordinates shared by all views.
    /// <para>
    /// <b>Space:</b> Y-up, X-right, Z-forward, metres (1 unit = 1 m). Numeric axes match
    /// the Unity/Unreal game adapters (Unreal's host converts this Y-up space to UE's
    /// Z-up centimetres only at its engine boundary). Rotation uses System.Numerics
    /// quaternion components (x, y, z, w), camera/actor local forward = +Z, matching the
    /// value convention of Unity's Quaternion (Euler Z-X-Y order).
    /// </para>
    /// <para>
    /// <b>Canonical conversion from raw GameBox data:</b>
    /// positions <c>(-x/20, y/20, z/20)</c>, normals <c>(-x, y, z)</c>, object Euler
    /// <c>(x, -y, z)</c>, CVD positions <c>(-x/20, z/20, -y/20)</c>, CVD scales
    /// <c>(x, z, y)</c>, CVD quaternions <c>(-x, z, -y, w)</c>, MV3 positions
    /// <c>(-x/1270, y/1270, z/1270)</c>, actor yaw from facing direction <c>-facing</c>
    /// degrees around +Y, actor forward <c>(sin yaw, 0, cos yaw)</c>.
    /// </para>
    /// <para>
    /// <b>View boundary:</b> Never add an extra axis flip in MC. Unity uses this space
    /// directly; Godot (right-handed) mirrors X once at its rendering/input boundary
    /// (positions/directions <c>(-x, y, z)</c>, quaternions <c>(x, -y, -z, w)</c>);
    /// Unreal maps this Y-up/metre space to UE Z-up/centimetres in SceneCoordinates.
    /// </para>
    /// </summary>
    public static partial class SceneUnits
    {
        /// <summary>Raw GameBox position/normal units per metre (also used by POL/SCN/CVD).</summary>
        public const float UnitsPerMetre = 20f;

        /// <summary>Raw MV3 vertex units per metre (1270).</summary>
        public const float Mv3UnitsPerMetre = Mv3Pose.UnitsPerMetre;

        /// <summary>Raw MV3/SCE animation ticks per second (4800).</summary>
        public const float TicksPerSecond = 4800f;

        /// <summary>Converts a raw GameBox position to canonical Y-up metres: (-x/20, y/20, z/20).</summary>
        public static Vector3 FromGameBox(GameBoxVector3 v, float scale = UnitsPerMetre)
            => new(-v.X / scale, v.Y / scale, v.Z / scale);

        /// <summary>Converts canonical Y-up metres back to raw GameBox position: (-x*20, y*20, z*20).</summary>
        public static GameBoxVector3 ToGameBox(Vector3 v, float scale = UnitsPerMetre)
            => new(-v.X * scale, v.Y * scale, v.Z * scale);
    }

    public enum EndOfPathActionType
    {
        Idle = 0,
        DisposeSelf,
        WaitAndReverse
    }

    public sealed class MovementPath
    {
        public MovementMode MovementMode { get; private set; }

        public EndOfPathActionType EndOfPathAction { get; private set; }

        public bool IgnoreObstacle { get; private set; }

        private readonly List<Vector3> _wayPoints = new ();

        private int _currentWayPointIndex;

        public void SetPath(Vector3[] wayPoints,
            MovementMode movementMode,
            EndOfPathActionType endOfPathAction,
            bool ignoreObstacle)
        {
            Clear();

            _wayPoints.AddRange(wayPoints);
            _currentWayPointIndex = 0;

            MovementMode = movementMode;
            EndOfPathAction = endOfPathAction;
            IgnoreObstacle = ignoreObstacle;
        }

        public void Clear()
        {
            MovementMode = 0;
            EndOfPathAction = EndOfPathActionType.Idle;
            _wayPoints.Clear();
            _currentWayPointIndex = 0;
        }

        public bool MoveToNextWayPoint()
        {
            return ++_currentWayPointIndex < _wayPoints.Count;
        }

        public bool IsEndOfPath()
        {
            return !(_wayPoints.Count > 0 && _currentWayPointIndex < _wayPoints.Count);
        }

        public Vector3[] GetAllWayPoints()
        {
            return _wayPoints.ToArray();
        }

        public Vector3 GetCurrentWayPoint()
        {
            return _wayPoints[_currentWayPointIndex];
        }
    }
}
