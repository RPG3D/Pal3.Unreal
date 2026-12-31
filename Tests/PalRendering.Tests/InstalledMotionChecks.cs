using System.Numerics;
using System.Text;
using Pal.Rendering;
using Pal3.Core;
using Pal3.Core.Contract.Constants;
using Pal3.Core.DataReader;
using Pal3.Core.DataReader.Cpk;
using Pal3.Core.DataReader.Cvd;
using Pal3.Core.FileSystem;
using Pal3.Rendering;
using Pal3.Runtime;
using Pal4.Core.Formats;
using Pal5.Core.Game;
using Pal5.Rendering;

// Opt-in checks using the installed assets. No original vertex or keyframe
// data is written to disk, and the baseline does not rely on fixed asset counts.
internal static class InstalledMotionChecks
{
    public static void Run(Action<bool, string> check)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        CheckScenes(Pal3Profile.Original, "PAL3_DATA_PATH", check);
        CheckScenes(Pal3Profile.SideStory, "PAL3A_DATA_PATH", check);
        CheckRotor(Root("PAL5_DATA"), check);
    }

    private static string Root(string variable) =>
        Environment.GetEnvironmentVariable(variable) is { Length: > 0 } root && Directory.Exists(root)
            ? root : throw new DirectoryNotFoundException($"Set {variable} to the game installation");

    private static void CheckScenes(Pal3Profile profile, string variable, Action<bool, string> check)
    {
        var crc = new Crc32Hash();
        crc.Init();
        var root = Root(variable);
        int codepage = int.TryParse(Environment.GetEnvironmentVariable(profile.IsPal3A ? "PAL3A_CODEPAGE" : "PAL3_CODEPAGE"),
            out int cp) && cp > 0 ? cp : 936;
        var archives = new CpkFileSystem(root, crc, codepage);
        foreach (var file in profile.Files.SceneCpkFileNames)
        {
            string relative = FileConstants.GetSceneCpkFileRelativePath(file);
            if (File.Exists(Path.Combine(root, relative))) archives.Mount(relative, codepage);
        }
        var reader = new Pal3Readers(profile).Get<CvdFile>();
        using var bindings = new InstanceBindings<int>((_, _) => { });
        int files = 0, sections = 0;
        foreach (var path in archives.Search(".cvd").Where(p => p.EndsWith(".cvd", StringComparison.OrdinalIgnoreCase)))
        {
            var player = new Pal3CvdPlayer(reader.Read(archives.ReadAllBytes(path), codepage));
            files++;
            sections += player.Sections.Count;
            for (int i = 0; i < player.Sections.Count; i++) bindings.Bind(i);
            player.Bind(bindings.Instances);
            for (int frame = 0; frame <= 6; frame++)
            {
                player.Seek(bindings.Instances, player.Duration * frame / 6);
                bindings.Instances.Flush();
                foreach (var section in player.Sections)
                {
                    var m = section.Mesh;
                    if (m.Positions.Any(p => !float.IsFinite(p.LengthSquared())) ||
                        m.Normals.Any(n => !float.IsFinite(n.LengthSquared())) ||
                        m.Uv.Any(uv => !float.IsFinite(uv.LengthSquared())))
                        throw new InvalidDataException($"Non-finite CVD sample in {path} {section.Name} at {player.Time}");
                }
            }
            bindings.Clear();
        }
        check(files > 0 && sections > 0, $"{profile.AppName} sampled {files} CVD files and {sections} sections");
    }

    private static void CheckRotor(string root, Action<bool, string> check)
    {
        var data = Pal5GameData.Load(root);
        var node = data.LoadNod(data.MapName(24)!).Nodes.First(n => n.AssetId == 2807);
        var asset = data.FindAsset(node.AssetId)!;
        var model = Pal5ModelReader.Read(data, node.AssetId)!;
        var rotor = model.Rotor!;
        var world = Pal5MeshView.PlaceNode(node, asset.NormalizedPath, model.Root, model.Cards).Transform;
        var placement = new Pal5RotorPlacement(node, rotor, world);
        var actor = Pal5ActorModel.Read(data.LoadModel(node.AssetId, out _)!);
        var clip = Pal4Animation.Read(data.Vfs.ReadAllBytes("/Model/" + asset.PropAnimationPath));
        var source = actor.Sections.Where(s => s.IsSkinned).ToArray();
        float worst = 0;
        int compared = 0;
        for (int step = 0; step <= 16; step++)
        {
            float time = clip.Duration * step / 16;
            actor.Sample(clip, time);
            var rigid = placement.Sample(time / rotor.PlaybackSpeed);
            for (int i = 0; i < rotor.Sections.Count; i++)
            {
                var geometry = placement.Geometry(rotor.Sections[i]);
                for (int v = 0; v < geometry.VertexCount; v++)
                {
                    var expected = Vector3.Transform(source[i].Positions[v], world);
                    var actual = Vector3.Transform(geometry.Vertex(v, default, false).Position, rigid);
                    worst = MathF.Max(worst, Vector3.Distance(expected, actual));
                    compared++;
                }
            }
        }
        check(placement.Spins && compared > 0 && worst < .02f,
            $"PAL5 rotor follows sampled bone motion, {compared} vertices, max error {worst}");
    }
}
