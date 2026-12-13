namespace ManagedSharpDemo;

using System.Numerics;
using Pal5.Core.Game;
using UnrealSharp;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeAssets;
using UnrealSharp.SharpDemo;

/// <summary>
/// PAL5 <c>map.Weather(type, count, speed)</c>: camera-local rain (1), snow
/// (2) or drifting leaves (3). The retail particle tables are not wired yet,
/// so this uses small procedural billboards/streaks with a segmented update
/// that follows the story camera.
/// </summary>
internal sealed class Pal5WeatherView : IDisposable
{
    private sealed class Drop
    {
        public float X;
        public float Y;
        public float Z;
        public float Phase;
    }

    private const int MaxDrops = 800;
    private readonly AActor _owner;
    private readonly List<Drop> _drops = new();
    private UStaticMeshComponent? _mesh;
    private readonly List<FTransform> _transforms = new();
    private UTexture2D? _texture;
    private UMaterialInterface? _material;
    private int _type;
    private int _revision = -1;
    private float _lastUpdate = -1f;

    public Pal5WeatherView(AActor owner) => _owner = owner;

    public void Tick(float time, Pal5ScriptContext context, Vector3 eye, Vector3 look)
    {
        if (context.WeatherRevision != _revision)
        {
            _revision = context.WeatherRevision;
            Rebuild(context.WeatherType, context.WeatherCount);
            _lastUpdate = -1f;
        }
        if (_material == null || _type <= 0 || _drops.Count == 0) return;
        if (time - _lastUpdate < 1f / 30f) return;
        float dt = _lastUpdate < 0f ? 1f / 30f : Math.Min(time - _lastUpdate, 0.1f);
        _lastUpdate = time;
        Vector3 direction = look - eye;
        Vector3 forward = direction.LengthSquared() > 1e-8f ? Vector3.Normalize(direction) : Vector3.UnitZ;
        var yaw = Pal5SceneView.Pal5Yaw(forward.X, forward.Z) * MathF.PI / 360f;
        var rotation = new FQuat(0, 0, MathF.Sin(yaw), MathF.Cos(yaw));
        _transforms.Clear();

        foreach (Drop drop in _drops)
        {
            if (_type == 1)
            {
                drop.Y -= 1800f * context.WeatherSpeed * dt;
                drop.X += 260f * context.WeatherSpeed * dt;
            }
            else if (_type == 2)
            {
                drop.Y -= 180f * context.WeatherSpeed * dt;
                drop.X += MathF.Sin(time * 0.8f + drop.Phase) * 55f * dt;
                drop.Z += MathF.Cos(time * 0.6f + drop.Phase) * 35f * dt;
            }
            else
            {
                drop.Y -= 130f * context.WeatherSpeed * dt;
                drop.X += MathF.Sin(time * 1.3f + drop.Phase) * 90f * dt;
                drop.Z += MathF.Cos(time * 0.9f + drop.Phase) * 55f * dt;
            }

            if (drop.Y < -350f)
            {
                drop.Y = 900f + (drop.Phase * 137f % 300f);
                drop.X = (drop.Phase * 431f % 2400f) - 1200f;
                drop.Z = (drop.Phase * 613f % 2400f) - 1200f;
            }

            Vector3 center = eye + new Vector3(drop.X, drop.Y, drop.Z);
            _transforms.Add(new FTransform(rotation, Pal5SceneView.Pal5ToUnreal(center.X, center.Y, center.Z)));
        }

        if (_mesh is UInstancedStaticMeshComponent instances)
            instances.BatchUpdateInstancesTransforms(0, _transforms, false, true, true);
        else if (_mesh != null)
            _mesh.SetRelativeTransform(_transforms[0], false, out _, true);
        else
        {
            // Local -Y is PAL camera right. Only the transforms move after creation.
            double size = _type switch { 1 => 2.2, 2 => 9, _ => 13 };
            double bottom = _type == 1 ? 0 : -size, top = _type == 1 ? 90 : size;
            var quad = URuntimeStaticMeshLibrary.BuildStaticMesh(
                new FVector[] { new(0, size, bottom), new(0, -size, bottom), new(0, size, top), new(0, -size, top) },
                new[] { 0, 2, 1, 1, 2, 3 },
                Enumerable.Repeat(new FVector(-1, 0, 0), 4).ToArray(),
                Enumerable.Repeat(new FVector4(0, -1, 0, -1), 4).ToArray(),
                new FVector2D[] { new(0, 1), new(1, 1), new(0, 0), new(1, 0) },
                Array.Empty<FVector2D>(), Array.Empty<FVector2D>(), Array.Empty<FVector2D>(),
                Array.Empty<FColor>(), new[] { 6 }, new[] { _material });
            if (quad != null) _mesh = URuntimeStaticMeshLibrary.AttachStaticMesh(_owner, quad, _transforms, false);
            if (_mesh == null)
            {
                UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", "[pal5] cannot create weather mesh");
                DisposeMesh();
            }
        }
    }

    private void Rebuild(int type, int count)
    {
        DisposeMesh();
        _drops.Clear();
        _type = Math.Clamp(type, 0, 3);
        if (_type == 0) return;

        int dropCount = Environment.GetEnvironmentVariable("PAL5_WEATHER_COUNT") is string countText &&
                 int.TryParse(countText, out int configured)
            ? Math.Clamp(configured, 16, MaxDrops)
            : Math.Clamp(count, 0, MaxDrops);
        if (dropCount == 0) return;
        for (int i = 0; i < dropCount; i++)
        {
            float t = i * 0.618034f;
            _drops.Add(new Drop
            {
                X = (t * 2400f % 2400f) - 1200f,
                Y = (i * 137f % 1200f) - 300f,
                Z = ((i * 613f + 211f) % 2400f) - 1200f,
                Phase = (i * 0.37f) % (MathF.PI * 2f),
            });
        }

        _texture = UPal3AssetHelper.CreateMippedTextureFromRgba(64, 64, BuildTexture(_type));
        if (_texture == null) return;
        _material = Pal5SurfaceMaterial.Create("translucent", _texture);
        UnrealSharp.Log.UnrealLogger.Log("Pal5",
            $"[pal5] weather type={_type} drops={_drops.Count}");
    }

    private static byte[] BuildTexture(int type)
    {
        const int size = 64;
        var pixels = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int offset = (y * size + x) * 4;
                if (type == 1)
                {
                    float dx = (x - size / 2f) / 2.4f;
                    float fade = 1f - MathF.Abs(y - size / 2f) / (size / 2f);
                    float alpha = MathF.Max(0f, 1f - dx * dx) * Math.Clamp(fade * 1.6f, 0f, 1f);
                    pixels[offset] = 155; pixels[offset + 1] = 195; pixels[offset + 2] = 225;
                    pixels[offset + 3] = (byte)(alpha * 150f);
                }
                else
                {
                    float dx = (x - size / 2f) / (size / 2f);
                    float dy = (y - size / 2f) / (size / 2f);
                    float d = dx * dx + dy * dy;
                    float alpha = MathF.Max(0f, 1f - d);
                    if (type == 2)
                    {
                        pixels[offset] = 242; pixels[offset + 1] = 248; pixels[offset + 2] = 255;
                        pixels[offset + 3] = (byte)(alpha * 235f);
                    }
                    else
                    {
                        pixels[offset] = 118; pixels[offset + 1] = 142; pixels[offset + 2] = 62;
                        pixels[offset + 3] = (byte)(alpha * 210f);
                    }
                }
            }
        }

        return pixels;
    }

    private void DisposeMesh()
    {
        if (_mesh != null && _mesh.IsValid()) _mesh.DestroyComponent(_owner);
        _mesh = null;
        _material = null;
        if (_texture != null) UPal3AssetHelper.ReleaseTransientAsset(_texture);
        _texture = null;
    }

    public void Dispose()
    {
        DisposeMesh();
        _drops.Clear();
        _revision = -1;
    }
}
