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

/// <summary>Ground sprite in metres. Original effect sizes use centimetres per pixel.</summary>
public static class Pal3Portal
{
    public const float Scale = 1.3f;
    public const float Height = .02f;
    public const float DegreesPerSecond = 5f;
    public static string Texture(bool sideStory) => sideStory ? "trans.tga" : "trans.dds";
    public static Vector2 Size(int width, int height) => new Vector2(width, height) * (Scale / 100f);
}

/// <summary>One complete sky in SCN order. Never mix missing faces with fallback white textures.</summary>
public static class Pal3Sky
{
    public static T[]? Load<T>(Pal3.Core.Pal3Profile profile, uint id, Func<string, bool> exists,
        Func<string, string, T?> read) where T : class
    {
        const char separator = Pal3.Core.DataReader.Cpk.CpkConstants.DirectorySeparatorChar;
        var formats = profile.Files.SkyBoxTexturePathFormat;
        // Check the complete set before decoding or caching any face.
        var paths = new string[formats.Length];
        for (int i = 0; i < formats.Length; ++i)
        {
            string path = string.Format(System.Globalization.CultureInfo.InvariantCulture, formats[i], id);
            if (!exists(path) && !exists(Pal3TexturePath.ReplaceExtension(path, ".dds"))) return null;
            paths[i] = path;
        }
        var faces = new T[paths.Length];
        for (int i = 0; i < paths.Length; ++i)
        {
            string path = paths[i];
            int split = path.LastIndexOf(separator);
            if (split < 0 || read(path[..split], path[(split + 1)..]) is not { } texture) return null;
            faces[i] = texture;
        }
        return faces;
    }

    // X right, Y up, Z forward. Each face is described looking out from the eye.
    public static (Vector3 Center, Vector3 Right, Vector3 Up) Basis(int face) => face switch
    {
        0 => (-Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY),
        1 => (Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY),
        2 => (Vector3.UnitX, -Vector3.UnitZ, Vector3.UnitY),
        3 => (-Vector3.UnitZ, -Vector3.UnitX, Vector3.UnitY),
        4 => (Vector3.UnitY, Vector3.UnitX, -Vector3.UnitZ),
        5 => (-Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ),
        _ => throw new ArgumentOutOfRangeException(nameof(face))
    };
}
