// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Runtime.Navigation
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /*
     *  Use integer to represent 8 directions
     *
     *  5   4   3
     *      |
     *  6 -- -- 2
     *      |
     *  7   0   1
     *
     */

    public enum Direction
    {
        South       =    0,
        SouthEast   =    1,
        East        =    2,
        NorthEast   =    3,
        North       =    4,
        NorthWest   =    5,
        West        =    6,
        SouthWest   =    7,
    }

    public static class DirectionUtils
    {
        public static IEnumerable<Direction> AllDirections => Enum.GetValues(typeof(Direction)).Cast<Direction>();

        public static Direction GetDirectionFromTileCoord(TileCoord vector)
        {
            return (vector.X, vector.Y) switch
            {
                (+0, +1) => Direction.North,
                (+1, +1) => Direction.NorthEast,
                (+1, +0) => Direction.East,
                (+1, -1) => Direction.SouthEast,
                (+0, -1) => Direction.South,
                (-1, -1) => Direction.SouthWest,
                (-1, +0) => Direction.West,
                (-1, +1) => Direction.NorthWest,
                _ => throw new ArgumentOutOfRangeException(nameof(vector), vector, null)
            };
        }

        public static TileCoord ToTileCoord(Direction direction)
        {
            return direction switch
            {
                Direction.North      => new TileCoord(+0, +1),
                Direction.NorthEast  => new TileCoord(+1, +1),
                Direction.East       => new TileCoord(+1, +0),
                Direction.SouthEast  => new TileCoord(+1, -1),
                Direction.South      => new TileCoord(+0, -1),
                Direction.SouthWest  => new TileCoord(-1, -1),
                Direction.West       => new TileCoord(-1, +0),
                Direction.NorthWest  => new TileCoord(-1, +1),
                _ => throw new ArgumentOutOfRangeException(nameof(direction), direction, null)
            };
        }
    }
}
