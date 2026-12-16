using System.Numerics;
using Pal4.Core.Formats;
using Pal4.Core.Game;
using UnrealSharp;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeAssets;
using UnrealSharp.SharpDemo;

namespace ManagedSharpDemo;

internal sealed class Pal4SceneEntitiesView(string dataRoot) : IDisposable
{
    private readonly Pal4ObjectAssets _objects = new(dataRoot);
    private readonly string _actorArchive = Path.Combine(dataRoot, "PALActor.cpk");
    private readonly List<PropView> _props = new();
    // Keep one actor per named GOB for scripts, visibility and moving platforms.
    // Equal transforms share render data; the actor owns the translation.
    private readonly Dictionary<(string Folder, string Model, Vector3 Rotation, float Scale), UStaticMesh> _propMeshes = new();
    private int _propErrors;
    private readonly List<CharacterView> _npcs = new();
    private readonly Dictionary<(string Folder, string Name), UMaterialInterface> _propMaterials = new();
    private readonly List<UTexture2D> _propTextures = new();
    private readonly Queue<GobPlacement> _stagingProps = new();
    private readonly Queue<NpcPlacement> _stagingNpcs = new();
    private readonly Queue<Pal4PartyMember> _stagingParty = new();
    private readonly Dictionary<int, CharacterView> _party = new();
    private readonly Pal4SkinCache _npcSkins = new();
    private readonly Pal4SkinCache _partySkins = new();
    private readonly Queue<Pal4PlayerView> _skinningChanges = new();
    private (CharacterView View, int? PartySlot)? _loadingCharacter;
    private (CharacterView View, int Slot)? _pendingPartyGarb;
    private readonly Dictionary<int, string> _failedPartyGarb = new();
    private Pal4ScenePopulation? _population;
    private bool _building;
    private int _visibilityRevision = -1;
    private int _samplesThisFrame;

    // Dense streets can put dozens of CPU-skinned NPCs on screen at once.
    // Keep a hard ceiling per frame; skipped models still advance their clip
    // time and resample on a later frame.
    private const int MaxCharacterSamplesPerFrame = 10;
    private const float NearAnimationDistance = 900f;
    private const float MidAnimationDistance = 1800f;

    public int PropCount => _props.Count;

    public string CheckMeshes()
    {
        int invalid = _props.Count(p => !p.Actor.IsValid() || (p.StaticMesh is { } mesh
            ? !Pal4WorldView.ValidMesh(mesh)
            : p.Components.Count == 0 || p.Components.Any(c => !c.Mesh.IsValid())));
        return $"gobs={_props.Count} sharedAssets={_propMeshes.Count} animated={_props.Count(p => p.Animated != null)} " +
               $"badGobs={invalid} errors={_propErrors} propsValid={!_building && invalid == 0 && _propErrors == 0}";
    }

    public int NpcCount => _npcs.Count;
    public bool CompanionVisible => _party.Values.Any(view => view.Visible);
    public int CharacterCount => _npcs.Count + _party.Count;
    public int GpuReadyCharacters => _npcs.Count(view => view.Model.GpuReady) + _party.Values.Count(view => view.Model.GpuReady);
    public int GpuActiveCharacters => _npcs.Count(view => view.Model.GpuActive) + _party.Values.Count(view => view.Model.GpuActive);
    public int PendingSkinningChanges => _skinningChanges.Count;

    public void QueueSkinningChanges()
    {
        _skinningChanges.Clear();
        foreach (CharacterView view in _npcs.Concat(_party.Values))
        {
            if (view.Model.GpuReady) _skinningChanges.Enqueue(view.Model);
        }
    }

    public void StepSkinningChanges()
    {
        // CPU components are created lazily. Distribute that setup without
        // using up the animation sample budget or advancing a pose clock.
        for (int i = 0; i < 4 && _skinningChanges.TryDequeue(out var view); i++)
        {
            view.ApplySkinningMode();
        }
    }

    public object PartySnapshot(Pal4GameSession game) => Pal4PartyMembers.All.Where(m => m.Slot != 0)
        .Select(member =>
        {
            bool hasPose = game.TryGetPlayerPose(member.Slot, out Pal4CharacterPose pose);
            _party.TryGetValue(member.Slot, out CharacterView? view);
            return new
            {
                slot = member.Slot, name = member.Name, model = game.PlayerModel(member.Slot),
                loaded = view != null, hasPose, requestedVisible = hasPose && pose.Visible,
                renderedVisible = view?.Visible == true,
                position = new[] { pose.Position.X, pose.Position.Y, pose.Position.Z },
                actor = view?.Actor.Name.ToString(),
            };
        }).ToArray();

    /// <summary>Total GOB/NPC models queued for the current block.</summary>
    public int BuildTotal { get; private set; }

    /// <summary>Models already loaded by <see cref="StepScene"/>.</summary>
    public int BuildDone { get; private set; }

    /// <summary>Current GOB/NPC/party item, used by the loading screen.</summary>
    public string CurrentTask { get; private set; } = string.Empty;

    public bool BuildActive => _building;

    /// <summary>Model-local head anchor used by dialogue hints.</summary>
    public float? GetNpcHeadAnchorHeight(string name)
    {
        foreach (CharacterView npc in _npcs)
        {
            if (!string.Equals(npc.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            return npc.Actor.IsValid() ? npc.Model.HeadAnchorHeight : null;
        }

        return null;
    }

    public bool TryGetPropHintPosition(string name, out FVector position)
    {
        foreach (PropView prop in _props)
        {
            if (!prop.Visible || !string.Equals(prop.Definition.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            prop.Actor.GetActorBounds(false, out FVector origin, out FVector extent, false);
            position = new FVector(origin.X, origin.Y, origin.Z + extent.Z + 16);
            return true;
        }

        position = default;
        return false;
    }

    public void Tick(Pal4GameSession game, float deltaTime, float cameraYaw, bool leaderMoving, bool leaderRunning)
    {
        // Only the driver's loading phase may create models. A script can
        // change Population during Tick; never turn that into an unbounded
        // synchronous load (or render the previous block against new poses).
        if (_building || !ReferenceEquals(_population, game.Population)) return;
        UpdatePartyGarb(game);

        // Static GOB visibility only changes when a script flips an override;
        // do not walk every prop every frame (village scenes have dozens).
        if (_visibilityRevision != game.VisibilityRevision)
        {
            _visibilityRevision = game.VisibilityRevision;
            foreach (PropView prop in _props)
            {
                bool visible = game.TryGetObjectVisible(prop.Definition.Name, out bool overrideVisible)
                    ? overrideVisible
                    : prop.Definition.InitiallyVisible;
                if (prop.Visible != visible)
                {
                    prop.Visible = visible;
                    prop.Actor.ActorHiddenInGame = !visible;
                    UnrealSharp.Log.UnrealLogger.Log("Pal4", $"[pal4] GOB {prop.Definition.Name} visible={visible}");
                }
            }
        }

        // Animated GOB actions (entrance arrows, flags) loop independently of
        // the character budget; their tiny meshes are re-baked per frame.
        foreach (PropView prop in _props)
        {
            if (prop.Visible && game.TryGetFloatingPlatformPose(prop.Definition.Name, out Pal4FloatingPlatformPose pose) &&
                (prop.LastPlatformPose == null || prop.LastPlatformPose.Value != pose))
            {
                prop.Actor.SetActorLocation(Pal4WorldView.ToUnreal(pose.Position.X, pose.Position.Y, pose.Position.Z));
                // The authored rotation is already baked into the vertices.
                prop.Actor.SetActorRotation(new FRotator(0,
                    Pal4WorldView.ToUnrealYaw(pose.Rotation.Y - prop.Definition.Rotation.Y), 0));
                prop.LastPlatformPose = pose;
            }
            if (prop.Animated is not { } animated || !prop.Visible)
            {
                continue;
            }

            prop.Time += deltaTime;
            animated.Sample(prop.Time);
            ApplyAnimatedTransforms(prop);
        }

        // Only animate NPCs that can matter. Dense streets carry dozens of
        // villagers; ticking every skeleton every frame is the driver's hot
        // spot. Near characters run at 30 Hz, mid-range at 15 Hz, and idle
        // characters beyond the mid ring are frozen. Moving/action actors keep
        // a low rate while on screen so distant cutscene shots still animate.
        Vector3 player = game.PlayerPosition;
        Pal4CameraPose? scriptCamera = game.ScriptCameraPose;
        _samplesThisFrame = 0;
        foreach (CharacterView npc in _npcs)
        {
            if (!game.TryGetNpcPose(npc.Name, out Pal4CharacterPose pose)) continue;
            float dx = pose.Position.X - player.X;
            float dz = pose.Position.Z - player.Z;
            float distanceSquared = dx * dx + dz * dz;
            bool near = distanceSquared <= NearAnimationDistance * NearAnimationDistance;
            bool mid = distanceSquared <= MidAnimationDistance * MidAnimationDistance;
            bool important = pose.Moving || pose.Action != null;
            // The free-follow LOD uses the player as its origin, but a script
            // camera can frame a memory scene far away from the player. The
            // father-memory idle actor (MN004/J01) is visible in camera 002
            // yet was frozen because it sat outside the player's view cone;
            // animate characters near the active script camera as well.
            // Distance is measured from the camera, not the player, and keeps
            // the existing near/mid buckets so a crowded town cutscene cannot
            // turn every visible NPC into a 30 Hz full-budget skin upload.
            bool cameraNear = false;
            bool cameraMid = false;
            if (scriptCamera is { } camera &&
                IsFramedByScriptCamera(camera, pose.Position))
            {
                // Use the nearest of the camera eye and its look-at target:
                // a wide/telephoto cutscene can frame an actor close to the
                // target while the eye itself is far away.
                float cameraDistanceSquared = MathF.Min(
                    Vector3.DistanceSquared(camera.Eye, pose.Position),
                    Vector3.DistanceSquared(camera.Target, pose.Position));
                cameraNear = cameraDistanceSquared <= NearAnimationDistance * NearAnimationDistance;
                cameraMid = cameraDistanceSquared <= MidAnimationDistance * MidAnimationDistance;
            }
            bool inView = near || IsInView(player, pose, cameraYaw);
            // Script actions are authoritative: sample them even when the
            // cheap view cone rejects the actor. The camera can frame an actor
            // outside the LOD cone during a cutscene; skipping the sample left
            // the father-memory J01 at its stale idle pose until a later cut,
            // when the action clock had already passed the end.
            bool animate = pose.Visible &&
                (pose.Action != null || cameraNear || cameraMid ||
                 (inView && (near || important || mid)));
            float sampleInterval = cameraNear || near ? 1f / 30f
                : cameraMid || mid ? 1f / 15f : 1f / 8f;
            // Script actions are correctness-critical: never let the shared
            // per-frame sample budget starve them behind idle NPCs. Camera-near
            // actors are the cutscene focus and get the same exemption; camera
            // mid/far actors stay in the shared budget.
            bool allowSample = pose.Action != null || cameraNear ||
                _samplesThisFrame < MaxCharacterSamplesPerFrame;
            if (UpdateCharacter(game, npc, pose, deltaTime, animate, sampleInterval, allowSample))
            {
                _samplesThisFrame++;
            }
        }

        foreach (var pair in _party)
        {
            if (game.TryGetPlayerPose(pair.Key, out Pal4CharacterPose pose))
            {
                if (pair.Key == game.LeaderSlot)
                    pose = pose with { Moving = leaderMoving, Running = leaderRunning };
                UpdateCharacter(game, pair.Value, pose, deltaTime, animate: true,
                    sampleInterval: 1f / 30f, allowSample: true);
            }
            else if (pair.Value.Visible)
            {
                // Loading a snapshot can remove an old slot's state entirely.
                // Cached models must not retain the previous scene's visibility.
                pair.Value.Visible = false;
                pair.Value.Actor.ActorHiddenInGame = true;
            }
        }
    }

    /// <summary>
    /// Generous horizontal view test from the player. The camera sits behind
    /// the player, so the player position is a good origin; the cone only
    /// rejects characters clearly behind the current view.
    /// </summary>
    private static bool IsInView(Vector3 player, Pal4CharacterPose pose, float cameraYaw)
    {
        float dx = pose.Position.X - player.X;
        float dz = pose.Position.Z - player.Z;
        float distanceSquared = dx * dx + dz * dz;
        if (distanceSquared <= 300f * 300f) return true;

        // PAL4 (x,z) maps to Unreal (z,-x); yaw 0 looks along +X.
        float yaw = cameraYaw * (MathF.PI / 180f);
        float forwardX = MathF.Cos(yaw);
        float forwardY = MathF.Sin(yaw);
        float unrealX = pose.Position.Z - player.Z;
        float unrealY = -(pose.Position.X - player.X);
        float dot = unrealX * forwardX + unrealY * forwardY;
        return dot >= -0.2f * MathF.Sqrt(distanceSquared);
    }

    /// <summary>
    /// Whether a character lies in front of the active script camera. This is
    /// deliberately a loose cone: cutscenes may use wide shots, and an actor
    /// just outside the frame edge should not snap back to its frozen pose.
    /// </summary>
    private static bool IsFramedByScriptCamera(Pal4CameraPose camera, Vector3 position)
    {
        Vector3 toActor = position - camera.Eye;
        Vector3 forward = camera.Target - camera.Eye;
        float distance = toActor.Length();
        if (distance > 5000f) return false;
        if (distance < 1f) return true;
        if (forward.LengthSquared() < 1f) return true;
        float dot = Vector3.Dot(Vector3.Normalize(toActor), Vector3.Normalize(forward));
        return dot >= -0.1f;
    }

    /// <summary>Queues every GOB/NPC model of the new block for staged loading.</summary>
    public void BeginScene(Pal4GameSession game)
    {
        ClearScene();
        QueueSkinningChanges();
        _population = game.Population;
        foreach (GobPlacement placement in _population.Objects)
        {
            if (placement.HasMesh) _stagingProps.Enqueue(placement);
        }

        foreach (NpcPlacement placement in _population.Npcs)
        {
            _stagingNpcs.Enqueue(placement);
        }

        // The three party models are bounded, session-owned resources. Prepare
        // them through the existing per-frame loading phase, before a cutscene
        // first shows a slot, instead of loading it synchronously in Tick.
        foreach (Pal4PartyMember member in Pal4PartyMembers.All)
            if (member.Slot != 0 && !_party.ContainsKey(member.Slot))
                _stagingParty.Enqueue(member with { Model = game.PlayerModel(member.Slot) });

        BuildTotal = _stagingProps.Count + _stagingNpcs.Count + _stagingParty.Count;
        BuildDone = 0;
        _visibilityRevision = -1;
        _building = BuildTotal > 0;
        UnrealSharp.Log.UnrealLogger.Log("Pal4",
            $"[pal4] scene entities {game.Scene}/{game.Block}: staged {_stagingProps.Count} GOB, {_stagingNpcs.Count} NPC");
        if (!_building) LogSceneSummary();
    }

    /// <summary>Loads at most <paramref name="maxModels"/> queued GOB/NPC models.</summary>
    public int StepScene(int maxModels)
    {
        if (!_building) return 0;
        int loaded = 0;
        while (_building && loaded < maxModels)
        {
            // A broken GOB/NPC asset must not abort the whole staged load or
            // throw out of the driver tick; log it and keep stepping.
            try
            {
                if (_loadingCharacter == null)
                {
                    if (_stagingProps.TryDequeue(out GobPlacement? prop))
                    {
                        CurrentTask = $"物件 {prop.Name}";
                        LoadProp(prop);
                    }
                    else if (_stagingNpcs.TryDequeue(out NpcPlacement? placement))
                    {
                        CurrentTask = $"角色 {placement.Name} · 模型 {placement.Model}";
                        if (LoadCharacter(placement.Name, placement.Model, placement.IdleAnimation, _npcSkins) is { } view)
                            _loadingCharacter = (view, null);
                    }
                    else if (_stagingParty.TryDequeue(out Pal4PartyMember? member))
                    {
                        CurrentTask = $"队友 {member.Name} · 模型 {member.Model}";
                        if (LoadCharacter($"player slot {member.Slot}", member.Model, "C01", _partySkins) is { } view)
                            _loadingCharacter = (view, member.Slot);
                    }
                    else
                    {
                        _building = false;
                        break;
                    }
                }
                if (_loadingCharacter is { } pending)
                {
                    if (!pending.View.Model.TryFinishLoading()) break;
                    if (pending.PartySlot is int slot) _party.Add(slot, pending.View);
                    else _npcs.Add(pending.View);
                    _loadingCharacter = null;
                }
            }
            catch (Exception error)
            {
                _loadingCharacter?.View.Dispose();
                _loadingCharacter = null;
                UnrealSharp.Log.UnrealLogger.LogError("Pal4",
                    $"[pal4] scene entity load failed: {error}");
            }

            BuildDone++;
            loaded++;
        }

        if (!_building) LogSceneSummary();
        return loaded;
    }

    private void LogSceneSummary()
    {
        UnrealSharp.Log.UnrealLogger.Log("Pal4",
            $"[pal4] scene entities loaded: {_props.Count} GOB meshes, {_npcs.Count} NPC meshes");
    }

    private void LoadProp(GobPlacement definition)
    {
        AActor? actor = null;
        try
        {
            if (_objects.ReadAnimatedModel(definition) is { } animated)
            {
                LoadAnimatedProp(definition, animated);
                return;
            }

            actor = SpawnActor();
            actor.ActorHiddenInGame = true;
            var key = (definition.Folder, definition.Model, definition.Rotation, definition.Scale);
            if (!_propMeshes.TryGetValue(key, out var asset))
            {
                var sections = _objects.ReadModel(definition);
                if (sections == null || sections.Count == 0)
                    throw new InvalidDataException($"DFF {definition.Folder}{definition.Model} unavailable");
                var batch = new MeshBatch();
                var local = LocalMatrix(definition);
                foreach (var section in sections)
                    Pal4WorldView.AddSection(batch, section, GetPropMaterial(definition, section.Material.Diffuse), localTransform: local);
                asset = batch.Build();
            }
            var mesh = Pal4WorldView.Attach(actor, asset);
            _propMeshes[key] = asset;

            Vector3 position = definition.Position;
            actor.SetActorLocation(Pal4WorldView.ToUnreal(position.X, position.Y, position.Z));
            _props.Add(new PropView(definition, actor) { StaticMesh = mesh });
            UnrealSharp.Log.UnrealLogger.Log("Pal4", $"[pal4] GOB {definition.Name} model {definition.Model}");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException)
        {
            _propErrors++;
            if (actor is { } failed && failed.IsValid())
            {
                failed.DestroyActor();
            }

            UnrealSharp.Log.UnrealLogger.LogError("Pal4", $"[pal4] cannot show GOB {definition.Name}: {error.Message}");
        }
    }

    private static Matrix4x4 LocalMatrix(GobPlacement definition)
    {
        Vector3 rotation = definition.Rotation * (MathF.PI / 180f);
        return Matrix4x4.CreateScale(definition.Scale)
            * Matrix4x4.CreateRotationX(rotation.X)
            * Matrix4x4.CreateRotationY(rotation.Y)
            * Matrix4x4.CreateRotationZ(rotation.Z);
    }

    // Animated atomics retain their original PAL-space basis. Fixed topology
    // and UVs stay resident; the dynamic path updates positions only.
    private void LoadAnimatedProp(GobPlacement definition, Pal4AnimatedProp animated)
    {
        AActor? actor = null;
        try
        {
            actor = SpawnActor();
            actor.ActorHiddenInGame = true;
            var local = LocalMatrix(definition);
            Vector3 position = definition.Position;

            // The first component added to an actor becomes its root, and a
            // root's relative transform doubles as the actor transform. Give
            // the animated meshes an empty root so their per-atomic transforms
            // stay relative to the GOB placement.
            actor.AddComponentByClass<USceneComponent>(false, new FTransform());

            var view = new PropView(definition, actor, local, animated);
            foreach (Pal4AnimatedProp.Section section in animated.Sections)
            {
                var source = section.Mesh;
                var positions = new FVector[source.Vertices.Count];
                var normals = new FVector[positions.Length];
                var uv = new FVector2D[positions.Length];
                var world = animated.FrameWorld(section.Frame) * local;
                for (int i = 0; i < positions.Length; i++)
                {
                    var v = source.Vertices[i];
                    positions[i] = TransformPoint(v, world);
                    var n = Vector3.TransformNormal(new Vector3(v.Normal.X, v.Normal.Y, v.Normal.Z), world);
                    if (n.LengthSquared() > 0) n = Vector3.Normalize(n);
                    normals[i] = Pal4WorldView.ToUnreal(n.X, n.Y, n.Z);
                    uv[i] = new FVector2D(Pal4WorldView.FiniteUv(v.Uv0.X), Pal4WorldView.FiniteUv(v.Uv0.Y));
                }
                var mesh = URuntimeStaticMeshLibrary.AttachDeformingMesh(actor, positions,
                    Pal4WorldView.Triangles(source, world), normals, uv, GetPropMaterial(definition, source.Material.Diffuse))
                    ?? throw new InvalidDataException($"Cannot attach animated GOB {definition.Name}");
                mesh.CastShadow = false;
                view.Components.Add((mesh, positions));
            }

            // SpawnActor starts at the origin; move the actor once the root and
            // the attached meshes exist.
            actor.SetActorLocation(Pal4WorldView.ToUnreal(position.X, position.Y, position.Z));
            _props.Add(view);
            UnrealSharp.Log.UnrealLogger.Log("Pal4",
                $"[pal4] GOB {definition.Name} animated {definition.Model} sections={view.Components.Count} duration={animated.Duration:0.00}s");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException)
        {
            _propErrors++;
            if (actor is { } failed && failed.IsValid())
            {
                failed.DestroyActor();
            }

            UnrealSharp.Log.UnrealLogger.LogError("Pal4",
                $"[pal4] cannot show animated GOB {definition.Name}: {error.Message}");
        }
    }

    private static void ApplyAnimatedTransforms(PropView view)
    {
        if (view.Animated is not { } animated)
        {
            return;
        }

        for (int i = 0; i < view.Components.Count; i++)
        {
            Pal4AnimatedProp.Section section = animated.Sections[i];
            Matrix4x4 world = animated.FrameWorld(section.Frame) * view.Local;
            var (mesh, positions) = view.Components[i];
            for (int v = 0; v < positions.Length; v++) positions[v] = TransformPoint(section.Mesh.Vertices[v], world);
            if (!URuntimeStaticMeshLibrary.UpdateDeformingMesh(mesh, positions))
                throw new InvalidOperationException($"Cannot update animated GOB {view.Definition.Name}");
        }
    }

    private static FVector TransformPoint(BspDrawVertex v, Matrix4x4 world)
    {
        var p = Vector3.Transform(new Vector3(v.Position.X, v.Position.Y, v.Position.Z), world);
        return Pal4WorldView.ToUnreal(p.X, p.Y, p.Z);
    }

    private UMaterialInterface GetPropMaterial(GobPlacement definition, string name)
    {
        var key = (definition.Folder, name);
        if (!_propMaterials.TryGetValue(key, out UMaterialInterface? material))
        {
            if (name.Length == 0)
                return _propMaterials[key] = Pal4SurfaceMaterial.Create(false, null);
            byte[]? bytes = _objects.ReadTexture(definition, name);
            if (bytes == null)
            {
                throw new InvalidDataException($"Missing PAL4 GOB texture '{name}'");
            }

            Pal4DiffuseTexture texture = Pal4DiffuseTexture.Upload(bytes);
            _propTextures.Add(texture.Texture);
            material = texture.CreateMaterial(blendAlpha: true);
            _propMaterials.Add(key, material);
        }

        return material;
    }

    private CharacterView? LoadCharacter(string name, string model, string idle, Pal4SkinCache skins)
    {
        AActor actor = SpawnActor();
        actor.ActorHiddenInGame = true;
        try
        {
            var view = new Pal4PlayerView(actor, _actorArchive, model, idle, skins);
            UnrealSharp.Log.UnrealLogger.Log("Pal4", $"[pal4] character {name} model {model}");
            return new CharacterView(name, actor, view);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException)
        {
            if (actor.IsValid())
            {
                actor.DestroyActor();
            }

            UnrealSharp.Log.UnrealLogger.LogError("Pal4", $"[pal4] cannot show character {name}: {error.Message}");
            return null;
        }
    }

    private void UpdatePartyGarb(Pal4GameSession game)
    {
        if (_pendingPartyGarb is { } pending && pending.View.Model.ActorId != game.PlayerModel(pending.Slot))
        {
            string abandonedModel = pending.View.Model.ActorId;
            pending.View.Dispose();
            _pendingPartyGarb = null;
            if (!_party.Values.Any(view => view.Model.ActorId == abandonedModel)) _partySkins.ReleaseActor(abandonedModel);
        }
        try
        {
            if (_pendingPartyGarb == null)
            {
                foreach ((int slot, CharacterView view) in _party)
                {
                    string wanted = game.PlayerModel(slot);
                    if (view.Model.ActorId == wanted || _failedPartyGarb.GetValueOrDefault(slot) == wanted) continue;
                    // The old view retains its own asset until the replacement
                    // is ready. Free its cache reservation before preparing
                    // the new outfit, otherwise a full cache can force the
                    // replacement onto CPU skinning permanently.
                    if (!_party.Any(other => other.Key != slot && other.Value.Model.ActorId == view.Model.ActorId))
                        _partySkins.ReleaseActor(view.Model.ActorId);
                    CharacterView? replacement = LoadCharacter($"player slot {slot}", wanted, "C01", _partySkins);
                    if (replacement == null) _failedPartyGarb[slot] = wanted;
                    else _pendingPartyGarb = (replacement, slot);
                    break;
                }
            }
            if (_pendingPartyGarb is not { } next || !next.View.Model.TryFinishLoading()) return;
            if (_party.Remove(next.Slot, out CharacterView? old))
            {
                string oldModel = old.Model.ActorId;
                old.Dispose();
                // Party models are unique per slot. The NPC cache is separate,
                // so no remaining party view can reference this outfit.
                if (!_party.Values.Any(view => view.Model.ActorId == oldModel)) _partySkins.ReleaseActor(oldModel);
            }
            _party[next.Slot] = next.View;
            _failedPartyGarb.Remove(next.Slot);
            _pendingPartyGarb = null;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException)
        {
            if (_pendingPartyGarb is { } failed)
            {
                _failedPartyGarb[failed.Slot] = failed.View.Model.ActorId;
                string failedModel = failed.View.Model.ActorId;
                failed.View.Dispose();
                if (!_party.Values.Any(view => view.Model.ActorId == failedModel)) _partySkins.ReleaseActor(failedModel);
            }
            _pendingPartyGarb = null;
            UnrealSharp.Log.UnrealLogger.LogError("Pal4", $"[pal4] party garb unavailable: {error.Message}");
        }
    }

    private static AActor SpawnActor() => UObject.SpawnActor(
        actorType: new TSubclassOf<AActor>(typeof(AActor)),
        spawnTransform: default,
        spawnMethod: ESpawnActorCollisionHandlingMethod.AlwaysSpawn)
        ?? throw new InvalidOperationException("Cannot spawn PAL4 scene actor");

    private static bool UpdateCharacter(Pal4GameSession game, CharacterView view,
        Pal4CharacterPose pose, float deltaTime,
        bool animate, float sampleInterval = 1f / 30f, bool allowSample = true)
    {
        if (view.Visible != pose.Visible)
        {
            view.Visible = pose.Visible;
            view.Actor.ActorHiddenInGame = !pose.Visible;
            UnrealSharp.Log.UnrealLogger.Log("Pal4", $"[pal4] character {view.Name} visible={pose.Visible}");
        }

        if (!pose.Visible)
        {
            return false;
        }

        // Idle villagers keep the same transform for long stretches; avoid
        // two marshalled actor calls per NPC per frame when nothing moved.
        Vector3 position = pose.Position;
        if (!view.HasTransform ||
            Vector3.DistanceSquared(view.LastPosition, position) > 0.0001f ||
            MathF.Abs(pose.Angle - view.LastAngle) > 0.01f)
        {
            view.Actor.SetActorLocation(Pal4WorldView.ToUnreal(position.X, position.Y, position.Z));
            view.Actor.SetActorRotation(new FRotator(0, Pal4WorldView.ToUnrealYaw(pose.Angle), 0));
            view.LastPosition = position;
            view.LastAngle = pose.Angle;
            view.HasTransform = true;
        }

        view.Model.SetWeaponDrawn(game.IsWeaponEquippedForModel(view.Model.ActorId));
        // Script actions must keep their clock even while the actor is outside
        // the animation LOD. Otherwise a cutscene action set before a camera
        // cut starts from time zero only when it becomes visible, and can miss
        // the dialogue it belongs to (the father-memory J01 practice).
        bool clock = animate || pose.Action != null;
        if (!clock) return false;
        return view.Model.Tick(deltaTime, pose.Moving, pose.Running,
            pose.Moving ? null : pose.Action, game.ScreenFadeActive, sampleInterval, allowSample && animate);
    }

    private void ClearScene()
    {
        _skinningChanges.Clear();
        _loadingCharacter?.View.Dispose();
        _loadingCharacter = null;
        if (_pendingPartyGarb is { } pending)
        {
            string abandonedModel = pending.View.Model.ActorId;
            pending.View.Dispose();
            if (!_party.Values.Any(view => view.Model.ActorId == abandonedModel)) _partySkins.ReleaseActor(abandonedModel);
        }
        _pendingPartyGarb = null;
        _failedPartyGarb.Clear();
        foreach (CharacterView player in _party.Values)
        {
            player.Visible = false;
            if (player.Actor.IsValid()) player.Actor.ActorHiddenInGame = true;
        }
        foreach (PropView prop in _props)
        {
            if (prop.Actor.IsValid())
            {
                prop.Actor.DestroyActor();
            }
        }

        foreach (CharacterView npc in _npcs)
        {
            npc.Dispose();
        }

        foreach (UTexture2D texture in _propTextures)
        {
            UPal3AssetHelper.ReleaseTransientAsset(texture);
        }

        if (_props.Count != 0 || _npcs.Count != 0)
        {
            UPal3AssetHelper.RequestTransientAssetCollection();
        }

        _props.Clear();
        _propMeshes.Clear();
        _propErrors = 0;
        _npcs.Clear();
        _npcSkins.Clear();
        _propMaterials.Clear();
        _propTextures.Clear();
        _stagingProps.Clear();
        _stagingNpcs.Clear();
        _stagingParty.Clear();
        _population = null;
        _building = false;
        BuildTotal = 0;
        BuildDone = 0;
        CurrentTask = string.Empty;
    }

    public void Dispose()
    {
        ClearScene();
        foreach (CharacterView player in _party.Values) player.Dispose();
        _party.Clear();
        _partySkins.Clear();
        _objects.Dispose();
    }

    private sealed record PropView(GobPlacement Definition, AActor Actor,
        Matrix4x4 Local = default, Pal4AnimatedProp? Animated = null)
    {
        public bool Visible { get; set; }
        public UStaticMeshComponent? StaticMesh { get; init; }
        public List<(UMeshComponent Mesh, FVector[] Positions)> Components { get; } = new();
        public float Time { get; set; }
        public Pal4FloatingPlatformPose? LastPlatformPose { get; set; }
    }

    private sealed record CharacterView(string Name, AActor Actor, Pal4PlayerView Model) : IDisposable
    {
        public bool Visible { get; set; }
        public Vector3 LastPosition;
        public float LastAngle = float.NaN;
        public bool HasTransform;

        public void Dispose()
        {
            Model.Dispose();
            if (Actor.IsValid())
            {
                Actor.DestroyActor();
            }
        }
    }
}
