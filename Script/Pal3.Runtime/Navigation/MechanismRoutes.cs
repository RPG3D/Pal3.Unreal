using System.Numerics;
using Pal3.Core;
using Pal3.Core.DataReader.Scn;
using Pal3.Core.Contract.Enums;
using Pal3.Core.Contract.Constants;
using Pal3.Game.Scene;

namespace Pal3.Runtime.Navigation;

public readonly record struct ClimbRoute(Vector3 Lower, Vector3 LowerExit, int LowerLayer,
    Vector3 Upper, Vector3 UpperExit, int UpperLayer, bool Up)
{
    public float Height => Upper.Y - Lower.Y;
    public Vector3 Entry => Up ? Lower : Upper;
    public Vector3 Exit => Up ? UpperExit : LowerExit;
    public int ExitLayer => Up ? UpperLayer : LowerLayer;
    public float HeightAt(float seconds) => (Up ? 1 : -1) *
        Math.Clamp(seconds * ActorConstants.PlayerActorClimbSpeed, 0, Height);
}

public readonly record struct ElevatorRoute(Vector3 Entry, Vector3 End, Vector3 Exit, byte Layer, float Seconds);
public readonly record struct LiftMotion(float Height, float Seconds);

public static class MechanismRoutes
{
    public static ClimbRoute Climb(Tilemap map, ScnObjectInfo obj, Vector3 center, Vector3 forward,
        float playerY, int layer)
    {
        var p = obj.Parameters;
        int lower = p[4] == 1 ? 0 : layer, upper = p[4] == 1 ? 1 : layer;
        var a = map.GetWorldPosition(new(p[0], p[1]), lower);
        var b = map.GetWorldPosition(new(p[2], p[3]), upper);
        if (a.Y > b.Y)
        {
            (a, b) = (b, a);
            (lower, upper) = (upper, lower);
        }
        var axis = forward.LengthSquared() > 1e-10f ? Vector3.Normalize(forward) : Vector3.Zero;
        return new((center + axis) with { Y = a.Y }, a, lower, (center - axis) with { Y = b.Y }, b, upper,
            MathF.Abs(playerY - a.Y) < MathF.Abs(playerY - b.Y));
    }

    public static ClimbRoute ScriptClimb(Vector3 center, Vector3 forward, float playerY, int layer,
        float height, bool up)
    {
        var axis = forward.LengthSquared() > 1e-10f ? Vector3.Normalize(forward) : Vector3.Zero;
        float rise = Math.Max(0, height);
        var lower = center with { Y = up ? playerY : playerY - rise };
        var upper = center with { Y = up ? playerY + rise : playerY };
        return new(lower + axis * .5f, lower + axis * 1.5f, layer,
            upper - axis * .5f, upper - axis * 1.5f, layer, up);
    }

    public static Vector3[] Path(ScnPath path)
    {
        int count = Math.Clamp(path.NumberOfWaypoints, 0, path.GameBoxWaypoints?.Length ?? 0);
        var points = new Vector3[count];
        for (int i = 0; i < count; i++) points[i] = SceneUnits.FromGameBox(path.GameBoxWaypoints![i]);
        return points;
    }

    public static Vector3 Fall(Tilemap map, ScnObjectInfo obj, Vector3 current, float playerY) =>
        current with { Y = map.TryGetTile(current, obj.LayerIndex, out var tile)
            ? tile.GameBoxYPosition / SceneUnits.UnitsPerMetre : playerY };

    public static Vector3? PropCollider(Pal3Profile profile, ScnSceneInfo scene, ScnObjectInfo obj)
    {
        if (profile.IsPal3A)
        {
            if (scene.Is("m03", "1") && obj.Id == 46) return Vector3.Zero;
            if (scene.Is("m12", "1") && obj.Id == 15) return new(2.5f, 0, 0);
            if (scene.Is("m18", "4") && obj.Id == 11) return new(1, 0, 1);
        }
        else if ((scene.Is("m10", "5") && obj.Id == 18) || (scene.Is("m15", "2") && obj.Id == 15) ||
                 (obj.Parameters[0] == 0 && (scene.IsCity("m24") ||
                  scene.IsCity("m22") && !(scene.IsScene("3") && obj.Id == 45))))
            return Vector3.Zero;
        return null;
    }

    public static (Vector3 Center, float Degrees) Mushroom(Tilemap map, ScnObjectInfo obj) =>
        (map.GetWorldPosition(new(obj.Parameters[0], obj.Parameters[1]), obj.LayerIndex),
            obj.SwitchState == 1 ? obj.Parameters[2] : -obj.Parameters[2]);

    public static ElevatorRoute Elevator(Tilemap map, ScnObjectInfo obj)
    {
        var area = obj.TileMapTriggerRect;
        var a = map.GetWorldPosition(new((area.Left + area.Right) / 2, (area.Top + area.Bottom) / 2), obj.LayerIndex);
        byte layer = checked((byte)obj.Parameters[0]);
        var b = map.GetWorldPosition(map.GetTilePosition(a, layer), layer);
        var exit = b + Vector3.UnitZ * 5;
        if (map.TryGetTile(exit, layer, out var tile)) exit.Y = tile.GameBoxYPosition / SceneUnits.UnitsPerMetre;
        return new(a, b, exit, layer, Vector3.Distance(a, b) / 9f);
    }

    public static Vector3 PedalStop(Tilemap map, ScnObjectInfo obj, int layer) =>
        map.GetWorldPosition(new(obj.Parameters[2 * layer], obj.Parameters[2 * layer + 1]), layer);

    public static ElevatorRoute Pedal(Tilemap map, ScnObjectInfo obj, Vector3 center, float halfHeight)
    {
        byte layer = (byte)(1 - obj.LayerIndex);
        var a = PedalStop(map, obj, obj.LayerIndex);
        var b = PedalStop(map, obj, layer);
        return new(center with { Y = a.Y }, center with { Y = b.Y + halfHeight }, b, layer,
            Vector3.Distance(a, b) / 3f);
    }

    public static bool IsBlocker(ScnObjectInfo obj) => obj.Parameters[4] == 1 && obj.Parameters[5] == 1;

    public static LiftMotion RoadLift(ScnSceneInfo scene, ScnObjectInfo obj, float currentY)
    {
        var p = obj.Parameters;
        if (IsBlocker(obj)) return new(currentY - p[2] / SceneUnits.UnitsPerMetre, 0.5f);
        float low = scene.Is("m05", "3") ? 0 : (float)p[0] * p[4] / SceneUnits.UnitsPerMetre;
        float high = (float)p[2] * p[5] / SceneUnits.UnitsPerMetre;
        return new(MathF.Abs(currentY - low) < MathF.Abs(currentY - high) ? high : low,
            scene.Is("m06", "2") ? 0.3f : 2f);
    }

    public static LiftMotion Water(ScnObjectInfo obj, float currentY) =>
        obj.Type == SceneObjectType.WaterSurface
            ? new(currentY - 4f, 3f) : new(obj.Parameters[0] / SceneUnits.UnitsPerMetre, 4f);
}

public sealed class CarrierRoute
{
    private readonly Vector3[] _points;
    public bool SyncGroup { get; }
    public bool IgnoreExitObstacles { get; }
    public int Count => _points.Length;
    public Vector3 this[int index] => _points[index];

    public CarrierRoute(Pal3Profile profile, ScnSceneInfo scene, ScnObjectInfo obj, Vector3 position)
    {
        _points = MechanismRoutes.Path(obj.Path);
        int count = _points.Length;
        if (count > 1 && Vector3.DistanceSquared(position, _points[0]) >= Vector3.DistanceSquared(position, _points[^1]))
            Array.Reverse(_points);
        SyncGroup = profile.IsPal3A && scene.Is("m07", "2") && obj.LinkedObjectGroupId != 0;
        IgnoreExitObstacles = profile.IsPal3A ? !scene.Is("m11", "4") : !scene.Is("m17", "7");
    }

    public float TravelTime(Vector3 from, int index) => Vector3.Distance(from, _points[index]) / 5f;

    public Vector3 Exit(Vector3 player, Vector3 size, bool returning)
    {
        var direction = returning ? _points[0] - _points[1] : _points[^1] - _points[^2];
        if (direction.LengthSquared() < 1e-10f) return player;
        direction = Vector3.Normalize(direction);
        direction.Y = 0;
        return player + direction * (new Vector2(size.X, size.Z).Length() * 0.5f + (returning ? 1.4f : 1.5f));
    }
}
