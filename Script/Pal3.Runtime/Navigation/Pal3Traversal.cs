using System.Numerics;
using Pal3.Core;
using Pal3.Core.Contract.Enums;
using Pal3.Core.Contract.Constants;
using Pal3.Core.DataReader.Scn;
using Pal3.Core.Primitives;
using Pal3.Game.Scene;

namespace Pal3.Runtime.Navigation;

public static class Pal3Traversal
{
    private const float MIN_JUMP_DISTANCE = 1.2f;
    private const float MAX_JUMP_DISTANCE = 8f;
    private const float MAX_JUMP_Y_DIFFERENTIAL = 3.5f;

    public static bool TryRiverLanding(Tilemap tilemap, ScnSceneInfo scene, IEnumerable<ScnObjectInfo> areas,
        TileCoord origin, int layer, out TileCoord landing)
    {
        landing = default;
        if (!scene.IsCity("m01")) return false;
        if (!tilemap.TryGetTile(origin, layer, out var originTile) || !originTile.IsWalkable()) return false;

        float bestDistance = MAX_JUMP_DISTANCE * MAX_JUMP_DISTANCE;
        bool found = false;
        foreach (var info in areas)
        {
            GameBoxRect rect = info.TileMapTriggerRect;
            if (info.Type != SceneObjectType.JumpableArea || info.LayerIndex != layer ||
                !rect.IsPointInsideRect(origin.X, origin.Y)) continue;

            // Each SCN region spans a short stretch of river. Flood its walkable
            // cells to exclude the bank the player is already standing on.
            var reachable = new HashSet<TileCoord> { origin };
            var pending = new Queue<TileCoord>();
            pending.Enqueue(origin);
            while (pending.TryDequeue(out var tile))
            {
                foreach (var offset in RiverWalkOffsets)
                {
                    var next = tile + offset;
                    if (rect.IsPointInsideRect(next.X, next.Y) &&
                        tilemap.TryGetTile(next, layer, out var step) && step.IsWalkable() && reachable.Add(next))
                        pending.Enqueue(next);
                }
            }

            Vector3 start = tilemap.GetWorldPosition(origin, layer);
            for (int y = rect.Top; y <= rect.Bottom; y++)
            for (int x = rect.Left; x <= rect.Right; x++)
            {
                var candidate = new TileCoord(x, y);
                if (reachable.Contains(candidate) || !tilemap.TryGetTile(candidate, layer, out var tile) ||
                    !tile.IsWalkable() || tile.DistanceToNearestObstacle < 2) continue;
                Vector3 delta = tilemap.GetWorldPosition(candidate, layer) - start;
                if (MathF.Abs(delta.Y) > MAX_JUMP_Y_DIFFERENTIAL) continue;
                float distance = delta.X * delta.X + delta.Z * delta.Z;
                if (distance < MIN_JUMP_DISTANCE * MIN_JUMP_DISTANCE || distance >= bestDistance) continue;
                bestDistance = distance;
                landing = candidate;
                found = true;
            }
        }

        return found;
    }

    private static readonly TileCoord[] RiverWalkOffsets =
    {
        new(1, 0), new(-1, 0), new(0, 1), new(0, -1)
    };


    // Prefer the opposite layer, then clearance, then the first sample in
    // authored order. Avoid allocating a list of all candidate positions.
    public static (Vector3 Position, int Layer) JumpTarget(Tilemap map, Pal3Profile profile,
        ScnSceneInfo scene, Vector3 start, int layer, Vector3 forward, Func<int, TileCoord, bool> inside)
    {
        bool unrestricted = !profile.IsPal3A && scene.Is("m15", "b1");
        Vector3 best = start;
        int bestLayer = layer, clearance = -1;
        for (float d = MIN_JUMP_DISTANCE; d <= MAX_JUMP_DISTANCE; d += 0.1f)
        {
            var point = start + forward * d;
            for (int i = 0; i < map.GetLayerCount(); ++i)
            {
                if (bestLayer != layer && i == layer) continue;
                if (!map.TryGetTile(point, i, out var cell) || !cell.IsWalkable()) continue;
                float y = cell.GameBoxYPosition / SceneUnits.UnitsPerMetre;
                if (MathF.Abs(y - start.Y) > MAX_JUMP_Y_DIFFERENTIAL ||
                    !unrestricted && !inside(i, map.GetTilePosition(point, i))) continue;
                if ((bestLayer != layer || i == layer) && cell.DistanceToNearestObstacle <= clearance) continue;
                best = point with { Y = y };
                bestLayer = i;
                clearance = cell.DistanceToNearestObstacle;
            }
        }
        return (best, bestLayer);
    }

    public static string MovementSound(Pal3Profile profile, int player, ActorActionType action, FloorType floor)
    {
        if (action is not (ActorActionType.Walk or ActorActionType.Run)) return string.Empty;
        bool walking = action == ActorActionType.Walk;
        if (profile.IsPal3A) return walking ? AudioConstants.MainActorWalkSfxName :
            player == (int)PlayerActorId.WangPengXu ? AudioConstants.WangPengXuFlySfxName : AudioConstants.MainActorRunSfxName;
        string prefix = walking ? AudioConstants.MainActorWalkSfxNamePrefix : AudioConstants.MainActorRunSfxNamePrefix;
        return prefix + (floor switch { FloorType.Grass => 'b', FloorType.Snow => 'c', FloorType.Sand => 'd', _ => 'a' });
    }
}
