using Pal4.Core.Formats;
using Pal4.Core.Game;
using UnrealSharp.Core;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.ProceduralMeshComponent;
using UnrealSharp.SharpDemo;

namespace ManagedSharpDemo;

internal sealed class Pal4PlayerView : IDisposable
{
    private readonly AActor _owner;
    private readonly Pal4ActorAssets _assets;
    private readonly string _actorId;
    private readonly string _idleAnimation;
    private readonly Dictionary<string, Pal4DiffuseTexture> _textures = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _badClips = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _weaponTextures = new(StringComparer.OrdinalIgnoreCase);
    private Pal4WeaponAssets? _weapons;
    private readonly List<PoseUpload> _sections = new();
    private readonly List<int> _weaponSections = new();
    private UProceduralMeshComponent? _mesh;
    private Pal4PlayerAction? _action;
    private float _actionTime;
    private float _locomotionTime;
    private float _sinceSample;
    private string? _locomotion;
    private string? _sampledClip;
    private bool _weaponVisible = true;

    public string ActorId => _actorId;

    public Pal4PlayerView(AActor owner, string actorCpk, string actorId = "101", string idleAnimation = "C01")
    {
        _owner = owner;
        _actorId = actorId;
        _idleAnimation = idleAnimation;
        _assets = new Pal4ActorAssets(actorCpk, actorId);
        try
        {
            _mesh = owner.AddComponentByClass<UProceduralMeshComponent>(false, new FTransform());
            _mesh.CastShadow = false; // Character diffuse/tint is evaluated by the unlit PAL4 material.
            Pal4ActorModel model = _assets.Model;
            int bodySections = model.Sections.Count;
            AttachWeapon(actorCpk, model);
            for (int i = bodySections; i < model.Sections.Count; i++) _weaponSections.Add(i);
            model.Sample(LoadClip(_idleAnimation), 0);
            for (int i = 0; i < model.Sections.Count; i++)
            {
                CreateSection(i, model.Sections[i]);
            }

            // Script actions decide when a weapon is drawn; normal walking/idle
            // keeps the welded weapon sections hidden.
            SetWeaponVisible(false);

            UnrealSharp.Log.UnrealLogger.Log("Pal4",
                $"[pal4] actor {_actorId} uploaded {model.Sections.Count} sections, {model.BoneCount} HAnim bones");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public bool Tick(float deltaTime, bool walking, bool running, Pal4PlayerAction? action,
        float sampleInterval = 1f / 30f, bool allowSample = true)
    {
        if (!ReferenceEquals(_action, action))
        {
            _action = action;
            _actionTime = 0;
            _sampledClip = null;
        }
        else
        {
            _actionTime += deltaTime;
        }

        string locomotion = running ? "C03" : walking ? "C02" : _idleAnimation;
        if (_locomotion != locomotion)
        {
            _locomotion = locomotion;
            _locomotionTime = 0;
        }
        else
        {
            _locomotionTime += deltaTime;
        }

        string clipName = locomotion;
        float clipTime = _locomotionTime;
        bool holdFinal = false;
        Pal4Animation? clip = null;
        Pal4Animation? actionClip = action is { } requestedAction
            ? LoadClip(requestedAction.Animation)
            : null;
        if (action is { } requested && actionClip is { Duration: > 0 } actionClipValue &&
            (requested.RepeatCount <= 0 || _actionTime < actionClipValue.Duration * requested.RepeatCount))
        {
            clip = actionClipValue;
            clipName = requested.Animation;
            clipTime = _actionTime;
            holdFinal = requested.RepeatCount < 0;
        }

        clip ??= LoadClip(locomotion);
        if (clip == null && clipName != _idleAnimation)
        {
            clipName = _idleAnimation;
            clip = LoadClip(_idleAnimation);
        }

        _sinceSample += deltaTime;
        if (_sampledClip == clipName && _sinceSample < MathF.Max(0.001f, sampleInterval))
        {
            return false;
        }

        // The entities view caps how many characters may upload a pose in one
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
        _assets.Model.Sample(clip, clip is { Duration: > 0 }
            ? holdFinal ? Math.Min(clipTime, clip.Duration) : clipTime % clip.Duration
            : 0);

        for (int i = 0; i < _sections.Count; i++)
        {
            PoseUpload upload = _sections[i];
            upload.CopyPose();
            _mesh!.UpdateMeshSection(i, upload.Positions, upload.Normals, Array.Empty<FVector2D>(),
                Array.Empty<FVector2D>(), Array.Empty<FVector2D>(), Array.Empty<FVector2D>(),
                Array.Empty<FLinearColor>(), Array.Empty<FProcMeshTangent>());
        }

        return true;
    }

    /// <summary>Script equipment state controls whether the welded weapon renders.</summary>
    public void SetWeaponDrawn(bool drawn) => SetWeaponVisible(drawn);

    private void SetWeaponVisible(bool visible)
    {
        if (_weaponVisible == visible) return;
        _weaponVisible = visible;
        if (_mesh == null) return;
        foreach (int section in _weaponSections)
        {
            _mesh.SetMeshSectionVisible(section, visible);
        }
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

    private void CreateSection(int index, Pal4ActorSection section)
    {
        var upload = new PoseUpload(section);
        upload.CopyPose();
        _sections.Add(upload);
        var uv = new List<FVector2D>(section.Uv.Length);
        foreach (var value in section.Uv)
        {
            uv.Add(new FVector2D(value.X, value.Y));
        }

        UPal3DebugOverlay.CreateProceduralSection(_mesh!, index, upload.Positions, section.Triangles, upload.Normals,
            uv, Array.Empty<FVector2D>(), false);

        string name = section.Material.TextureName;
        if (!_textures.TryGetValue(name, out Pal4DiffuseTexture texture))
        {
            byte[] pixels = (_weaponTextures.Contains(name) ? _weapons?.ReadTexture(name) : null) ??
                _assets.ReadTexture(name) ?? throw new InvalidDataException($"Missing PAL4 actor {_actorId} texture {name}");
            texture = Pal4DiffuseTexture.Upload(pixels);
            _textures.Add(name, texture);
        }

        UMaterialInterface material = texture.CreateMaterial();
        _mesh!.SetMaterial(index, material);
    }

    public void Dispose()
    {
        if (_mesh is { } mesh && mesh.IsValid())
        {
            mesh.DestroyComponent(_owner);
        }

        foreach (Pal4DiffuseTexture texture in _textures.Values)
        {
            UPal3AssetHelper.ReleaseTransientAsset(texture.Texture);
        }

        _mesh = null;
        _textures.Clear();
        _assets.Dispose();
        _weapons?.Dispose();
        _weapons = null;
    }

    private sealed class PoseUpload(Pal4ActorSection section)
    {
        public FVector[] Positions { get; } = new FVector[section.Positions.Length];
        public FVector[] Normals { get; } = new FVector[section.Normals.Length];

        public void CopyPose()
        {
            for (int i = 0; i < Positions.Length; i++)
            {
                var position = section.Positions[i];
                var normal = section.Normals[i];
                Positions[i] = Pal4WorldView.ToUnreal(position.X, position.Y, position.Z);
                Normals[i] = Pal4WorldView.ToUnreal(normal.X, normal.Y, normal.Z);
            }
        }
    }
}
