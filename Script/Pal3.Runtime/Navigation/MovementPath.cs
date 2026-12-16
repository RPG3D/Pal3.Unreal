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

    /// <summary>World units are metres, X-right, Y-up, Z-forward. Hosts convert at the rendering boundary.</summary>
    public static class SceneUnits
    {
        public const float UnitsPerMetre = 20f;

        public static Vector3 FromGameBox(GameBoxVector3 v, float scale = UnitsPerMetre)
            => new(-v.X / scale, v.Y / scale, v.Z / scale);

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
