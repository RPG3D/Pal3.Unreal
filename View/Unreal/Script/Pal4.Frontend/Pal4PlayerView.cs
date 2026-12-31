using Pal4.Rendering;
using Pal4.Core.Formats;
using Pal4.Core.Game;
using UnrealSharp.Core;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeAssets;
using UnrealSharp.RuntimeSkinRenderer;
using UnrealSharp.PalUnreal;

namespace ManagedPalUnreal;

internal sealed class Pal4PlayerView : IDisposable
{
    private readonly AActor _owner;
    private readonly Pal4ActorAssets _assets;
    private readonly string _actorId;
    private readonly string _idleAnimation;
    private readonly Pal4SkinCache _skinCache;
    private readonly bool _ownsSkinCache;
    private readonly Dictionary<string, Pal4DiffuseTexture> _textures = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _badClips = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _weaponTextures = new(StringComparer.OrdinalIgnoreCase);
    private Pal4WeaponAssets? _weapons;
    private readonly List<PoseUpload> _sections = new();
    private readonly List<UMaterialInterface> _materials = new();
    private readonly int _bodySections;
    private URuntimeSkinComponent? _gpuMesh;
    private Pal4SkinCache.Skin? _skin;
    private Pal4SkinCache.Preparation? _preparation;
    private Task? _archiveWork;
    private Task<Pal4Animation?>? _idleWork;
    private Pal4Animation? _initialIdle;
    private bool _initialIdleReady;
    private readonly Pal4AnimationPlayer _player;
    private readonly Func<string, Pal4Animation?> _load;
    private Pal4Playback _rendered;
    private int _gpuClip;
    private int _previousGpuClip;
    private bool _weaponVisible;
    private bool _disposed;

    public string ActorId => _actorId;
    public float? HeadAnchorHeight => _assets.Model.HeadAnchorHeight;
    public bool Ready { get; private set; }
    public bool GpuReady => _skin != null;
    public bool GpuActive { get; private set; }

    public Pal4PlayerView(AActor owner, string actorCpk, string actorId = "101", string idleAnimation = "C01",
        Pal4SkinCache? skinCache = null)
    {
        _owner = owner;
        _actorId = actorId;
        _idleAnimation = idleAnimation;
        _player = new Pal4AnimationPlayer(idleAnimation, ClipDuration);
        _load = LoadClip;
        _assets = new Pal4ActorAssets(actorCpk, actorId);
        _skinCache = skinCache ?? new Pal4SkinCache();
        _ownsSkinCache = skinCache == null;
        try
        {
            Pal4ActorModel model = _assets.Model;
            _bodySections = model.Sections.Count;
            AttachWeapon(actorCpk, model);
            _preparation = _skinCache.BeginPrepare(_assets, actorId, idleAnimation);
            _archiveWork = _preparation?.Work;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public bool TryFinishLoading()
    {
        if (Ready) return true;
        if (_preparation != null)
        {
            if (!_skinCache.TryFinish(_preparation, _actorId, out _skin)) return false;
            _preparation = null;
            _archiveWork = null;
        }
        if (_idleWork != null && !TryLoadInitialIdle()) return false;

        if (_materials.Count == 0)
        {
            if (_skin == null && !TryLoadInitialIdle()) return false;
            foreach (Pal4ActorSection section in _assets.Model.Sections) _materials.Add(CreateMaterial(section));
            if (_skin != null)
            {
                _gpuMesh = _owner.AddComponentByClass<URuntimeSkinComponent>(false, new FTransform());
                _gpuMesh.SetVisibility(false);
                if (!_gpuMesh.BindSkin(_skin.Asset, _materials, _bodySections))
                {
                    _gpuMesh.DestroyComponent(_owner);
                    _gpuMesh = null;
                    _skin = null;
                }
            }
        }

        if (FindGpuClip(_idleAnimation) is { } idle)
        {
            _rendered = new(_idleAnimation, 0);
            ApplyGpuPose(idle, 0);
        }
        else
        {
            if (!TryLoadInitialIdle())
            {
                // A native bind can fail after material creation. Keep the
                // materials referenced by the CPU component while waiting.
                if (_gpuMesh == null && _sections.Count == 0) ApplyCpuPose(default);
                return false;
            }
            _rendered = new(_initialIdle != null ? _idleAnimation : null, 0);
            ApplyCpuPose(new AnimationPose(_initialIdle, 0));
        }

        Ready = true;
        var model = _assets.Model;
        UnrealSharp.Log.UnrealLogger.Log("Pal4",
            $"[pal4] actor {_actorId} uploaded {model.Sections.Count} sections, {model.BoneCount} HAnim bones, skin={(GpuActive ? "gpu" : "cpu")}");
        return true;
    }

    private bool TryLoadInitialIdle()
    {
        if (_initialIdleReady) return true;
        _idleWork ??= Task.Run(() => _assets.ReadAnimation(_idleAnimation));
        _archiveWork = _idleWork;
        if (!_idleWork.IsCompleted) return false;
        try { _initialIdle = _idleWork.GetAwaiter().GetResult(); }
        catch (Exception error) when (error is IOException or InvalidDataException)
        {
            UnrealSharp.Log.UnrealLogger.LogError("Pal4", $"[pal4] actor {_actorId} animation {_idleAnimation}: {error.Message}");
        }
        _idleWork = null;
        _archiveWork = null;
        _initialIdleReady = true;
        return true;
    }

    public bool Tick(float deltaTime, bool walking, bool running, Pal4PlayerAction? action,
        bool screenFadeActive, float sampleInterval = 1f / 30f, bool allowSample = true)
    {
        if (!Ready || !_player.Tick(deltaTime, walking, running, action, screenFadeActive,
            allowSample, out var frame, sampleInterval)) return false;

        bool changed = frame.Name != null && frame.Name != _rendered.Name;
        _rendered = frame;
        RenderPose(false);
        if (changed)
            UnrealSharp.Log.UnrealLogger.Log("Pal4", $"[pal4] actor {_actorId} animation {frame.Name} " +
                $"from={frame.Previous ?? "-"} skin={(GpuActive ? "gpu" : "cpu")}");
        return true;
    }

    // Reapply both sides of the last transition without ticking frozen or distant actors.
    public void ApplySkinningMode()
    {
        if (Ready) RenderPose(true);
    }

    private void RenderPose(bool onlyIfChanged)
    {
        int? current = FindGpuClip(_rendered.Name);
        int? previous = _rendered.Previous == null ? 0 : FindGpuClip(_rendered.Previous);
        if (current is int id && previous is int from)
        {
            if (!onlyIfChanged || !GpuActive) ApplyGpuPose(id, from);
        }
        else if (!onlyIfChanged || GpuActive) ApplyCpuPose(_rendered.Resolve(_load));
    }

    private int? FindGpuClip(string? name) => Pal4SkinCache.Enabled && name != null && _skin != null &&
        _skin.Clips.TryGetValue(name, out var clip) ? clip.Id : null;

    private void ApplyGpuPose(int clip, int previous)
    {
        _gpuClip = clip;
        _previousGpuClip = previous;
        SetGpuPose();
        if (GpuActive) return;
        foreach (var part in _sections) part.Mesh.SetVisibility(false);
        _gpuMesh!.SetVisibility(true);
        GpuActive = true;
    }

    private void ApplyCpuPose(AnimationPose pose)
    {
        _assets.Model.Sample(pose);
        if (_sections.Count == 0)
        {
            CreateCpuMesh();
        }
        else
        {
            for (int i = 0; i < _sections.Count; i++)
            {
                PoseUpload upload = _sections[i];
                upload.CopyPose();
                if (!URuntimeStaticMeshLibrary.UpdateDeformingMesh(upload.Mesh, upload.Positions))
                    throw new InvalidOperationException($"Cannot update PAL4 pose {_actorId}");
            }
        }
        if (GpuActive)
        {
            _gpuMesh!.SetVisibility(false);
            for (int i = 0; i < _sections.Count; i++)
                _sections[i].Mesh.SetVisibility(i < _bodySections || _weaponVisible);
            GpuActive = false;
        }
    }

    /// <summary>Script equipment state controls whether the welded weapon renders.</summary>
    public void SetWeaponDrawn(bool drawn) => SetWeaponVisible(drawn);

    private void SetWeaponVisible(bool visible)
    {
        if (_weaponVisible == visible) return;
        _weaponVisible = visible;
        if (GpuActive)
        {
            SetGpuPose();
            return;
        }
        for (int section = _bodySections; section < _sections.Count; section++)
        {
            _sections[section].Mesh.SetVisibility(visible);
        }
    }

    private void SetGpuPose() =>
        _gpuMesh!.SetBlendedSkinPose(_gpuClip, _rendered.Time, _previousGpuClip,
            _rendered.PreviousTime, _rendered.Weight, _weaponVisible);

    /// <summary>
    /// Held weapons are not part of the actor DFF: the original engine welds an
    /// equipped palweapon clump to hook_RHWeapon / hook_LHWeapon. Until the
    /// inventory is ported, use each role's starting weapon so story scenes
    /// still show them armed; the sections stay hidden outside script actions.
    /// </summary>
    private void AttachWeapon(string actorCpk, Pal4ActorModel model)
    {
        IReadOnlyList<Pal4HoldWeapon> slots = Pal4DefaultEquipment.WeaponsFor(_actorId);
        if (slots.Count == 0) return;

        string? directory = Path.GetDirectoryName(actorCpk);
        if (string.IsNullOrEmpty(directory)) return;
        string archive = Path.Combine(directory, "palweapon.cpk");
        if (!File.Exists(archive))
        {
            UnrealSharp.Log.UnrealLogger.LogError("Pal4", $"[pal4] actor {_actorId} weapon archive missing: {archive}");
            return;
        }

        try
        {
            var assets = new Pal4WeaponAssets(archive, slots[0].Model);
            _weapons = assets;
            bool linsha = Pal4DefaultEquipment.IsLinsha(_actorId);
            var sections = new List<Pal4WeaponSection>();
            foreach (Pal4HoldWeapon slot in slots)
            {
                sections.AddRange(assets.Weapon.Attach(model, slot.Hook, slot.RightHand, linsha));
            }

            if (sections.Count == 0)
            {
                UnrealSharp.Log.UnrealLogger.LogError("Pal4",
                    $"[pal4] actor {_actorId} has no weapon hook for {slots[0].Model}");
                return;
            }

            foreach (Pal4WeaponSection section in sections)
            {
                if (section.Texture.Length > 0) _weaponTextures.Add(section.Texture);
            }

            UnrealSharp.Log.UnrealLogger.Log("Pal4",
                $"[pal4] actor {_actorId} weapon {slots[0].Model} loaded, {sections.Count} sections (hidden outside script actions)");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException)
        {
            UnrealSharp.Log.UnrealLogger.LogError("Pal4",
                $"[pal4] actor {_actorId} weapon {slots[0].Model}: {error.Message}");
            _weapons?.Dispose();
            _weapons = null;
            _weaponTextures.Clear();
        }
    }

    private Pal4Animation? LoadClip(string name)
    {
        if (_initialIdleReady && string.Equals(_idleAnimation, name, StringComparison.OrdinalIgnoreCase))
        {
            return _initialIdle;
        }
        if (_badClips.Contains(name))
        {
            return null;
        }

        try
        {
            if (_assets.GetAnimation(name) is { } clip)
            {
                return clip;
            }
        }
        catch (Exception error) when (error is InvalidDataException or IOException)
        {
            UnrealSharp.Log.UnrealLogger.LogError("Pal4", $"[pal4] actor {_actorId} animation {name}: {error.Message}");
        }

        _badClips.Add(name);
        return null;
    }

    private float? ClipDuration(string name) =>
        Pal4SkinCache.Enabled && _skin != null && _skin.Clips.TryGetValue(name, out var gpu)
            ? gpu.Duration : LoadClip(name)?.Duration;

    private void CreateCpuMesh()
    {
        // Unlit PAL4 surfaces only need new positions after the initial upload.
        try
        {
            for (int i = 0; i < _assets.Model.Sections.Count; i++)
            {
                var section = _assets.Model.Sections[i];
                var upload = new PoseUpload(section);
                upload.CopyPose();
                var uv = section.Uv.Select(v => new FVector2D(Pal4WorldView.FiniteUv(v.X), Pal4WorldView.FiniteUv(v.Y))).ToArray();
                var normals = section.Normals.Select(n => Pal4WorldView.ToUnreal(n.X, n.Y, n.Z)).ToArray();
                upload.Mesh = URuntimeStaticMeshLibrary.AttachDeformingMesh(_owner, upload.Positions,
                    section.Triangles, normals, uv, _materials[i])
                    ?? throw new InvalidDataException($"Cannot create CPU skin {_actorId} section {i}");
                _sections.Add(upload);
                upload.Mesh.CastShadow = false;
                if (i >= _bodySections) upload.Mesh.SetVisibility(_weaponVisible);
            }
        }
        catch
        {
            ClearCpuMesh();
            throw;
        }
    }

    private void ClearCpuMesh()
    {
        foreach (var part in _sections)
            if (part.Mesh.IsValid()) part.Mesh.DestroyComponent(_owner);
        _sections.Clear();
    }

    private UMaterialInterface CreateMaterial(Pal4ActorSection section)
    {
        string name = section.Material.TextureName;
        if (!_textures.TryGetValue(name, out Pal4DiffuseTexture texture))
        {
            byte[] pixels = (_weaponTextures.Contains(name) ? _weapons?.ReadTexture(name) : null) ??
                _assets.ReadTexture(name) ?? throw new InvalidDataException($"Missing PAL4 actor {_actorId} texture {name}");
            texture = Pal4DiffuseTexture.Upload(pixels);
            _textures.Add(name, texture);
        }

        return texture.CreateMaterial();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ClearCpuMesh();
        if (_gpuMesh is { } gpuMesh && gpuMesh.IsValid())
        {
            gpuMesh.DestroyComponent(_owner);
        }

        foreach (Pal4DiffuseTexture texture in _textures.Values)
        {
            UPal3AssetHelper.ReleaseTransientAsset(texture.Texture);
        }

        _gpuMesh = null;
        _skin = null;
        _materials.Clear();
        _textures.Clear();
        if (_ownsSkinCache) _skinCache.Clear();
        if (_archiveWork is { } pending)
        {
            // Loading has exclusive use of the CPK stream. A cancelled scene
            // can drop its view now and release the stream when that work exits.
            _ = pending.ContinueWith(static (task, state) =>
            {
                _ = task.Exception;
                ((Pal4ActorAssets)state!).Dispose();
            }, _assets, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        else _assets.Dispose();
        _archiveWork = null;
        _preparation = null;
        _idleWork = null;
        _weapons?.Dispose();
        _weapons = null;
    }

    private sealed class PoseUpload(Pal4ActorSection section)
    {
        public FVector[] Positions { get; } = new FVector[section.Positions.Length];
        public UMeshComponent Mesh { get; set; } = null!;

        public void CopyPose()
        {
            for (int i = 0; i < Positions.Length; i++)
            {
                var position = section.Positions[i];
                Positions[i] = Pal4WorldView.ToUnreal(position.X, position.Y, position.Z);
            }
        }
    }
}
