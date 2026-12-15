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
    private const int MaxNestedDepth = 2;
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
        public required Pal5EffectComponent Component;
        public required float StartTime;
        public required float EndTime;
        public required Vector3 AccumulatedOffset;
        public List<SectionPart> Parts = new();
        public bool Built;
        public bool Failed;
    }

    private sealed class RuntimeEffect
    {
        public required Pal5ScriptEffect Source;
        public required List<RuntimeEntry> Entries;
        public required float MaxEnd;
        public float Age;
    }

    private readonly AActor _owner;
    private readonly Pal5TextureCache _textures;
    private readonly Pal5GameData _data;
    private readonly Dictionary<int, RuntimeEffect> _runtime = new();
    private readonly HashSet<int> _finished = new();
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
            text.Append($" #{effect.Source.Serial}:id={effect.Source.EffectId} age={effect.Age:0.00} " +
                        $"entries={effect.Entries.Count} visible={visible}");
        }
        return text.ToString();
    }

    public void Tick(Pal5ScriptContext context, float deltaTime)
    {
        var live = new HashSet<int>();
        foreach (Pal5ScriptEffect source in context.ScriptEffects)
        {
            if (!source.Running) continue;
            if (_finished.Contains(source.Serial)) continue;
            live.Add(source.Serial);
            if (!_runtime.TryGetValue(source.Serial, out RuntimeEffect? effect))
            {
                effect = CreateRuntime(context, source);
                _runtime.Add(source.Serial, effect);
            }
            if (effect.Entries.Count == 0) { _finished.Add(source.Serial); continue; }
            effect.Age += deltaTime;
            if (effect.Age >= effect.MaxEnd)
            {
                DisposeRuntime(effect);
                _runtime.Remove(source.Serial);
                _finished.Add(source.Serial);
                continue;
            }
            UpdateEffect(context, effect);
        }

        if (_runtime.Count > live.Count)
        {
            var remove = new List<int>();
            foreach (int serial in _runtime.Keys)
                if (!live.Contains(serial)) remove.Add(serial);
            foreach (int serial in remove)
            {
                DisposeRuntime(_runtime[serial]);
                _runtime.Remove(serial);
            }
        }
        // A removed context effect could later reuse nothing (serials are monotonic);
        // bound the finished set when a new map clears the script effect list.
        if (_finished.Count > 512 && context.ScriptEffects.Count == 0) _finished.Clear();
    }

    private RuntimeEffect CreateRuntime(Pal5ScriptContext context, Pal5ScriptEffect source)
    {
        var entries = new List<RuntimeEntry>();
        var stack = new HashSet<int>();
        AddEffect(context.Data, source.EffectId, 0f, Vector3.Zero, 0, float.PositiveInfinity,
            entries, stack);
        float maxEnd = 0f;
        bool infinite = false;
        foreach (RuntimeEntry entry in entries)
        {
            if (float.IsPositiveInfinity(entry.EndTime)) infinite = true;
            else if (entry.EndTime > maxEnd) maxEnd = entry.EndTime;
        }
        if (entries.Count == 0) maxEnd = 0f;
        else if (infinite) maxEnd = float.PositiveInfinity;
        // Log only effects whose type-3 record exists.
        if (context.Data.EffectTable.Has(source.EffectId))
            UnrealSharp.Log.UnrealLogger.Log("Pal5",
                $"[pal5] effect {source.Serial} id={source.EffectId} npc={source.NpcHandle} entries={entries.Count}");
        return new RuntimeEffect { Source = source, Entries = entries, MaxEnd = maxEnd };
    }

    private void AddEffect(Pal5GameData data, int effectId, float startTime, Vector3 offset,
        int depth, float parentEnd, List<RuntimeEntry> entries, HashSet<int> stack)
    {
        if (depth > MaxNestedDepth || !stack.Add(effectId)) return;
        Pal5EffectDefinition? definition = data.EffectTable.Find(effectId);
        if (definition == null) { stack.Remove(effectId); return; }
        float effectEnd = definition.Duration > 0f
            ? MathF.Min(parentEnd, startTime + definition.Duration) : parentEnd;
        foreach (Pal5EffectComponent component in definition.Components)
        {
            float spawnTime = startTime + (float.IsFinite(component.Delay) ? component.Delay : 0f);
            if (component.Kind == 1)
            {
                float end = component.Life > 0f
                    ? MathF.Min(effectEnd, spawnTime + component.Life) : effectEnd;
                if (end <= spawnTime) continue;
                entries.Add(new RuntimeEntry
                {
                    Component = component,
                    StartTime = spawnTime,
                    EndTime = end,
                    AccumulatedOffset = offset + component.Offset,
                });
            }
            else if (component.Kind == 3)
            {
                AddEffect(data, component.Id, spawnTime, offset + component.Offset,
                    depth + 1, effectEnd, entries, stack);
            }
        }
        stack.Remove(effectId);
    }

    private void UpdateEffect(Pal5ScriptContext context, RuntimeEffect effect)
    {
        Pal5ScriptEffect source = effect.Source;
        Vector3 origin = source.Position;
        bool sourceVisible = source.Visible;
        if (source.NpcHandle != 0)
        {
            if (context.Npcs.TryGetValue(source.NpcHandle, out Pal5NpcState? npc))
            {
                origin = npc.Position;
                sourceVisible &= npc.Visible;
            }
            else sourceVisible = false;
        }

        foreach (RuntimeEntry entry in effect.Entries)
        {
            if (effect.Age < entry.StartTime || effect.Age > entry.EndTime)
            {
                Hide(entry);
                continue;
            }
            if (!entry.Built && !entry.Failed) BuildEntry(entry);
            if (entry.Failed || entry.Parts.Count == 0) continue;
            if (!sourceVisible) { Hide(entry); continue; }

            float localAge = effect.Age - entry.StartTime;
            Pal5EffectComponent component = entry.Component;
            Evaluate(component, localAge, out Vector4 color, out Vector3 scale,
                out Vector3 rotation, out Vector3 position);

            float effectScale = source.Scale > 0f ? source.Scale : 1f;
            float yaw = source.Rotation;
            Vector3 local = entry.AccumulatedOffset + position;
            if (yaw != 0f) local = RotatePalY(local, yaw);
            Vector3 palPosition = origin + local * effectScale;
            FVector uePosition = Pal5SceneView.Pal5ToUnreal(palPosition.X, palPosition.Y, palPosition.Z);

            // Component rotation tuple is around local (Z, X, Y); source yaw
            // (global.CreateSERot) adds to the vertical Y rotation.
            Vector3 rot = rotation;
            rot.Z += yaw;
            FQuat ueRotation = PalRotationToUe(rot);
            Vector3 scaled = scale * effectScale;
            FVector ueScale = new(scaled.Z, scaled.X, scaled.Y);
            var transform = new FTransform(ueRotation, uePosition, ueScale);

            var tint = new FLinearColor(
                Math.Clamp(color.X, 0f, 1f), Math.Clamp(color.Y, 0f, 1f),
                Math.Clamp(color.Z, 0f, 1f), Math.Clamp(color.W, 0f, 1f));
            foreach (SectionPart part in entry.Parts)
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
        uint modelId = unchecked((uint)entry.Component.Id);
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

    private static void Evaluate(Pal5EffectComponent component, float age,
        out Vector4 color, out Vector3 scale, out Vector3 rotation, out Vector3 position)
    {
        color = component.InitialColor;
        scale = component.InitialScale;
        rotation = component.InitialRotation;
        position = component.InitialPosition;
        Pal5EffectKeyframe final = component.FinalKeyframe;

        if (component.Keyframes.Count == 0)
        {
            float duration = final.Time > 0.0001f ? final.Time : 0.0001f;
            float t = age / duration;
            if (!component.ColorStatic) color = Lerp(component.InitialColor, final.Color, t);
            if (!component.ScaleStatic) scale = Vector3.Lerp(component.InitialScale, final.Scale, t);
            if (!component.RotationStatic) rotation = Vector3.Lerp(component.InitialRotation, final.Rotation, t);
            if (!component.PositionStatic) position = Vector3.Lerp(component.InitialPosition, final.Position, t);
        }
        else
        {
            float cycle = final.Time > 0.0001f ? final.Time : 0.0001f;
            float t = age % cycle;
            float previousTime = 0f;
            Vector4 previousColor = component.InitialColor;
            Vector3 previousScale = component.InitialScale;
            Vector3 previousRotation = component.InitialRotation;
            Vector3 previousPosition = component.InitialPosition;
            Vector4 targetColor = final.Color;
            Vector3 targetScale = final.Scale;
            Vector3 targetRotation = final.Rotation;
            Vector3 targetPosition = final.Position;
            float targetTime = final.Time;
            bool found = false;
            for (int i = 0; i < component.Keyframes.Count; i++)
            {
                Pal5EffectKeyframe key = component.Keyframes[i];
                if (t <= key.Time)
                {
                    targetColor = key.Color; targetScale = key.Scale;
                    targetRotation = key.Rotation; targetPosition = key.Position;
                    targetTime = key.Time; found = true; break;
                }
                previousTime = key.Time;
                previousColor = key.Color; previousScale = key.Scale;
                previousRotation = key.Rotation; previousPosition = key.Position;
            }
            if (!found)
            {
                if (component.Keyframes.Count > 0)
                {
                    Pal5EffectKeyframe last = component.Keyframes[^1];
                    previousTime = last.Time;
                    previousColor = last.Color; previousScale = last.Scale;
                    previousRotation = last.Rotation; previousPosition = last.Position;
                }
            }
            float span = targetTime - previousTime;
            float f = span > 0.00001f ? Math.Clamp((t - previousTime) / span, 0f, 1f) : 1f;
            if (!component.ColorStatic) color = Lerp(previousColor, targetColor, f);
            if (!component.ScaleStatic) scale = Vector3.Lerp(previousScale, targetScale, f);
            if (!component.RotationStatic) rotation = Vector3.Lerp(previousRotation, targetRotation, f);
            if (!component.PositionStatic) position = Vector3.Lerp(previousPosition, targetPosition, f);
        }
        color = new Vector4(Math.Clamp(color.X, 0f, 1f), Math.Clamp(color.Y, 0f, 1f),
            Math.Clamp(color.Z, 0f, 1f), Math.Clamp(color.W, 0f, 1f));
    }

    private static Vector4 Lerp(Vector4 a, Vector4 b, float t) => new(
        a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t,
        a.Z + (b.Z - a.Z) * t, a.W + (b.W - a.W) * t);

    private static Vector3 RotatePalY(Vector3 v, float degrees)
    {
        float r = degrees * (MathF.PI / 180f);
        float c = MathF.Cos(r), s = MathF.Sin(r);
        return new Vector3(v.X * c + v.Z * s, v.Y, -v.X * s + v.Z * c);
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
