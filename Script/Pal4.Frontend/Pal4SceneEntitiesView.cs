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
    private Pal4ScenePopulation? _population;
    private CharacterView? _companion;

    public int PropCount => _props.Count;
    public int NpcCount => _npcs.Count;
    public bool CompanionVisible => _companion?.Visible == true;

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
        if (!ReferenceEquals(_population, game.Population))
        {
            BuildScene(game);
        }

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

        foreach (CharacterView npc in _npcs)
        {
            if (game.TryGetNpcPose(npc.Name, out Pal4CharacterPose pose))
            {
                UpdateCharacter(npc, pose, deltaTime);
            }
        }

        if (game.TryGetPlayerPose(1, out Pal4CharacterPose companion))
        {
            if (_companion == null && companion.Visible)
            {
                _companion = LoadCharacter("player slot 1", "103", "C01");
            }

            if (_companion != null)
            {
                UpdateCharacter(_companion, companion, deltaTime);
            }
        }
    }

    private void BuildScene(Pal4GameSession game)
    {
        ClearScene();
        _population = game.Population;
        foreach (GobPlacement placement in _population.Objects)
        {
            if (placement.HasMesh)
            {
                LoadProp(placement);
            }
        }

        foreach (NpcPlacement placement in _population.Npcs)
        {
            if (LoadCharacter(placement.Name, placement.Model, placement.IdleAnimation) is { } view)
            {
                _npcs.Add(view);
            }
        }

        UnrealSharp.Log.UnrealLogger.Log("Pal4",
            $"[pal4] scene entities {game.Scene}/{game.Block}: {_props.Count} GOB meshes, {_npcs.Count} NPC meshes");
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

    private static void UpdateCharacter(CharacterView view, Pal4CharacterPose pose, float deltaTime)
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
        view.Model.Tick(deltaTime, pose.Moving, pose.Running,
            pose.Moving ? null : pose.Action);
    }

    private void ClearScene()
    {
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
    }

    public void Dispose()
    {
        ClearScene();
        _companion?.Dispose();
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
