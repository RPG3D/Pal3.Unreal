using Pal3.Core.Contract.Constants;
using Pal3.Core.Primitives;
using Pal3.Core.DataReader.Scn;
using Pal3.Core.Contract.Enums;

namespace Pal3.Runtime.Navigation;

public enum Crossing { None, Enter, Exit }

/// <summary>Per-activation edge detection. A portal may not bounce the player back on entry.</summary>
public sealed class SceneTrigger(GameBoxRect area, int layer, double effectiveTime)
{
    private bool _inside;

    public static double EnabledAt(uint scriptId, double now) =>
        scriptId is > ScriptConstants.InvalidScriptId and < ScriptConstants.PortalScriptIdMax ? now + 1 : now;

    public static double EnabledAt(ScnObjectInfo obj, double now) =>
        obj.Type == SceneObjectType.Door ? now + 1 : EnabledAt(obj.ScriptId, now);

    public Crossing Visit(TileCoord tile, int currentLayer, bool movedByScript, double now)
    {
        if (currentLayer != layer || movedByScript || area.IsEmpty) return Crossing.None;
        bool inside = area.IsPointInsideRect(tile.X, tile.Y);
        if (inside == _inside || (inside && now < effectiveTime)) return Crossing.None;
        _inside = inside;
        return inside ? Crossing.Enter : Crossing.Exit;
    }
}

public readonly record struct SwitchPhase(int Previous, int Current)
{
    public SwitchPhase Advance() => new(Current, Current switch
    {
        -1 or 1 => 0,
        0 when Previous == 1 => -1,
        0 when Previous is 0 or -1 => 1,
        _ => Current
    });

    public int BridgeDirection => Current > Previous ? -1 : 1;
    public int RotationSteps(bool reversed) => (Current - Previous) * (reversed ? -1 : 1);
}
