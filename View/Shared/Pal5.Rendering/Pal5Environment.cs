using System.Numerics;
using Pal.Rendering;
using Pal5.Core.Formats;
using Pal5.Core.Game;

namespace Pal5.Rendering;

/// <summary>Snapshot the environment once when entering a map or its title scene.</summary>
public sealed class Pal5Environment
{
    public SceneEnvironment Frame { get; }
    public Vector3 SourceAmbient { get; }
    public Vector3 RigidAmbient { get; }
    public float GrassShade { get; }
    public Vector3 GrassSun => Frame.SunLight * Math.Max(-Frame.ShadowRay.Y, 0);
    public Vector3 TreeSun => -Frame.DirectRay * (.6f * Frame.DirectStrength);
    public uint? SkyboxId { get; }
    public SceneFog MaterialFog => Frame.Fog.Target == FogTarget.Surface ? Frame.Fog : default;
    public SceneFog WorldFog => Frame.Fog.Target == FogTarget.Scene ? Frame.Fog : default;
    public static Pal5Environment Empty { get; } = new(null, null, 1, false, true);

    public static Pal5Environment FromScene(Pal5Scene? scene, float ambientScale = 1) =>
        scene == null ? Empty : new Pal5Environment(scene.Env, scene.Info, ambientScale, FogDisabled);

    public static Pal5Environment FromMap(Pal5EnvFile? env, Pal5MapInfo? info) =>
        new(env, info, 1, FogDisabled);

    private static bool FogDisabled => Environment.GetEnvironmentVariable("PAL5_DISABLE_FOG") == "1";

    public static SceneFog ResolveFog(Pal5EnvFile? env, Pal5MapInfo? info, bool disabled)
    {
        if (disabled || env == null || Pal5Scene.ResolveFogRange(env, info) is not { } range) return default;
        var color = env.FogColor;
        return SceneFog.Create(info?.UseFog == 0 ? FogTarget.Surface : FogTarget.Scene,
            new Vector3(color.X, color.Y, color.Z), range.Start, range.End);
    }

    public static SceneFog SurfaceFog(Pal5Scene? scene) => scene?.Info?.UseFog == 0
        ? ResolveFog(scene.Env, scene.Info, FogDisabled) : default;

    private Pal5Environment(Pal5EnvFile? env, Pal5MapInfo? info, float ambientScale, bool disableFog, bool empty = false)
    {
        SourceAmbient = env?.Ambient ?? Vector3.One;
        GrassShade = Math.Clamp(info?.Ambient ?? .65f, 0, 1);
        float factor = empty ? 1 : GrassShade;
        float exposure = MathF.Sqrt(Math.Max(0, ambientScale));
        RigidAmbient = SourceAmbient * (.8f * exposure);
        var direct = env?.SunRay ?? -Vector3.UnitY;
        var shadow = env?.ShadowRay ?? direct;
        float yaw = (env?.SunAzimuth ?? 0) * MathF.PI / 180f;
        var right = new Vector3(MathF.Cos(yaw), 0, -MathF.Sin(yaw));
        SkyboxId = Environment.GetEnvironmentVariable("PAL5_DISABLE_SKY") == "1" ||
            Environment.GetEnvironmentVariable("PAL5_SKYBOX") == "0" ? null : env?.SkyboxAssetId;
        Frame = new SceneEnvironment(direct, shadow, right, Vector3.Cross(shadow, right),
            env?.SunColor ?? Vector3.One, Math.Clamp(info?.DLit ?? .6f, 0, 2),
            SourceAmbient * (factor * exposure), SourceAmbient * (1 - factor),
            ResolveFog(env, info, disableFog), SkyboxId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "",
            env?.SkyHeight ?? 0);
    }
}
