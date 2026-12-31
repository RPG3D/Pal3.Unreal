using System.Numerics;
using Pal.Rendering;
using Pal3.Core.Command.SceCommands;
using Pal3.Runtime.Navigation;

namespace Pal3.Rendering;

public static class Pal3Environment
{
    // PAL3A supplies a GameBox-distance linear ramp and byte-range RGB.
    public static SceneFog Fog(SceneEnableFogCommand command) => SceneFog.Create(FogTarget.Scene,
        new Vector3(command.Red, command.Green, command.Blue) / 255f,
        Math.Max(0, SceneUnits.FromGameBoxDistance(command.StartDistance)),
        SceneUnits.FromGameBoxDistance(command.EndDistance));
}
