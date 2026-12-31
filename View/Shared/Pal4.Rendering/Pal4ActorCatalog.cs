using Pal4.Core.Archive;
using Pal4.Core.Formats;
using Pal4.Core.Game;

namespace Pal4.Rendering;

/// <summary>Shared PALActor.cpk archive with cached PAL4 actor models, ANMs and textures.</summary>
public class Pal4ActorCatalog : IDisposable
{
    private readonly Pal4CpkArchive _archive;
    private readonly string _weaponArchivePath;
    private readonly Action<string> _warn;
    private readonly Dictionary<string, Pal4GpuActorModel?> _gpuModels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _weaponModels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Pal4WeaponAssets?> _weapons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Actor, string Anim), Pal4Animation?> _animations = new();

    public Pal4ActorCatalog(string actorCpkPath, Action<string> warn)
    {
        _warn = warn;
        _archive = Pal4CpkArchive.Open(actorCpkPath);
        string directory = Path.GetDirectoryName(actorCpkPath) ?? "";
        _weaponArchivePath = Path.Combine(directory, "palweapon.cpk");
    }

    public Pal4GpuActorModel? GetGpuModel(string actorId)
    {
        if (_gpuModels.TryGetValue(actorId, out var cached)) return cached;
        Pal4ActorModel? model = null;
        try
        {
            byte[]? bytes = ReadAsset($"{actorId}/{actorId}.dff");
            if (bytes != null) model = Pal4ActorModel.Read(bytes);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException)
        {
            _warn($"[DotNetPal] PAL4 actor {actorId} model failed: {error.Message}");
        }
        if (model != null) AttachDefaultWeapon(actorId, model);
        return _gpuModels[actorId] = model?.CreatePalette();
    }

    private void AttachDefaultWeapon(string actorId, Pal4ActorModel model)
    {
        IReadOnlyList<Pal4HoldWeapon> slots = Pal4DefaultEquipment.WeaponsFor(actorId);
        if (slots.Count == 0) return;
        if (!File.Exists(_weaponArchivePath))
        {
            _warn($"[DotNetPal] PAL4 actor {actorId} weapon archive missing: {_weaponArchivePath}");
            return;
        }
        try
        {
            string weaponModel = slots[0].Model;
            if (!_weapons.TryGetValue(weaponModel, out Pal4WeaponAssets? assets))
            {
                assets = new Pal4WeaponAssets(_weaponArchivePath, weaponModel);
                _weapons[weaponModel] = assets;
            }
            if (assets == null) return;
            bool linsha = Pal4DefaultEquipment.IsLinsha(actorId);
            int sections = 0;
            foreach (Pal4HoldWeapon slot in slots)
                sections += assets.Weapon.Attach(model, slot.Hook, slot.RightHand, linsha).Count;
            if (sections == 0)
            {
                _warn($"[DotNetPal] PAL4 actor {actorId} has no weapon hook for {weaponModel}");
                return;
            }
            _weaponModels[actorId] = weaponModel;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
            ArgumentException or InvalidOperationException or FileNotFoundException)
        {
            _warn($"[DotNetPal] PAL4 actor {actorId} weapon failed: {error.Message}");
        }
    }

    public Pal4Animation? GetAnimation(string actorId, string animation)
    {
        var key = (actorId, animation);
        if (_animations.TryGetValue(key, out Pal4Animation? cached)) return cached;
        Pal4Animation? clip = null;
        try
        {
            byte[]? bytes = ReadAsset($"{actorId}/{animation}.anm");
            if (bytes != null)
            {
                clip = Pal4Animation.Read(bytes);
                Pal4GpuActorModel? gpu = GetGpuModel(actorId);
                int? bones = gpu?.BoneCount;
                if (bones.HasValue && clip.Tracks.Count != bones.Value)
                {
                    _warn($"[DotNetPal] PAL4 actor {actorId}/{animation} track count {clip.Tracks.Count} != {bones.Value}");
                    clip = null;
                }
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException)
        {
            _warn($"[DotNetPal] PAL4 actor {actorId} animation failed: {error.Message}");
            clip = null;
        }
        _animations[key] = clip;
        return clip;
    }

    public byte[]? ReadTexture(string actorId, string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        byte[]? bytes = ReadAsset($"{actorId}/{name}") ?? ReadAsset($"{actorId}/{name}.dds") ??
                        ReadAsset($"{actorId}/{name}.png");
        if (bytes != null) return bytes;
        if (_weaponModels.TryGetValue(actorId, out string? weaponModel) &&
            _weapons.TryGetValue(weaponModel, out Pal4WeaponAssets? assets))
            return assets?.ReadTexture(name);
        return null;
    }

    private byte[]? ReadAsset(string path)
    {
        Pal4CpkEntry? entry = _archive.FindByPath(path);
        return entry is { IsFile: true, IsDeleted: false } ? _archive.ReadAllBytes(entry) : null;
    }

    public virtual void Dispose()
    {
        _gpuModels.Clear();
        _weaponModels.Clear();
        foreach (Pal4WeaponAssets? assets in _weapons.Values) assets?.Dispose();
        _weapons.Clear();
        _animations.Clear();
        _archive.Dispose();
    }
}
