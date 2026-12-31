using Engine.Core.Abstraction;
using Engine.Core.Implementation;
using UnrealSharp;
using UnrealSharp.Core;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;

internal static class GameEntityFactory
{
    static UObject? _worldContext;

    private static readonly bool s_TraceEntity =
        System.Environment.GetEnvironmentVariable("PAL3_TRACE_ENTITY") == "1";

    static int _createdCount;
    public static int CreatedCount => _createdCount;

    /// <summary>
    /// Actor the ported CameraManager drives. Registered by the game layer
    /// (Pal3Boot) so Engine-side code can special-case it (e.g. the
    /// PAL3_FREEZE_CAMERA diagnostic switch) without referencing Pal3.Game.
    /// </summary>
    public static AActor? CameraActor;

    public static void RegisterWorldContext(UObject? context) => _worldContext = context;

    /// <summary>
    /// Drops the previous world's context and counters (PIE session reset). The
    /// old actors are destroyed with their world; keeping the context would let
    /// early boot code spawn into a dead PIE world.
    /// </summary>
    public static void ResetForNewSession()
    {
        _worldContext = null;
        CameraActor = null;
        _createdCount = 0;
    }


    public static GameEntity Create(string name, GameEntity? parent = null, bool worldPositionStays = false)
    {
        if (_worldContext == null || !_worldContext.IsValid())
            throw new InvalidOperationException($"Cannot create {name} without a PAL3 world.");
        var actor = UObject.SpawnActor(actorType: new TSubclassOf<AActor>(typeof(AActor)),
            spawnTransform: default, spawnMethod: ESpawnActorCollisionHandlingMethod.AlwaysSpawn)
            ?? throw new InvalidOperationException("SpawnActor returned null");
        try
        {
            // A plain AActor needs a registered root before it can be moved or attached.
            actor.AddComponentByClass<USceneComponent>(false, new FTransform());
            var entity = new GameEntity(actor) { Name = name };
            if (parent != null && !entity.TrySetParent(parent, worldPositionStays))
                throw new InvalidOperationException($"Could not attach entity '{name}' to its parent.");
            ++_createdCount;
            if (s_TraceEntity && _createdCount % 100 == 0)
                Pal3.Presentation.Debug.LogWarning($"[EntityTrace] created #{_createdCount}: {name}");
            return entity;
        }
        catch
        {
            if (actor.IsValid()) actor.DestroyActor();
            throw;
        }
    }
}

/// <summary>A single UE actor and its managed attachments. Native components use UE APIs directly.</summary>
public sealed class GameEntity(AActor actor) : IManagedObject
{
    public AActor Actor { get; } = actor;
    public object NativeObject => Actor;
    public bool IsNativeObjectDisposed => _destroyed || !Actor.IsValid();
    private UETransform? _transform;
    public UETransform Transform => _transform ??= new UETransform(Actor);
    private string? _name;
    public string Name
    {
        get => _name ?? Actor.Name.ToString();
        set
        {
            _name = value;
#if WITH_EDITOR
            Actor.SetActorLabel(value, false);
#endif
        }
    }
    public bool IsStatic
    {
        get => Actor.RootComponent?.Mobility == EComponentMobility.Static;
        set
        {
            if (Actor.RootComponent is { } root)
                root.Mobility = value ? EComponentMobility.Static : EComponentMobility.Movable;
        }
    }

    private List<object>? _components;
    private List<GameEntity>? _children;
    private GameEntity? _parent;
    private bool _destroyed;

    // Scene replacement can span frames. Stop ticking ancestors before destroying their children.
    internal IEnumerable<GameEntity> DestroyDescendantsInBatches()
    {
        if (_components != null)
            foreach (var item in _components)
                if (item is GameEntityScript script) script.StopFrameUpdates();
        if (_children == null) yield break;
        foreach (var child in _children.ToArray())
        {
            foreach (var descendant in child.DestroyDescendantsInBatches()) yield return descendant;
            child.Destroy();
            yield return child;
        }
    }

    public void Destroy()
    {
        if (_destroyed) return;
        _destroyed = true;
        _parent?._children?.Remove(this);
        _parent = null;
        if (_children != null)
            foreach (var child in _children.ToArray()) child.Destroy();
        _children = null;

        if (_components != null)
        {
            // Script callbacks release gameplay before the mesh or audio component disappears.
            foreach (var item in _components)
                if (item is GameEntityScript script) GameEntityScriptRuntime.Deactivate(script);
            foreach (var item in _components)
            {
                if (item is GameEntityScript || item is not IDisposable resource) continue;
                try { resource.Dispose(); }
                catch (Exception error) { Pal3.Presentation.Debug.LogError($"Disposing {item.GetType().Name}: {error}"); }
            }
            _components = null;
        }
        if (Actor.IsValid()) Actor.DestroyActor();
    }

    public void SetParent(GameEntity? parent, bool worldPositionStays) => TrySetParent(parent, worldPositionStays);

    internal bool TrySetParent(GameEntity? parent, bool worldPositionStays)
    {
        if (IsNativeObjectDisposed || parent?.IsNativeObjectDisposed == true) return false;
        for (var ancestor = parent; ancestor != null; ancestor = ancestor._parent)
            if (ReferenceEquals(this, ancestor)) return false;

        if (parent == null)
        {
            var rule = worldPositionStays ? EDetachmentRule.KeepWorld : EDetachmentRule.KeepRelative;
            Actor.DetachFromActor(rule, rule, rule);
            if (Actor.AttachParentActor != null) return false;
        }
        else
        {
            var rule = worldPositionStays ? EAttachmentRule.KeepWorld : EAttachmentRule.KeepRelative;
            if (!Actor.AttachToActor(parent.Actor, new FName("None"), rule, rule, rule, false)) return false;
        }

        if (_parent != parent)
        {
            _parent?._children?.Remove(this);
            _parent = parent;
            if (parent != null) (parent._children ??= []).Add(this);
        }
        return true;
    }

    public T Attach<T>(T item) where T : class
    {
        ObjectDisposedException.ThrowIf(_destroyed, this);
        (_components ??= []).Add(item);
        if (item is GameEntityScript script)
        {
            try
            {
                script.AttachToGameEntity(this);
                GameEntityScriptRuntime.Activate(script);
            }
            catch
            {
                _components?.Remove(script);
                GameEntityScriptRuntime.Deactivate(script);
                throw;
            }
        }
        return item;
    }

    public T GetComponent<T>() where T : class
    {
        if (_components != null)
            foreach (var item in _components)
                if (item is T match) return match;
        return null!;
    }

    public T GetComponentInChildren<T>() where T : class
    {
        if (_destroyed) return null!;
        if (GetComponent<T>() is { } component) return component;
        if (_children != null)
            foreach (var child in _children)
                if (child.GetComponentInChildren<T>() is { } match) return match;
        return null!;
    }

    public T[] GetComponentsInChildren<T>() where T : class
    {
        List<T> result = [];
        Collect(this);
        return result.ToArray();

        void Collect(GameEntity entity)
        {
            if (entity._destroyed) return;
            if (entity._components != null)
                foreach (var item in entity._components)
                    if (item is T match) result.Add(match);
            if (entity._children != null)
                foreach (var child in entity._children) Collect(child);
        }
    }

    public GameEntity FindChild(string name)
    {
        if (_children != null)
            foreach (var child in _children)
                if (!child.IsNativeObjectDisposed && child._name == name) return child;
        return null!;
    }
}
