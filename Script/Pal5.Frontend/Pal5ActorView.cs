namespace ManagedSharpDemo;

using System.Numerics;
using Pal4.Core.Formats;
using Pal5.Core.Formats;
using Pal5.Core.Game;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.ProceduralMeshComponent;
using UnrealSharp.SharpDemo;

/// <summary>One CPU-skinned PAL5 character (player or NPC).</summary>
internal sealed class Pal5ActorView : IDisposable
{
    private readonly AActor _owner;
    private readonly Pal5ActorModel _model;
    private readonly Pal5TextureCache _textures;
    private readonly UProceduralMeshComponent _mesh;
    private readonly List<FVector[]> _positions = new();
    private readonly string _modelPath;
    private bool _disposed;
    private bool _visible = true;
    private Vector3 _scale = Vector3.One;
    public uint ModelId { get; }

    public Pal5ActorView(AActor owner, Pal5GameData data, uint modelId, Pal5TextureCache textures)
    {
        ModelId = modelId;
        _owner = owner;
        _textures = textures;
        byte[]? bytes = data.LoadModel(modelId, out string modelPath);
        if (bytes == null) throw new FileNotFoundException($"PAL5 model {modelId} is missing");
        _modelPath = modelPath;
        _model = Pal5ActorModel.Read(bytes);
        _mesh = owner.AddComponentByClass<UProceduralMeshComponent>(false, new FTransform());
        _mesh.CastShadow = true;
        _model.Sample(null, 0f);
    }

    public bool Ready => _positions.Count == _model.Sections.Count;

    public bool BuildSections(Pal5GameData data, int textureLimit)
    {
        for (int index = _positions.Count; index < _model.Sections.Count; index++)
        {
            if (_textures.Count >= textureLimit) return false;
            Pal5ActorSection section = _model.Sections[index];
            if (textureLimit != int.MaxValue && !_textures.Prepare(data, _modelPath, section.Material.TextureName))
                return false;
            var positions = new FVector[section.Positions.Length];
            var normals = new FVector[section.Positions.Length];
            var uv = new List<FVector2D>(section.Uv.Length);
            for (int i = 0; i < section.Uv.Length; i++) uv.Add(new FVector2D(section.Uv[i].X, section.Uv[i].Y));
            for (int i = 0; i < positions.Length; i++)
            {
                Vector3 p = section.Positions[i];
                Vector3 n = section.Normals[i];
                positions[i] = Pal5SceneView.Pal5ToUnreal(p.X, p.Y, p.Z);
                normals[i] = Pal5SceneView.Pal5ToUnreal(n.X, n.Y, n.Z);
            }

            UPal3DebugOverlay.CreateProceduralSection(_mesh, index, positions, section.Triangles, normals,
                uv, Array.Empty<FVector2D>(), false);
            _mesh.SetMaterial(index, _textures.Material(data, _modelPath, section.Material));
            _positions.Add(positions);
        }
        return true;
    }

    public int BoneCount => _model.BoneCount;

    public void SetVisible(bool visible)
    {
        if (_disposed || _visible == visible) return;
        _mesh.SetVisibility(visible);
        _visible = visible;
    }

    public void Update(Pal5ActorState actor, Pal4Animation? clip)
    {
        if (_disposed) return;
        SetVisible(true);
        if (_scale != actor.Scale)
        {
            _scale = actor.Scale;
            // PAL axes (X,Y,Z) become (Z,-X,Y). Scale magnitudes stay positive.
            _mesh.RelativeScale3D = new FVector(_scale.Z, _scale.X, _scale.Y);
        }
        var sourcePosition = actor.Position;
        var facing = actor.Facing;
        _model.Sample(clip, actor.AnimationTime);
        for (int section = 0; section < _model.Sections.Count; section++)
        {
            Pal5ActorSection source = _model.Sections[section];
            FVector[] target = _positions[section];
            for (int i = 0; i < target.Length; i++)
            {
                Vector3 p = source.Positions[i];
                target[i] = Pal5SceneView.Pal5ToUnreal(p.X, p.Y, p.Z);
            }

            UPal3DebugOverlay.UpdateProceduralVertices(_mesh, section, target);
        }

        _owner.SetActorLocation(Pal5SceneView.Pal5ToUnreal(sourcePosition.X, sourcePosition.Y, sourcePosition.Z));
        _owner.SetActorRotation(new FRotator(0, Pal5SceneView.Pal5Yaw(facing.X, facing.Y), 0));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_mesh.IsValid()) _mesh.DestroyComponent(_owner);
    }
}
