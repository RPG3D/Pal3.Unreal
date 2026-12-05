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

    public void Tick(Pal4GameSession game, float deltaTime)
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

        // Only animate NPCs close enough to matter. Village scenes can carry
        // dozens of villagers; ticking every skeleton every frame is the hot
        // spot during entry cutscenes (stat UObjects points at the driver
        // Tick). Far characters still get their transform/visibility updated.
        Vector3 player = game.PlayerPosition;
        foreach (CharacterView npc in _npcs)
        {
            if (!game.TryGetNpcPose(npc.Name, out Pal4CharacterPose pose)) continue;
            float dx = pose.Position.X - player.X;
            float dz = pose.Position.Z - player.Z;
            // Moving characters stay animated even when far away (cutscenes
            // can focus on a distant actor); idle villagers far from the
            // player skip skeletal work.
            bool animate = pose.Moving || dx * dx + dz * dz <= 3000f * 3000f;
            UpdateCharacter(npc, pose, deltaTime, animate);
        }

        foreach (var pair in _party)
        {
            if (game.TryGetPlayerPose(pair.Key, out Pal4CharacterPose pose))
            {
                UpdateCharacter(pair.Value, pose, deltaTime, animate: true);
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
                    LoadProp(_stagingProps.Dequeue());
                }
                else if (_stagingNpcs.Count > 0)
                {
                    NpcPlacement placement = _stagingNpcs.Dequeue();
                    if (LoadCharacter(placement.Name, placement.Model, placement.IdleAnimation) is { } view)
                    {
                        _npcs.Add(view);
                    }
                }
                else if (_stagingParty.Count > 0)
                {
                    Pal4PartyMember member = _stagingParty.Dequeue();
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

    private static void UpdateCharacter(CharacterView view, Pal4CharacterPose pose, float deltaTime,
        bool animate)
    {
        if (view.Visible != pose.Visible)
        {
            view.Visible = pose.Visible;
            view.Actor.ActorHiddenInGame = !pose.Visible;
            UnrealSharp.Log.UnrealLogger.Log("Pal4", $"[pal4] character {view.Name} visible={pose.Visible}");
        }

        if (!pose.Visible)
        {
            return;
        }

        Vector3 position = pose.Position;
        view.Actor.SetActorLocation(Pal4WorldView.ToUnreal(position.X, position.Y, position.Z));
        view.Actor.SetActorRotation(new FRotator(0, Pal4WorldView.ToUnrealYaw(pose.Angle), 0));
        if (animate)
        {
            view.Model.Tick(deltaTime, pose.Moving, pose.Running,
                pose.Moving ? null : pose.Action);
        }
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
    }

    public void Dispose()
    {
        ClearScene();
        foreach (CharacterView player in _party.Values) player.Dispose();
        _party.Clear();
        _objects.Dispose();
    }

    private sealed record PropView(GobPlacement Definition, AActor Actor)
    {
        public bool Visible { get; set; }
    }

    private sealed record CharacterView(string Name, AActor Actor, Pal4PlayerView Model) : IDisposable
    {
        public bool Visible { get; set; }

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
