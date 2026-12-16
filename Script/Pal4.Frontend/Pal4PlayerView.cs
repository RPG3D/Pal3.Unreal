using Pal4.Core.Formats;
using Pal4.Core.Game;
using UnrealSharp.Core;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeAssets;
using UnrealSharp.RuntimeSkinRenderer;
using UnrealSharp.SharpDemo;

namespace ManagedSharpDemo;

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
    private int _gpuClip;
    private float _gpuTime;
    private Pal4PlayerAction? _action;
    private float _actionTime;
    private float _locomotionTime;
    private float _sinceSample;
    private string? _locomotion;
    private string? _sampledClip;
    private string? _renderedClip;
    private float _renderedTime;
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
            _renderedClip = _idleAnimation;
            ApplyGpuPose(idle, 0);
        }
        else
        {
            if (!TryLoadInitialIdle())
            {
                // A native bind can fail after material creation. Keep the
                // materials referenced by the CPU component while waiting.
                if (_gpuMesh == null && _sections.Count == 0) ApplyCpuPose(null, 0);
                return false;
            }
            _renderedClip = _initialIdle != null ? _idleAnimation : null;
            ApplyCpuPose(_initialIdle, 0);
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
        if (!Ready) return false;
        // A fade delays stationary cutscene actions, but scripted movement
        // still advances underneath it and needs a matching walk/run pose.
        float animationDelta = screenFadeActive && !walking && !running ? 0f : deltaTime;
        if (!ReferenceEquals(_action, action))
        {
            _action = action;
            _actionTime = 0;
            _sampledClip = null;
        }
        else
        {
            _actionTime += animationDelta;
        }

        string locomotion = running ? "C03" : walking ? "C02" : _idleAnimation;
        if (_locomotion != locomotion)
        {
            _locomotion = locomotion;
            _locomotionTime = 0;
        }
        else
        {
            _locomotionTime += animationDelta;
        }

        string clipName = locomotion;
        float clipTime = _locomotionTime;
        bool holdFinal = false;
        PlaybackClip? clip = null;
        PlaybackClip? actionClip = action is { } requestedAction ? FindClip(requestedAction.Animation) : null;
        if (action is { } requested && actionClip is { Duration: > 0 } actionClipValue &&
            (requested.RepeatCount <= 0 || _actionTime < actionClipValue.Duration * requested.RepeatCount))
        {
            clip = actionClipValue;
            clipName = requested.Animation;
            clipTime = _actionTime;
            holdFinal = requested.RepeatCount < 0;
        }

        clip ??= FindClip(locomotion);
        // Some actors, including the prologue boar, only have a walk clip.
        if (clip == null && running && FindClip("C02") is { } walkClip)
        {
            clipName = "C02";
            clip = walkClip;
        }
        if (clip == null && clipName != _idleAnimation)
        {
            clipName = _idleAnimation;
            clip = FindClip(_idleAnimation);
        }

        _sinceSample += animationDelta;
        if (_sampledClip == clipName && _sinceSample < MathF.Max(0.001f, sampleInterval))
        {
            return false;
        }

        // The entities view caps how many characters may apply a pose in one
        // frame. Time keeps advancing here, so the next allowed frame samples
        // the current phase instead of replaying skipped frames.
        if (!allowSample)
        {
            return false;
        }

        if (_sampledClip != clipName && clip != null)
        {
            UnrealSharp.Log.UnrealLogger.Log("Pal4", $"[pal4] actor {_actorId} animation {clipName}");
        }

        _sampledClip = clipName;
        _sinceSample = 0;
        float time = clip is { Duration: > 0 } active
            ? holdFinal ? Math.Min(clipTime, active.Duration) : clipTime % active.Duration : 0;
        _renderedClip = clip != null ? clipName : null;
        _renderedTime = time;
        if (clip is { GpuId: >= 0 } gpu)
        {
            ApplyGpuPose(gpu.GpuId, time);
        }
        else
        {
            ApplyCpuPose(clip?.Animation, time);
        }
        return true;
    }

    // Re-render the last sampled pose without changing any animation clocks.
    // This also switches frozen, distant, or hidden actors during an A/B run.
    public void ApplySkinningMode()
    {
        if (!Ready) return;
        int? gpu = FindGpuClip(_renderedClip);
        if (gpu.HasValue == GpuActive) return;
        if (gpu is int id) ApplyGpuPose(id, _renderedTime);
        else ApplyCpuPose(_renderedClip != null ? LoadClip(_renderedClip) : null, _renderedTime);
    }

    private int? FindGpuClip(string? name) => Pal4SkinCache.Enabled && name != null && _skin != null &&
        _skin.Clips.TryGetValue(name, out var clip) ? clip.Id : null;

    private void ApplyGpuPose(int clip, float time)
    {
        SetGpuPose(clip, time);
        if (GpuActive) return;
        foreach (var part in _sections) part.Mesh.SetVisibility(false);
        _gpuMesh!.SetVisibility(true);
        GpuActive = true;
    }

    private void ApplyCpuPose(Pal4Animation? clip, float time)
    {
        _assets.Model.Sample(clip, time);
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
        if (_gpuMesh != null) _gpuMesh.SetSkinPose(_gpuClip, _gpuTime, visible);
        if (GpuActive) return;
        for (int section = _bodySections; section < _sections.Count; section++)
        {
            _sections[section].Mesh.SetVisibility(visible);
        }
    }

    private void SetGpuPose(int clip, float time)
    {
        _gpuClip = clip;
        _gpuTime = time;
        _gpuMesh!.SetSkinPose(clip, time, _weaponVisible);
    }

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

    private PlaybackClip? FindClip(string name)
    {
        if (Pal4SkinCache.Enabled && _skin != null && _skin.Clips.TryGetValue(name, out var gpu))
        {
            return new PlaybackClip(gpu.Duration, gpu.Id, null);
        }
        return LoadClip(name) is { } clip ? new PlaybackClip(clip.Duration, -1, clip) : null;
    }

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

    private readonly record struct PlaybackClip(float Duration, int GpuId, Pal4Animation? Animation);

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
