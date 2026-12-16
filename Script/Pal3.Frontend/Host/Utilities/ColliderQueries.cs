// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Engine.Utilities
{
    using global::Pal3.Presentation;

    public static class ColliderQueries
    {
        public static bool IsPointInsideCollider(Collider collider, Vector3 point, float tolerance = 0f)
        {
            // Collider bounds are not wired to UE yet; conservative default.
            return false;
        }
    }
}
