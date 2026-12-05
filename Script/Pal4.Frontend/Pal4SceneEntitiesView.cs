using System.Numerics;
using Pal4.Core.Formats;
using Pal4.Core.Game;
using UnrealSharp;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.ProceduralMeshComponent;
using UnrealSharp.SharpDemo;

namespace ManagedSharpDemo;

internal sealed class Pal4SceneEntitiesView(string dataRoot) : IDisposable
{
    private readonly Pal4ObjectAssets _objects = new(dataRoot);
    private readonly string _actorArchive = Path.Combine(dataRoot, "PALActor.cpk");
    private readonly List<PropView> _props = new();
    private readonly List<CharacterView> _npcs = new();
    private readonly Dictionary<(string Folder, string Name), UMaterialInterface> _propMaterials = new();
    private readonly List<UTexture2D> _propTextures = new();
    private readonly Queue<GobPlacement> _stagingProps = new();
    private readonly Queue<NpcPlacement> _stagingNpcs = new();
    private readonly Queue<Pal4PartyMember> _stagingParty = new();
    private readonly Dictionary<int, CharacterView> _party = new();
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
    public int NpcCount => _npcs.Count;
    public bool CompanionVisible => _party.Values.Any(view => view.Visible);

    public object PartySnapshot(Pal4GameSession game) => Pal4PartyMembers.All.Where(m => m.Slot != 0)
        .Select(member =>
        {
            bool hasPose = game.TryGetPlayerPose(member.Slot, out Pal4CharacterPose pose);
            _party.TryGetValue(member.Slot, out CharacterView? view);
            return new
            {
                slot = member.Slot, name = member.Name, model = member.Model,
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

    public void Tick(Pal4GameSession game, float deltaTime, float cameraYaw)
    {
        // Only the driver's loading phase may create models. A script can
        // change Population during Tick; never turn that into an unbounded
        // synchronous load (or render the previous block against new poses).
        if (_building || !ReferenceEquals(_population, game.Population)) return;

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
        // the character budget; they only move component transforms.
        foreach (PropView prop in _props)
        {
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
            bool inView = near || IsInView(player, pose, cameraYaw);
            bool animate = pose.Visible && inView && (near || important || mid);
            float sampleInterval = near ? 1f / 30f : mid ? 1f / 15f : 1f / 8f;
            bool allowSample = _samplesThisFrame < MaxCharacterSamplesPerFrame;
            if (UpdateCharacter(npc, pose, deltaTime, animate, sampleInterval, allowSample))
            {
                _samplesThisFrame++;
            }
        }

        foreach (var pair in _party)
        {
            if (game.TryGetPlayerPose(pair.Key, out Pal4CharacterPose pose))
            {
                UpdateCharacter(pair.Value, pose, deltaTime, animate: true,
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

    /// <summary>Queues every GOB/NPC model of the new block for staged loading.</summary>
    public void BeginScene(Pal4GameSession game)
    {
        ClearScene();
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
            if (member.Slot != 0 && !_party.ContainsKey(member.Slot)) _stagingParty.Enqueue(member);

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
                if (_stagingProps.Count > 0)
                {
                    GobPlacement prop = _stagingProps.Dequeue();
                    CurrentTask = $"物件 {prop.Name}";
                    LoadProp(prop);
                }
                else if (_stagingNpcs.Count > 0)
                {
                    NpcPlacement placement = _stagingNpcs.Dequeue();
                    CurrentTask = $"角色 {placement.Name} · 模型 {placement.Model}";
                    if (LoadCharacter(placement.Name, placement.Model, placement.IdleAnimation) is { } view)
                    {
                        _npcs.Add(view);
                    }
                }
                else if (_stagingParty.Count > 0)
                {
                    Pal4PartyMember member = _stagingParty.Dequeue();
                    CurrentTask = $"队友 {member.Name} · 模型 {member.Model}";
                    if (LoadCharacter($"player slot {member.Slot}", member.Model, "C01") is { } view)
                        _party.Add(member.Slot, view);
                }
                else
                {
                    _building = false;
                    break;
                }
            }
            catch (Exception error)
            {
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

            IReadOnlyList<BspDrawSection>? sections = _objects.ReadModel(definition);
            if (sections == null || sections.Count == 0)
            {
                throw new InvalidDataException($"DFF {definition.Folder}{definition.Model} unavailable");
            }

            actor = SpawnActor();
            actor.ActorHiddenInGame = true;
            UProceduralMeshComponent mesh = actor.AddComponentByClass<UProceduralMeshComponent>(false, new FTransform());
            mesh.CastShadow = false; // PAL4 props use the unlit imported-material path.
            float radians = MathF.PI / 180f;
            Vector3 rotation = definition.Rotation * radians;
            Matrix4x4 local = Matrix4x4.CreateScale(definition.Scale)
                * Matrix4x4.CreateRotationX(rotation.X)
                * Matrix4x4.CreateRotationY(rotation.Y)
                * Matrix4x4.CreateRotationZ(rotation.Z);
            for (int i = 0; i < sections.Count; i++)
            {
                BspDrawSection section = sections[i];
                Pal4WorldView.UploadSection(mesh, section, i, localTransform: local);
                if (GetPropMaterial(definition, section.Material.Diffuse) is { } material)
                {
                    mesh.SetMaterial(i, material);
                }
            }

            Vector3 position = definition.Position;
            actor.SetActorLocation(Pal4WorldView.ToUnreal(position.X, position.Y, position.Z));
            _props.Add(new PropView(definition, actor));
            UnrealSharp.Log.UnrealLogger.Log("Pal4", $"[pal4] GOB {definition.Name} model {definition.Model}");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException)
        {
            if (actor is { } failed && failed.IsValid())
            {
                failed.DestroyActor();
            }

            UnrealSharp.Log.UnrealLogger.LogError("Pal4", $"[pal4] cannot show GOB {definition.Name}: {error.Message}");
        }
    }

    /// <summary>
    /// Animated props (entrance arrows and similar GOB actions) keep one
    /// procedural-mesh component per atomic. Vertices stay in atomic-local
    /// space and the animation only moves component transforms, so a looping
    /// action costs no vertex uploads.
    /// </summary>
    private void LoadAnimatedProp(GobPlacement definition, Pal4AnimatedProp animated)
    {
        AActor? actor = null;
        try
        {
            actor = SpawnActor();
            actor.ActorHiddenInGame = true;
            float radians = MathF.PI / 180f;
            Vector3 rotation = definition.Rotation * radians;
            Matrix4x4 local = Matrix4x4.CreateScale(definition.Scale)
                * Matrix4x4.CreateRotationX(rotation.X)
                * Matrix4x4.CreateRotationY(rotation.Y)
                * Matrix4x4.CreateRotationZ(rotation.Z);
            Vector3 position = definition.Position;

            // The first component added to an actor becomes its root, and a
            // root's relative transform doubles as the actor transform. Give
            // the animated meshes an empty root so their per-atomic transforms
            // stay relative to the GOB placement.
            actor.AddComponentByClass<USceneComponent>(false, new FTransform());

            var view = new PropView(definition, actor, local, animated);
            foreach (Pal4AnimatedProp.Section section in animated.Sections)
            {
                UProceduralMeshComponent mesh = actor.AddComponentByClass<UProceduralMeshComponent>(false, new FTransform());
                mesh.CastShadow = false;
                Pal4WorldView.UploadSection(mesh, section.Mesh, 0);
                if (GetPropMaterial(definition, section.Mesh.Material.Diffuse) is { } material)
                {
                    mesh.SetMaterial(0, material);
                }

                view.Components.Add(mesh);
                view.SectionFrames.Add(section.Frame);
            }

            // SpawnActor starts at the origin; move the actor once the root and
            // the attached meshes exist.
            actor.SetActorLocation(Pal4WorldView.ToUnreal(position.X, position.Y, position.Z));

            ApplyAnimatedTransforms(view);
            _props.Add(view);
            UnrealSharp.Log.UnrealLogger.Log("Pal4",
                $"[pal4] GOB {definition.Name} animated {definition.Model} sections={view.Components.Count} duration={animated.Duration:0.00}s");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException)
        {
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
            Matrix4x4 world = view.Local * animated.FrameWorld(view.SectionFrames[i]);
            view.Components[i].SetRelativeTransform(ToUnrealTransform(world), false, out _, false);
        }
    }

    // PAL4 (x,y,z) maps to UE (z,-x,y). A matrix authored in PAL space becomes
    // C⁻¹ * M * C in UE space; the component transform then applies it after
    // the vertex upload's per-vertex axis conversion.
    private static readonly Matrix4x4 PalToUe = new(
        0, 0, 1, 0,
        -1, 0, 0, 0,
        0, 1, 0, 0,
        0, 0, 0, 1);

    private static FTransform ToUnrealTransform(Matrix4x4 pal)
    {
        Matrix4x4 ue = Matrix4x4.Transpose(PalToUe) * pal * PalToUe;
        var x = new Vector3(ue.M11, ue.M12, ue.M13);
        var y = new Vector3(ue.M21, ue.M22, ue.M23);
        var z = new Vector3(ue.M31, ue.M32, ue.M33);
        float sx = x.Length();
        float sy = y.Length();
        float sz = z.Length();
        if (sx < 1e-6f || sy < 1e-6f || sz < 1e-6f)
        {
            return FTransform.Identity;
        }

        var rotation = new Matrix4x4(
            x.X / sx, x.Y / sx, x.Z / sx, 0,
            y.X / sy, y.Y / sy, y.Z / sy, 0,
            z.X / sz, z.Y / sz, z.Z / sz, 0,
            0, 0, 0, 1);
        Quaternion quaternion = Quaternion.CreateFromRotationMatrix(rotation);
        return new FTransform(
            new FQuat(quaternion.X, quaternion.Y, quaternion.Z, quaternion.W),
            new FVector(ue.M41, ue.M42, ue.M43),
            new FVector(sx, sy, sz));
    }

    private UMaterialInterface? GetPropMaterial(GobPlacement definition, string name)
    {
        if (name.Length == 0)
        {
            return null;
        }

        var key = (definition.Folder, name);
        if (!_propMaterials.TryGetValue(key, out UMaterialInterface? material))
        {
            byte[]? bytes = _objects.ReadTexture(definition, name);
            if (bytes == null)
            {
                throw new InvalidDataException($"Missing PAL4 GOB texture '{name}'");
            }

            Pal4DiffuseTexture texture = Pal4DiffuseTexture.Upload(bytes);
            _propTextures.Add(texture.Texture);
            material = texture.CreateMaterial();
            _propMaterials.Add(key, material);
        }

        return material;
    }

    private CharacterView? LoadCharacter(string name, string model, string idle)
    {
        AActor actor = SpawnActor();
        actor.ActorHiddenInGame = true;
        try
        {
            var view = new Pal4PlayerView(actor, _actorArchive, model, idle);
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

    private static AActor SpawnActor() => UObject.SpawnActor(
        actorType: new TSubclassOf<AActor>(typeof(AActor)),
        spawnTransform: default,
        spawnMethod: ESpawnActorCollisionHandlingMethod.AlwaysSpawn)
        ?? throw new InvalidOperationException("Cannot spawn PAL4 scene actor");

    private static bool UpdateCharacter(CharacterView view, Pal4CharacterPose pose, float deltaTime,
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

        return animate && view.Model.Tick(deltaTime, pose.Moving, pose.Running,
            pose.Moving ? null : pose.Action, sampleInterval, allowSample);
    }

    private void ClearScene()
    {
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
        _npcs.Clear();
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
        _objects.Dispose();
    }

    private sealed record PropView(GobPlacement Definition, AActor Actor,
        Matrix4x4 Local = default, Pal4AnimatedProp? Animated = null)
    {
        public bool Visible { get; set; }
        public List<UProceduralMeshComponent> Components { get; } = new();
        public List<int> SectionFrames { get; } = new();
        public float Time { get; set; }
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
