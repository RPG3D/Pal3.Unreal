namespace ManagedSharpDemo;

using System.Numerics;
using Pal4.Core.Formats;
using Pal5.Core.Formats;
using Pal5.Core.Game;
using UnrealSharp.Core;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeAssets;

/// <summary>
/// Plays script-created SETable type-3 scene effects (npc.CreateSE etc).
/// Each model component becomes a runtime static mesh driven by the original
/// component timing, keyframes, tint, and UV animation. Particle (kind 2) and
/// type-7 sub-effects are intentionally not interpreted here.
/// </summary>
internal sealed class Pal5EffectView : IDisposable
{
    private static readonly FName TintParameter = new("Tint");
    private static readonly FName ScrollParameter = new("Scroll");

    private sealed class SectionPart
    {
        public required UStaticMeshComponent Component;
        public required UMaterialInstanceDynamic Material;
        public bool Visible;
    }

    private sealed class RuntimeEntry
    {
        public required int ModelId;
        public List<SectionPart> Parts = new();
        public bool Built;
        public bool Failed;
    }

    private sealed class RuntimeEffect
    {
        public required Pal5ScriptEffect Source;
        public required List<RuntimeEntry> Entries;
        public required Pal5EffectTimeline Timeline;
    }

    private readonly AActor _owner;
    private readonly Pal5TextureCache _textures;
    private readonly Pal5GameData _data;
    private readonly Dictionary<int, RuntimeEffect> _runtime = new();
    private readonly HashSet<int> _finished = new();
    private readonly HashSet<int> _live = new();
    private readonly List<int> _remove = new();
    private readonly HashSet<uint> _failedModels = new();

    public Pal5EffectView(AActor owner, Pal5TextureCache textures, Pal5GameData data)
    {
        _owner = owner;
        _textures = textures;
        _data = data;
    }

    public int RuntimeCount => _runtime.Count;
    public int BuiltParts { get; private set; }

    public string Describe()
    {
        var text = new System.Text.StringBuilder();
        text.Append($"runtime={_runtime.Count} parts={BuiltParts}");
        foreach (RuntimeEffect effect in _runtime.Values)
        {
            int visible = 0;
            foreach (RuntimeEntry entry in effect.Entries)
                foreach (SectionPart part in entry.Parts) if (part.Visible) visible++;
            text.Append($" #{effect.Source.Serial}:id={effect.Source.EffectId} age={effect.Timeline.Age:0.00} " +
                        $"entries={effect.Entries.Count} visible={visible}");
        }
        return text.ToString();
    }

    public void HideAll()
    {
        foreach (var effect in _runtime.Values)
            foreach (var entry in effect.Entries) Hide(entry);
    }

    public void Tick(Pal5ScriptContext context, float deltaTime)
    {
        _live.Clear();
        foreach (var source in context.ScriptEffects)
        {
            if (!source.Running) continue;
            _live.Add(source.Serial);
            if (_finished.Contains(source.Serial)) continue;
            if (!_runtime.TryGetValue(source.Serial, out var effect))
            {
                effect = Create(source);
                _runtime.Add(source.Serial, effect);
            }
            if (!effect.Timeline.Advance(deltaTime))
            {
                DisposeRuntime(effect);
                _runtime.Remove(source.Serial);
                _finished.Add(source.Serial);
                continue;
            }
            bool visible = Pal5EffectTimeline.ResolveOrigin(source, context.Npcs, out var origin);
            UpdateEffect(effect, origin, visible);
        }
        _remove.Clear();
        foreach (int serial in _runtime.Keys)
            if (!_live.Contains(serial)) _remove.Add(serial);
        foreach (int serial in _remove)
        {
            DisposeRuntime(_runtime[serial]);
            _runtime.Remove(serial);
        }
        _finished.IntersectWith(_live);
    }

    private RuntimeEffect Create(Pal5ScriptEffect source)
    {
        var timeline = new Pal5EffectTimeline(source.EffectId, _data.EffectTable.Find);
        var entries = timeline.Entries.Select(e => new RuntimeEntry { ModelId = e.Component.Id }).ToList();
        return new RuntimeEffect { Source = source, Entries = entries, Timeline = timeline };
    }

    // A separate view owns the reusable combat slots. Never add temporary casts to Lua.
    public void Sample(int slot, int effectId, Vector3 origin, float time, float scale = 1)
    {
        if (_runtime.TryGetValue(slot, out var effect) && effect.Source.EffectId != effectId)
        {
            DisposeRuntime(effect);
            effect = null;
        }
        effect ??= _runtime[slot] = Create(new Pal5ScriptEffect { Serial = slot, EffectId = effectId, Scale = scale });
        effect.Timeline.Seek(time);
        UpdateEffect(effect, origin, true);
    }

    private void UpdateEffect(RuntimeEffect effect, Vector3 origin, bool visible)
    {
        var source = effect.Source;
        for (int i = 0; i < effect.Entries.Count; ++i)
        {
            var entry = effect.Entries[i];
            if (!visible || !effect.Timeline.TrySample(i, origin, source.Rotation, source.Scale, out var pose))
            {
                Hide(entry);
                continue;
            }
            if (!entry.Built && !entry.Failed) BuildEntry(entry);
            if (entry.Failed || entry.Parts.Count == 0) continue;
            var p = pose.Position;
            var transform = new FTransform(PalRotationToUe(pose.Rotation),
                Pal5SceneView.Pal5ToUnreal(p.X, p.Y, p.Z), new FVector(pose.Scale.Z, pose.Scale.X, pose.Scale.Y));
            var tint = new FLinearColor(pose.Tint.X, pose.Tint.Y, pose.Tint.Z, pose.Tint.W);
            foreach (var part in entry.Parts)
            {
                if (!part.Component.IsValid()) continue;
                part.Component.SetWorldTransform(transform, false, out _, true);
                part.Material.SetVectorParameterValue(TintParameter, tint);
                if (!part.Visible)
                {
                    part.Visible = true;
                    part.Component.SetVisibility(true);
                }
            }
        }
    }

    private static void Hide(RuntimeEntry entry)
    {
        foreach (SectionPart part in entry.Parts)
        {
            if (!part.Component.IsValid() || !part.Visible) continue;
            part.Visible = false;
            part.Component.SetVisibility(false);
        }
    }

    private void BuildEntry(RuntimeEntry entry)
    {
        entry.Built = true;
        Pal5GameData data = _data;
        uint modelId = unchecked((uint)entry.ModelId);
        if (_failedModels.Contains(modelId)) { entry.Failed = true; return; }
        byte[]? bytes;
        try { bytes = data.LoadModel(modelId, out _); }
        catch (Exception) { bytes = null; }
        if (bytes == null)
        {
            entry.Failed = true;
            _failedModels.Add(modelId);
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5",
                $"[pal5] effect model {modelId} missing");
            return;
        }
        Pal5ActorModel model;
        try { model = Pal5ActorModel.Read(bytes); }
        catch (Exception error)
        {
            entry.Failed = true;
            _failedModels.Add(modelId);
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5",
                $"[pal5] effect model {modelId} invalid: {error.Message}");
            return;
        }
        string modelPath = data.RoleIndex.Find(modelId)?.NormalizedPath ?? string.Empty;
        Dictionary<string, Vector2>? uvTracks = null;
        Pal5AssetItem? item = data.RoleIndex.Find(modelId);
        if (item != null && item.UvAnimationPath.Length > 0)
        {
            string uvPath = "/Model/" + item.UvAnimationPath;
            if (data.Vfs.Exists(uvPath))
            {
                try { uvTracks = Pal5UvAnimation.Read(data.Vfs.ReadAllBytes(uvPath)); }
                catch (Exception) { uvTracks = null; }
            }
        }

        foreach (Pal5ActorSection section in model.Sections)
        {
            if (section.Positions.Length == 0 || section.Triangles.Length == 0) continue;
            if (section.Material.TextureName.Length == 0 && section.Material.AlphaTextureName.Length == 0)
                continue;
            UMaterialInstanceDynamic? material;
            try { material = _textures.CreateEffectMaterial(data, modelPath, section, additive: true); }
            catch (Exception error)
            {
                UnrealSharp.Log.UnrealLogger.LogWarning("Pal5",
                    $"[pal5] effect material {modelId} failed: {error.Message}");
                continue;
            }
            if (material == null) continue;
            Vector2? scroll = uvTracks != null
                ? Pal5UvAnimation.Speed(bytes, section.Material, uvTracks) : null;
            if (scroll is { } speed && speed != Vector2.Zero)
                material.SetVectorParameterValue(ScrollParameter,
                    new FLinearColor(speed.X, speed.Y, 0f, 0f));

            var positions = new List<FVector>(section.Positions.Length);
            var normals = new List<FVector>(section.Positions.Length);
            var uv = new List<FVector2D>(section.Uv.Length);
            for (int i = 0; i < section.Positions.Length; i++)
            {
                Vector3 p = section.Positions[i];
                positions.Add(Pal5SceneView.Pal5ToUnreal(p.X, p.Y, p.Z));
                Vector3 n = section.Normals.Length > i ? section.Normals[i] : Vector3.UnitY;
                normals.Add(Pal5SceneView.Pal5ToUnreal(n.X, n.Y, n.Z));
            }
            for (int i = 0; i < section.Uv.Length; i++)
                uv.Add(new FVector2D(section.Uv[i].X, section.Uv[i].Y));
            List<FVector4> tangents = Pal5SceneView.BuildTangents(positions, normals, uv, section.Triangles);
            UStaticMesh? mesh;
            try
            {
                mesh = URuntimeStaticMeshLibrary.BuildStaticMesh(
                    positions, section.Triangles, normals, tangents, uv,
                    Array.Empty<FVector2D>(), Array.Empty<FVector2D>(), Array.Empty<FVector2D>(),
                    Array.Empty<FColor>(), new[] { section.Triangles.Length },
                    new UMaterialInterface[] { material });
            }
            catch (Exception error)
            {
                UnrealSharp.Log.UnrealLogger.LogWarning("Pal5",
                    $"[pal5] effect mesh {modelId} failed: {error.Message}");
                continue;
            }
            if (mesh == null) continue;
            UStaticMeshComponent? component;
            try
            {
                component = URuntimeStaticMeshLibrary.AttachStaticMesh(
                    _owner, mesh, new[] { FTransform.Identity }, false);
            }
            catch (Exception) { component = null; }
            if (component == null) continue;
            component.CastShadow = false;
            component.SetVisibility(false);
            entry.Parts.Add(new SectionPart { Component = component, Material = material });
            BuiltParts++;
        }
        if (entry.Parts.Count == 0) { entry.Failed = true; _failedModels.Add(modelId); }
    }

    private static FQuat PalRotationToUe(Vector3 rot)
    {
        // Tuple order from the SETable component: rotate around local Z,
        // then X, then Y (all in PAL5's coordinate system).
        float rz = rot.X * (MathF.PI / 180f);
        float rx = rot.Y * (MathF.PI / 180f);
        float ry = rot.Z * (MathF.PI / 180f);
        float cz = MathF.Cos(rz), sz = MathF.Sin(rz);
        float cx = MathF.Cos(rx), sx = MathF.Sin(rx);
        float cy = MathF.Cos(ry), sy = MathF.Sin(ry);
        // Column-vector matrices Rz * Rx * Ry.
        Matrix4x4 r = Matrix4x4.Identity;
        r.M11 = cz * cy - sz * sx * sy; r.M12 = -sz * cx; r.M13 = cz * sy + sz * sx * cy;
        r.M21 = sz * cy + cz * sx * sy; r.M22 = cz * cx; r.M23 = sz * sy - cz * sx * cy;
        r.M31 = -cx * sy;               r.M32 = sx;      r.M33 = cx * cy;
        // Rows are the images of the local X/Y/Z basis vectors after PAL->UE.
        Vector3 ux = ToUe(r.M11, r.M21, r.M31);
        Vector3 uy = ToUe(r.M12, r.M22, r.M32);
        Vector3 uz = ToUe(r.M13, r.M23, r.M33);
        // Local UE axes are (PAL Z, -PAL X, PAL Y); rows of this row-vector
        // matrix are the UE images of the local X/Y/Z axes.
        Vector3 ex = uz, ey = -ux, ez = uy;
        var ue = new Matrix4x4(
            ex.X, ex.Y, ex.Z, 0f,
            ey.X, ey.Y, ey.Z, 0f,
            ez.X, ez.Y, ez.Z, 0f,
            0f, 0f, 0f, 1f);
        Quaternion q = Quaternion.CreateFromRotationMatrix(ue);
        return new FQuat(q.X, q.Y, q.Z, q.W);
    }

    private static Vector3 ToUe(float x, float y, float z) => new(z, -x, y);

    private void DisposeRuntime(RuntimeEffect effect)
    {
        foreach (RuntimeEntry entry in effect.Entries)
        {
            foreach (SectionPart part in entry.Parts)
            {
                if (part.Component.IsValid()) part.Component.DestroyComponent(_owner);
            }
            entry.Parts.Clear();
        }
    }

    public void Dispose()
    {
        foreach (RuntimeEffect effect in _runtime.Values) DisposeRuntime(effect);
        _runtime.Clear();
        _finished.Clear();
        _failedModels.Clear();
    }
}
