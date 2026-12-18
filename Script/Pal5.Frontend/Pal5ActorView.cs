namespace ManagedSharpDemo;

using System.Diagnostics;
using System.Numerics;
using Pal4.Core.Formats;
using Pal5.Core.Formats;
using Pal5.Core.Game;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeAssets;
using UnrealSharp.SharpDemo;
using UnrealSharp.RuntimeSkinRenderer;

// Game thread only. The UE section calls copy positions synchronously, so
// instances can share a single scratch pose without sharing playback state.
// Alternating clips overwrite this one entry, never a growing time-keyed cache.
internal sealed class Pal5ActorMesh
{
    public uint ModelId { get; }
    public string Path { get; }
    public int BoneCount => _model.BoneCount;
    /// <summary>False for props (buildings, plants): their bind pose is final.</summary>
    public bool Skinned => _model.Sections.Any(s => s.IsSkinned);
    public bool TrySocket(int slot, Pal4Animation? clip, float time, out Matrix4x4 pose) =>
        _model.TrySocket(slot, clip, time, out pose);
    public IReadOnlyList<Pal5ActorSection> Sections => _model.Sections;

    private readonly Pal5ActorModel _model;
    public Pal5SkinCache.Job? SkinJob { get; }
    private FVector[][]? _positions;
    private Pal4Animation? _clip;
    private float _time;

    public Pal5ActorMesh(Pal5GameData data, uint modelId, int[] actions, Pal5SkinCache skins)
    {
        ModelId = modelId;
        byte[] bytes = data.LoadModel(modelId, out string path)
            ?? throw new FileNotFoundException($"PAL5 model {modelId} is missing");
        Path = path;
        _model = Pal5ActorModel.Read(bytes); // Already sampled in bind pose.
        SkinJob = skins.Begin(data, _model, modelId, actions);
    }

    public FVector[][] Positions(Pal4Animation? clip, float time, out bool sampled)
    {
        sampled = _positions == null || !ReferenceEquals(clip, _clip) || time != _time;
        _positions ??= Sections.Select(s => new FVector[s.Positions.Length]).ToArray();
        if (sampled)
        {
            if (!ReferenceEquals(clip, _clip) || time != _time) _model.SamplePositions(clip, time);
            CopyPositions(_positions);
            _clip = clip;
            _time = time;
        }
        return _positions;
    }

    private void CopyPositions(FVector[][] positions)
    {
        for (int section = 0; section < positions.Length; section++)
        {
            Vector3[] source = Sections[section].Positions;
            FVector[] target = positions[section];
            for (int i = 0; i < target.Length; i++)
            {
                Vector3 p = source[i];
                target[i] = Pal5SceneView.Pal5ToUnreal(p.X, p.Y, p.Z);
            }
        }
    }
}

internal struct Pal5ActorStats
{
    public int Gpu, Visible, Unchanged, Reused, Vertices, Sections;
    public long SampleTicks, UploadTicks;

    public override readonly string ToString() =>
        $"visible={Visible} gpu={Gpu} cpu={Visible - Gpu} unchanged={Unchanged} reused={Reused} sections={Sections} verts={Vertices} " +
        $"sampleMs={SampleTicks * 1000d / Stopwatch.Frequency:F2} uploadMs={UploadTicks * 1000d / Stopwatch.Frequency:F2}";
}

/// <summary>One character. Unsupported clips use the original CPU mesh on the same actor.</summary>
internal sealed class Pal5ActorView : IDisposable
{
    private readonly AActor _owner;
    private readonly Pal5ActorMesh _model;
    private readonly Pal5TextureCache _textures;
    private readonly Pal5GameData _data;
    private readonly Pal5SkinCache _skins;
    private readonly List<(UMeshComponent Mesh, int Section)> _cpu = new();
    private readonly Dictionary<int, (int Id, List<UStaticMeshComponent> Parts)> _props = new();
    private URuntimeSkinComponent? _gpu;
    private Pal5SkinCache.Skin? _skin;
    private bool _triedBind;
    private bool _gpuActive;
    private int _prepared;
    private bool _disposed;
    private bool _visible = true;
    private Vector3 _scale = Vector3.One;
    private Vector3? _position;
    private Vector2? _facing;
    private Pal4Animation? _uploadedClip;
    private float _uploadedTime;
    private int _loggedAnimation = int.MinValue;
    public uint ModelId => _model.ModelId;

    public Pal5ActorView(AActor owner, Pal5ActorMesh model, Pal5TextureCache textures, Pal5GameData data, Pal5SkinCache skins)
    {
        _owner = owner;
        if (owner.RootComponent == null) owner.AddComponentByClass<USceneComponent>(false, new FTransform());
        _model = model;
        _textures = textures;
        _data = data;
        _skins = skins;
    }

    public bool Ready { get; private set; }

    public bool BuildSections(int textureLimit)
    {
        if (textureLimit != int.MaxValue)
        {
            while (_prepared < _model.Sections.Count)
            {
                var part = _model.Sections[_prepared];
                if (_textures.Count >= textureLimit ||
                    !_textures.Prepare(_data, _model.Path, part.Material.TextureName)) return false;
                if (part.Surface.NormalMap is { } normal &&
                    (_textures.Count >= textureLimit || !_textures.Prepare(_data, _model.Path, normal)))
                    return false;
                _prepared++;
            }
            // Loading can yield. A scripted spawn must appear immediately.
            if (_model.SkinJob?.Work is { IsCompleted: false }) return false;
        }
        TryBind();
        if (_gpu == null) EnsureCpuMesh();
        Ready = true;
        return true;
    }

    private void TryBind()
    {
        // CPU mode must not create the runtime-skin scene proxy: its
        // render-thread setup uploads buffers and dispatches the compute
        // pose shader even when the component stays hidden.
        if (!_skins.Enabled) return;
        if (_triedBind || _model.SkinJob is not { } job || job.Work is { IsCompleted: false }) return;
        _triedBind = true;
        if (_skins.Finish(job, ModelId) is not { } skin) return;
        var materials = new List<UMaterialInterface>();
        foreach (var part in _model.Sections)
        {
            materials.Add(_textures.Material(_data, _model.Path, part));
            if (part.Surface.SoftEdge) materials.Add(_textures.Material(_data, _model.Path, part, edge: true));
        }
        var gpu = _owner.AddComponentByClass<URuntimeSkinComponent>(false, new FTransform());
        gpu.SetVisibility(false);
        gpu.CastShadow = true;
        if (!gpu.BindSkin(skin.Asset, materials, materials.Count))
        {
            gpu.DestroyComponent(_owner);
            _skins.Release(skin);
            return;
        }
        _gpu = gpu;
        _skin = skin;
    }

    private void EnsureCpuMesh()
    {
        if (_cpu.Count != 0) return;
        for (int index = 0; index < _model.Sections.Count; index++)
        {
            Pal5ActorSection section = _model.Sections[index];
            // Another actor may have sampled a different clip since the last
            // loading tick. Each new section must start at the bind pose.
            FVector[] positions = _model.Positions(null, 0, out _)[index];
            var normals = new FVector[section.Positions.Length];
            var uv = new List<FVector2D>(section.Uv.Length);
            for (int i = 0; i < section.Uv.Length; i++) uv.Add(new FVector2D(section.Uv[i].X, section.Uv[i].Y));
            for (int i = 0; i < positions.Length; i++)
            {
                Vector3 n = section.Normals[i];
                normals[i] = Pal5SceneView.Pal5ToUnreal(n.X, n.Y, n.Z);
            }

            for (int pass = 0; pass < (section.Surface.SoftEdge ? 2 : 1); pass++)
            {
                var part = URuntimeStaticMeshLibrary.AttachDeformingMesh(_owner, positions, section.Triangles,
                    normals, uv, _textures.Material(_data, _model.Path, section, edge: pass == 1));
                if (part == null) throw new InvalidDataException($"Invalid deforming mesh {_model.Path} section {index}");
                _cpu.Add((part, index));
            }
        }
    }

    private void SetCpuVisible(bool visible)
    {
        foreach (var part in _cpu) part.Mesh.SetVisibility(visible);
    }

    public void SetVisible(bool visible)
    {
        if (_disposed || _visible == visible) return;
        if (_gpuActive) _gpu!.SetVisibility(visible);
        else SetCpuVisible(visible);
        foreach (var prop in _props.Values)
            foreach (var part in prop.Parts) part.SetVisibility(visible);
        _visible = visible;
    }

    public void Update(Pal5ActorState actor, Func<uint, int, int, Pal4Animation?> loadClip, ref Pal5ActorStats stats)
    {
        if (_disposed) return;
        TryBind();
        stats.Visible++;
        if (_skins.Enabled && _skin != null && _skin.Clips.TryGetValue(actor.Animation, out int clipId))
        {
            stats.Gpu++;
            LogAnimationState(actor.Animation, null, gpu: true);
            _gpu!.SetSkinPose(clipId, actor.AnimationTime, true);
            if (!_gpuActive)
            {
                SetCpuVisible(false);
                _gpu.SetVisibility(true);
                _gpuActive = true;
            }
        }
        else
        {
            EnsureCpuMesh();
            if (_gpuActive)
            {
                _gpu!.SetVisibility(false);
                SetCpuVisible(true);
                _gpuActive = false;
            }
            var clip = actor.Animation >= 0 ? loadClip(ModelId, actor.Animation, _model.BoneCount) : null;
            LogAnimationState(actor.Animation, clip, gpu: false);
            ApplyCpuPose(clip, actor.AnimationTime, ref stats);
        }
        if (_props.Count != 0 || actor is Pal5NpcState { RefItems.Count: > 0 })
            UpdateProps(actor, loadClip);
        SetVisible(true);
        if (_scale != actor.Scale)
        {
            _scale = actor.Scale;
            // PAL axes (X,Y,Z) become (Z,-X,Y). Scale magnitudes stay positive.
            _owner.ActorScale3D = new FVector(_scale.Z, _scale.X, _scale.Y);
        }
        Vector3 p = actor.Position;
        if (_position != p)
        {
            _owner.SetActorLocation(Pal5SceneView.Pal5ToUnreal(p.X, p.Y, p.Z));
            _position = p;
        }
        Vector2 facing = actor.Facing;
        if (_facing != facing)
        {
            _owner.SetActorRotation(new FRotator(0, Pal5SceneView.Pal5Yaw(facing.X, facing.Y)
                - Pal5ActorModel.YawOffsetDegrees(_model.Path), 0));
            _facing = facing;
        }
    }

    private void UpdateProps(Pal5ActorState actor, Func<uint, int, int, Pal4Animation?> loadClip)
    {
        var items = (actor as Pal5NpcState)?.RefItems;
        foreach (var (slot, prop) in _props)
        {
            if (items != null && items.GetValueOrDefault(slot) == prop.Id) continue;
            foreach (var part in prop.Parts) part.DestroyComponent(_owner);
            _props.Remove(slot);
        }
        if (items == null || items.Count == 0) return;
        var clip = loadClip(ModelId, actor.Animation, _model.BoneCount);
        foreach (var (slot, id) in items)
        {
            if (!_model.TrySocket(slot, clip, actor.AnimationTime, out var pose) ||
                !Matrix4x4.Decompose(pose, out var scale, out var rotation, out var origin)) continue;
            if (!_props.TryGetValue(slot, out var prop))
            {
                prop = (id, new());
                _props.Add(slot, prop); // Do not retry a missing asset every frame.
                try { AttachProp((uint)id, prop.Parts); }
                catch (Exception error)
                {
                    foreach (var part in prop.Parts) part.DestroyComponent(_owner);
                    prop.Parts.Clear();
                    UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] prop {id} failed: {error.Message}");
                }
            }
            // PAL -> UE reflects the basis, so the quaternion's axial vector
            // has the opposite sign to an ordinary position vector.
            var local = new FTransform(new FQuat(-rotation.Z, rotation.X, -rotation.Y, rotation.W),
                Pal5SceneView.Pal5ToUnreal(origin.X, origin.Y, origin.Z), new FVector(scale.Z, scale.X, scale.Y));
            foreach (var part in prop.Parts) part.SetRelativeTransform(local, false, out _, true);
        }
    }

    private void AttachProp(uint id, List<UStaticMeshComponent> parts)
    {
        var bytes = _data.LoadModel(id, out string path) ?? throw new FileNotFoundException(path);
        var prop = Pal5ActorModel.Read(bytes, asProp: true);
        static FVector Convert(Vector3 p) => Pal5SceneView.Pal5ToUnreal(p.X, p.Y, p.Z);
        foreach (var section in prop.Sections)
        {
            var positions = section.Positions.Select(Convert).ToList();
            var normals = section.Normals.Select(Convert).ToList();
            var uv = section.Uv.Select(p => new FVector2D(p.X, p.Y)).ToList();
            var tangents = Pal5SceneView.BuildTangents(positions, normals, uv, section.Triangles);
            var mesh = URuntimeStaticMeshLibrary.BuildStaticMesh(
                positions, section.Triangles, normals, tangents, uv,
                Array.Empty<FVector2D>(), Array.Empty<FVector2D>(), Array.Empty<FVector2D>(), Array.Empty<FColor>(),
                new[] { section.Triangles.Length }, new[] { _textures.Material(_data, path, section) });
            if (mesh == null) throw new InvalidDataException(path);
            parts.Add(URuntimeStaticMeshLibrary.AttachStaticMesh(_owner, mesh, new[] { FTransform.Identity }, true)
                ?? throw new InvalidDataException(path));
        }
        UnrealSharp.Log.UnrealLogger.Log("Pal5", $"[pal5] attached {path} to model {ModelId}");
    }

    // A missing clip leaves the CPU mesh at the bind pose (a visible T-pose).
    // Log the transition once; the full timeline is opt-in because a crowded
    // cutscene changes these ids every few seconds.
    public static bool LogAnimations;

    private void LogAnimationState(int animation, Pal4Animation? clip, bool gpu)
    {
        if (animation == _loggedAnimation) return;
        _loggedAnimation = animation;
        if (clip == null && !gpu && _model.Skinned)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5",
                $"[pal5] model {ModelId} animation {animation} has no clip (bind pose)");
        }
        if (!LogAnimations) return;
        string state = gpu ? "gpu" : clip == null ? "bind" : $"clip={clip.Duration:0.00}s";
        UnrealSharp.Log.UnrealLogger.Log("Pal5", $"[pal5] anim model={ModelId} id={animation} {state}");
    }

    private void ApplyCpuPose(Pal4Animation? clip, float animationTime, ref Pal5ActorStats stats)
    {
        // Movement and visibility are independent of local vertex animation.
        // AnimationDone may be true during a loop, so compare actual samples.
        float time = clip == null ? 0f : animationTime;
        if (ReferenceEquals(clip, _uploadedClip) && time == _uploadedTime)
        {
            stats.Unchanged++;
            return;
        }

        long start = Stopwatch.GetTimestamp();
        FVector[][] positions = _model.Positions(clip, time, out bool sampled);
        long upload = Stopwatch.GetTimestamp();
        stats.SampleTicks += upload - start;
        if (!sampled) stats.Reused++;
        foreach (var (mesh, section) in _cpu)
        {
            if (!URuntimeStaticMeshLibrary.UpdateDeformingMesh(mesh, positions[section]))
                throw new InvalidDataException($"Cannot update {_model.Path} section {section}");
            stats.Vertices += positions[section].Length;
        }
        stats.Sections += _cpu.Count;
        stats.UploadTicks += Stopwatch.GetTimestamp() - upload;
        _uploadedClip = clip;
        _uploadedTime = time;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_gpu != null && _gpu.IsValid()) _gpu.DestroyComponent(_owner);
        foreach (var part in _cpu) if (part.Mesh.IsValid()) part.Mesh.DestroyComponent(_owner);
        _cpu.Clear();
        foreach (var prop in _props.Values)
            foreach (var part in prop.Parts) if (part.IsValid()) part.DestroyComponent(_owner);
        _props.Clear();
    }
}
