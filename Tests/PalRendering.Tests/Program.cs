using System.Runtime.CompilerServices;
using Pal.Rendering;
using Pal3.Rendering;
using Pal5.Rendering;

int checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException(name);
    Console.WriteLine("PASS " + name);
    checks++;
}

var released = new List<string>();
var cache = new TextureCache<string?>(s => s != null, s => released.Add(s!));
var key = new TextureKey("mount/trees/A.dds");
cache.Begin(key).Publish("color");
Check(cache.TryGet(new TextureKey("MOUNT/trees/a.DDS"), out var hit) && hit == "color",
    "source names are case insensitive");
Check(!cache.TryGet(key with { Linear = true }, out _) && !cache.TryGet(key with { Mipmaps = false }, out _) &&
    !cache.TryGet(key with { Variant = "corrected" }, out _) && !cache.TryGet(new("other/trees/A.dds"), out _),
    "mount, sampling and pixel conversions separate resources");
var missing = new TextureKey("missing");
cache.Begin(missing).Publish(null);
Check(cache.TryGet(missing, out var absent) && absent == null && cache.Failed == 1 && cache.Loaded == 1,
    "a negative entry avoids repeated loads within one scene");
var pending = cache.Begin(new("pending"));
cache.Clear();
Check(!pending.IsCurrent && cache.Loaded == 0 && cache.Failed == 0 && released.SequenceEqual(["color"]),
    "clear retires owned entries and invalidates pending work");
var a = cache.Begin(key);
cache.Clear();
var b = cache.Begin(key);
var duplicate = cache.Begin(key);
b.Publish("new");
Check(a.Publish("old") == null && duplicate.Publish("extra") == "new" &&
    released.SequenceEqual(["color", "old", "extra"]) && cache.Loaded == 1,
    "an empty intermediate scene still invalidates old work, and duplicate completions release their own upload");
var last = cache.Begin(new("last"));
cache.Dispose();
cache.Dispose();
Check(last.Publish("late") == null && released.SequenceEqual(["color", "old", "extra", "new", "late"]),
    "dispose is idempotent and consumes late uploads");
bool rejected = false;
try { cache.Begin(key); }
catch (ObjectDisposedException) { rejected = true; }
Check(rejected, "disposed owners reject new requests");

var attempts = new List<int>();
var broken = new TextureCache<int>(x => x > 0, x =>
{
    attempts.Add(x);
    if (x == 1) throw new IOException("test");
});
broken.Begin(key).Publish(1);
broken.Begin(missing).Publish(2);
try { broken.Clear(); }
catch (AggregateException e) when (e.InnerExceptions.Count == 1) { }
Check(broken.Loaded == 0 && attempts.Order().SequenceEqual([1, 2]), "one bad release does not strand other textures");

int collections = 0;
var tracked = new OwnerTrackedResources<string>(released.Add, () => collections++);
var survivor = new object();
tracked.Track(survivor, "live");
TrackTemporary(tracked);
tracked.RequestCollectionAfterNextFullGc();
GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
tracked.Tick();
Check(released.Contains("temporary") && !released.Contains("live") && collections == 1,
    "a UI owner can outlive a scene while abandoned resources retire");
GC.KeepAlive(survivor);
tracked.Release("live");
tracked.Clear();
Check(released.Count(x => x == "live") == 1, "explicit release and teardown cannot retire a binding twice");

var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
{
    [@"room\a.dds"] = [1], [@"hall\a.dds"] = [2], [@"room\b.tga"] = [3]
};
int reads = 0;
string Decode(byte[] bytes, out bool alpha) { alpha = bytes[0] == 1; return bytes[0].ToString(); }
using (var textures = new Pal3TextureSet<string>(files.ContainsKey, path => { reads++; return files[path]; },
    Decode, "white", released.Add, _ => throw new Exception("unexpected decode error")))
{
    Check(textures.GetTexture("room/", "a.tga", out bool alpha) == "1" && alpha &&
        textures.GetTexture("ROOM", "A.dds") == "1" && reads == 1,
        "original texture aliases reuse one DDS upload and preserve its alpha metadata");
    Check(textures.GetTexture("hall", "a.tga") == "2", "matching names in different directories stay distinct");
    Check(textures.GetTexture("room", "b.dds") == "white" && textures.GetTexture("room", "b.tga") == "3",
        "a direct DDS miss leaves the TGA fallback usable");
    var profile = Pal3.Core.Pal3Profile.SideStory;
    var skyPaths = profile.Files.SkyBoxTexturePathFormat.Select(f => string.Format(f, 1)).ToArray();
    for (int i = 0; i < 5; i++) files[skyPaths[i]] = [(byte)(10 + i)];
    int beforeSky = reads;
    Check(textures.LoadSky(profile, 1) == null && reads == beforeSky,
        "incomplete sky does not upload any faces");
    files[Pal3TexturePath.ReplaceExtension(skyPaths[5], ".dds")] = [15];
    Check(textures.LoadSky(profile, 1) is ["10", "11", "12", "13", "14", "15"],
        "PAL3A sky loads all six faces including DDS substitution");
    Check(Pal3Sky.Load<string>(profile, 1, _ => true, (_, name) => name.EndsWith("_up.tga") ? null : name) == null,
        "one failed face decode rejects the entire sky");
    var corners = new List<System.Numerics.Vector3>();
    for (int i = 0; i < 6; i++)
    {
        var (center, right, up) = Pal3Sky.Basis(i);
        foreach (int x in new[] { -1, 1 })
        foreach (int y in new[] { -1, 1 })
            corners.Add(center + x * right + y * up);
    }
    Check(corners.Distinct().Count() == 8 && corners.GroupBy(v => v).All(group => group.Count() == 3),
        "sky faces meet at all eight corners");
    Check(Pal3Portal.Texture(true) == "trans.tga" && Pal3Portal.Texture(false) == "trans.dds" &&
        Math.Abs(Pal3Portal.Size(256, 256).X - 3.328f) < .0001f, "portal uses edition texture and world scale");
    textures.Clear();
    Check(!released.Contains("white") && textures.Loaded == 0 && textures.Failed == 0, "white survives map clear");
}
Check(released.Count(x => x == "white") == 1, "white is released with its session");

var host = new RecordedBackend();
int failures = 0;
using (var textures = new Pal5TextureSet<RgbaTexture>(ReadImage, host, host.Released.Add, _ => failures++))
{
    var color = textures.GetTexture("mask.tga").Texture!;
    var linear = textures.GetTexture("mask.tga", linear: true).Texture!;
    Check(color != linear && !color.Linear && linear.Linear && textures.Loaded == 2 &&
        textures.GetTexture("MASK.TGA").Texture == color, "linear data and color do not alias");
    var crop = textures.GetNormalizedRegion("mask.tga", .5f, .5f, 1, 1)!;
    Check(crop.Width == 1 && crop.Height == 1 && crop.PixelsFor(TextureOrigin.TopLeft)[0] == 4 &&
        textures.GetImageMetrics("mask.tga") == (2, 2, true), "crop and metrics agree on the image origin");
    textures.GetTexture("missing.tga");
    textures.GetTexture("missing.tga", linear: true);
    Check(failures == 1 && textures.Failed == 1, "sampling variants share a source read failure");
    textures.Clear();
    Check(host.Released.Count == 2 && host.Released.Contains(color) && host.Released.Contains(linear) &&
        !host.Released.Contains(crop) && !host.Released.Contains(textures.White), "only the caller owns a cropped texture");
    textures.GetTexture("missing.tga");
    Check(failures == 2, "map transition resets missing-source knowledge");
}
Check(host.Released.Count == 3, "session teardown also releases the fallback");
MeshChecks.Run(Check);
InstanceChecks.Run(Check);
MotionChecks.Run(Check);
ActorPlaybackChecks.Run(Check);
MaterialPlaybackChecks.Run(Check);
if (args.Contains("--installed-materials")) MaterialPlaybackChecks.Installed(Check);
if (args.Contains("--installed-actors")) ActorPlaybackChecks.Installed(Check);
CameraChecks.Run(Check);
TerrainChecks.Run(Check);
EnvironmentChecks.Run(Check);
if (args.Contains("--installed-vegetation")) EnvironmentChecks.Installed(Check);
if (args.Contains("--installed-terrain")) TerrainChecks.Installed(Check);
if (args.Contains("--installed-motion")) InstalledMotionChecks.Run(Check);
Console.WriteLine($"PASS {checks} rendering checks");

[MethodImpl(MethodImplOptions.NoInlining)]
static void TrackTemporary(OwnerTrackedResources<string> resources) => resources.Track(new object(), "temporary");

static byte[] ReadImage(string path) => path == "mask.tga" ?
    [0,0,2,0,0,0,0,0,0,0,0,0,2,0,2,0,32,32, 0,0,1,255, 0,0,2,255, 0,0,3,255, 0,0,4,0] :
    throw new FileNotFoundException();

sealed class RecordedBackend : IRgbaTextureBackend<RgbaTexture>
{
    public List<RgbaTexture> Released { get; } = [];
    public RgbaTexture Upload(RgbaTexture image) => new(image.Width, image.Height,
        (byte[])image.PixelsFor(image.Origin).Clone(), image.Mipmaps, image.Origin, image.Linear);
}
