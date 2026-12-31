namespace Pal4.Core.Game;

using System;
using System.Numerics;
using Pal4.Core.AngelScript;

public sealed partial class Pal4GameSession
{
    /// <summary>Effective visibility, including authored defaults before any override.</summary>
    public bool IsObjectVisible(string name)
    {
        foreach (var obj in Population.Objects)
            if (obj.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                return _objectVisible.TryGetValue(name, out bool visible) ? visible : obj.InitiallyVisible;
        return false;
    }

    private AsHostResult GetVisibleObject(AsVm vm, string name)
    {
        vm.SetReturnI32(IsObjectVisible(ResolveString(vm, vm.PopU32())) ? 1 : 0);
        return AsHostResult.Completed;
    }

    private AsHostResult ObjectBlend(AsVm vm, string name)
    {
        string obj = ResolveString(vm, vm.PopU32());
        float seconds = vm.PopF32();
        bool wait = vm.PopBool();
        // Match OpenPAL3's observable state first: update rendering and
        // queries together. Material opacity interpolation is a later step.
        _objectVisible[obj] = name == "giOBJBlendIn";
        VisibilityRevision++;
        Log?.Invoke($"[game] {name} '{obj}' visible={_objectVisible[obj]}");
        if (!wait || !float.IsFinite(seconds) || seconds <= 0) return AsHostResult.Completed;
        float remaining = seconds;
        return AsHostResult.Yield((v, delta) =>
        {
            remaining -= delta;
            return remaining <= 0 ? AsContinuationState.Completed : AsContinuationState.Loop;
        });
    }

}
