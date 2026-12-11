namespace ManagedSharpDemo;

using System.Numerics;
using Pal5.Core.Game;
using UnrealSharp;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.ProceduralMeshComponent;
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
    private UProceduralMeshComponent? _mesh;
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
        if (_mesh == null || _type <= 0 || _drops.Count == 0) return;
        if (time - _lastUpdate < 1f / 30f) return;
        float dt = _lastUpdate < 0f ? 1f / 30f : Math.Min(time - _lastUpdate, 0.1f);
        _lastUpdate = time;
        Vector3 direction = look - eye;
        Vector3 forward = direction.LengthSquared() > 1e-8f ? Vector3.Normalize(direction) : Vector3.UnitZ;
        Vector3 horizontal = Vector3.Cross(Vector3.UnitY, forward);
        Vector3 right = horizontal.LengthSquared() > 1e-8f ? Vector3.Normalize(horizontal) : Vector3.UnitX;
        Vector3 up = new(0f, 1f, 0f);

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
        }

        var positions = new List<FVector>(_drops.Count * 4);
        var normals = new List<FVector>(_drops.Count * 4);
        var uvs = new List<FVector2D>(_drops.Count * 4);
        FVector normal = Pal5SceneView.Pal5ToUnreal(-forward.X, -forward.Y, -forward.Z);
        foreach (Drop drop in _drops)
        {
            Vector3 center = eye + new Vector3(drop.X, drop.Y, drop.Z);
            if (_type == 1)
            {
                Vector3 side = right * 2.2f;
                Vector3 top = up * 90f;
                AddQuad(positions, normals, uvs, normal,
                    Pal5SceneView.Pal5ToUnreal(center.X - side.X, center.Y, center.Z - side.Z),
                    Pal5SceneView.Pal5ToUnreal(center.X + side.X, center.Y, center.Z + side.Z),
                    Pal5SceneView.Pal5ToUnreal(center.X - side.X + top.X, center.Y + top.Y, center.Z - side.Z + top.Z),
                    Pal5SceneView.Pal5ToUnreal(center.X + side.X + top.X, center.Y + top.Y, center.Z + side.Z + top.Z));
            }
            else
            {
                float size = _type == 2 ? 9f : 13f;
                Vector3 side = right * size;
                Vector3 top = up * size;
                AddQuad(positions, normals, uvs, normal,
                    Pal5SceneView.Pal5ToUnreal(center.X - side.X - top.X, center.Y - top.Y, center.Z - side.Z - top.Z),
                    Pal5SceneView.Pal5ToUnreal(center.X + side.X - top.X, center.Y - top.Y, center.Z + side.Z - top.Z),
                    Pal5SceneView.Pal5ToUnreal(center.X - side.X + top.X, center.Y + top.Y, center.Z - side.Z + top.Z),
                    Pal5SceneView.Pal5ToUnreal(center.X + side.X + top.X, center.Y + top.Y, center.Z + side.Z + top.Z));
            }
        }

        _mesh.UpdateMeshSection(0, positions, normals, uvs, Array.Empty<FVector2D>(),
            Array.Empty<FVector2D>(), Array.Empty<FVector2D>(), Array.Empty<FLinearColor>(),
            Array.Empty<FProcMeshTangent>());
    }

    private static void AddQuad(List<FVector> positions, List<FVector> normals,
        List<FVector2D> uvs, FVector normal, FVector a, FVector b, FVector c, FVector d)
    {
        positions.Add(a); positions.Add(b); positions.Add(c); positions.Add(d);
        for (int i = 0; i < 4; i++) normals.Add(normal);
        uvs.Add(new FVector2D(0f, 1f));
        uvs.Add(new FVector2D(1f, 1f));
        uvs.Add(new FVector2D(0f, 0f));
        uvs.Add(new FVector2D(1f, 0f));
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
            : count;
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
        _mesh = _owner.AddComponentByClass<UProceduralMeshComponent>(false, new FTransform());
        _mesh.CastShadow = false;
        var positions = new List<FVector>(_drops.Count * 4);
        var normals = new List<FVector>(_drops.Count * 4);
        var uvs = new List<FVector2D>(_drops.Count * 4);
        var indices = new List<int>(_drops.Count * 6);
        for (int i = 0; i < _drops.Count; i++)
        {
            int v = i * 4;
            for (int j = 0; j < 4; j++)
            {
                positions.Add(default);
                normals.Add(default);
                uvs.Add(new FVector2D(j is 0 or 2 ? 0f : 1f, j < 2 ? 1f : 0f));
            }

            indices.Add(v); indices.Add(v + 2); indices.Add(v + 1);
            indices.Add(v + 1); indices.Add(v + 2); indices.Add(v + 3);
        }

        UPal3DebugOverlay.CreateProceduralSection(_mesh, 0, positions, indices, normals, uvs,
            Array.Empty<FVector2D>(), false);
        _mesh.SetMaterial(0, _material);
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
