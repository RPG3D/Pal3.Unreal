using System.Numerics;
using Pal4.Core.Formats;
using Pal4.Core.Game;
using UnrealSharp;
using UnrealSharp.Core;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.Pal4EffectRenderer;
using UnrealSharp.ProceduralMeshComponent;
using UnrealSharp.SharpDemo;

namespace ManagedSharpDemo;

/// <summary>
/// Plays PAL4 <c>Effect.cpk</c> effects: the GOB-placed ambient effects
/// (石沉溪洞的漂浮光点, 柳府的花瓣/光点) and the scripted
/// <c>giEffectPlay*</c> effects (柳府夜晚门口的传送圈).
///
/// Typed EFT objects retain independent transforms, task tracks and colours.
/// Particle simulation and procedural meshes stay in managed code.
/// </summary>
internal sealed class Pal4EffectView : IDisposable
{
    private const float AmbientRange = 2600f;
    private const float AmbientRangeSquared = AmbientRange * AmbientRange;
    private const int MaxAmbientInstances = 64;
    private const int MaxProceduralParticlesPerEmitter = 40;
    private const int MaxProceduralWeatherParticlesPerEmitter = 400;
    private static readonly int[] QuadTriangles = [0, 1, 2, 0, 2, 3];
    private static readonly FVector2D[] QuadUv = [new(0, 0), new(1, 0), new(1, 1), new(0, 1)];


    private sealed class Placement
    {
        public required string Name;
        public required string GobName;
        public bool InitiallyVisible;
        public Vector3 Position;
        public Vector3 Rotation;
        public float Scale = 1f;
        public int Times = 1;
        public bool Spawned;
    }

    private sealed class Particle
    {
        public Vector3 Position;
        public Vector3 Velocity;
        public float Age;
        public float Life;
        public float StartX;
        public float StartY;
        public float EndX;
        public float EndY;
        public float Rotation;
        public float RotationSpeed;
    }

    private sealed class Renderable
    {
        public required Pal4EffectObject Definition;
        public int Section;
        public List<Particle>? Particles;
        public float EmitTimer;
        public Pal4EffectPose Pose;
        public Matrix4x4 ParentTransform = Matrix4x4.Identity;
        public bool Visible;
        public Pal4EffectTrailBuffer? Trail;
        public Pal4EffectPose? LastPose;
        public Matrix4x4 Transform;
        public float LastYaw = float.NaN;
        public float LastPitch = float.NaN;
        public BspDrawSection? Clump;
        public DrawBatch? Batch;
        public FVector[]? Vertices;
        public int[]? Triangles;
        public FVector2D[]? Uv;
        public FLinearColor[]? Colors;
        public int ParticleCapacity;
        public int LastParticleCount;
        public FVector[]? ParticleVertices;
        public FVector2D[]? ParticleUv;
        public FLinearColor[]? ParticleColors;
        public int[]? ParticleTriangles;
        public Pal4GpuBillboard? GpuBillboard;
        public UMaterialInstanceDynamic? GpuMaterial;
        public bool GpuUploaded;
        // Sprite path: C# evaluates the EFT/particles and produces compact
        // instanced data; the custom vertex factory expands the quad.
        public bool Sprite;
        public SpriteDrawBatch? SpriteBatch;
        public List<FPal4EffectSpriteInstance>? SpriteInstances;
    }

    private sealed class SpriteDrawBatch
    {
        public int MaterialIndex;
        public bool Upright;
        public readonly List<Renderable> Members = new();
        public bool Dirty;
    }

    // Only additive draws on the same side of an alpha layer commute.
    // Standard-alpha particles and clumps keep their own sections.
    private sealed class DrawBatch
    {
        public int Section;
        public readonly List<Renderable> Members = new();
        public bool Dirty;
        public bool? Visible;
        public int UploadedVertices = -1;
        public int UploadedIndices = -1;
        public FVector[]? Vertices;
        public int[]? Triangles;
        public FVector2D[]? Uv;
        public FLinearColor[]? Colors;
    }

    private sealed class Instance
    {
        public required string Name;
        public required Pal4EffectDefinition Definition;
        public string? Anchor;
        public Placement? Placement;
        public Vector3 Origin;
        public Vector3 Rotation;
        public float Scale = 1f;
        public bool Loop;
        public bool Weather;
        public float Age;
        public float Duration;
        public UProceduralMeshComponent? Mesh;
        public UPal4EffectRenderComponent? SpriteMesh;
        public FVector OriginWorld;
        public readonly List<Renderable> Renderables = new();
        public readonly List<DrawBatch> Batches = new();
        public readonly List<SpriteDrawBatch> SpriteBatches = new();
        public readonly Dictionary<(UMaterialInterface, bool), SpriteDrawBatch> SpriteBatchesByMaterial = new();
        public readonly List<FPal4EffectSpriteInstance> SpriteInstances = new();
        public readonly List<FPal4EffectSpriteBatchDesc> SpriteBatchDescs = new();
        public readonly Dictionary<UMaterialInterface, DrawBatch> AdditiveBatches = new();
        public int GpuBillboards;
        public bool CanUseInstancedSprites;
        public bool HasAlphaLayers;
        // Sound3DObject/PlaySound3DTask: one fire flag and one playing handle
        // per authored sound. The native per-object latch stops the previous
        // sample before a restarted task, so repeated cycles cannot stack.
        public bool[] SoundsFired = Array.Empty<bool>();
        public int[] SoundHandles = Array.Empty<int>();
        public int SoundCycle;
    }

    private readonly AActor _owner;
    private readonly FVector _ownerLocation;
    private readonly Pal4EffectLibrary _library;
    private readonly Func<string, bool, int>? _playSound;
    private readonly Action<int>? _stopSound;
    private readonly List<Placement> _placements = new();
    private readonly List<Instance> _instances = new();
    private readonly Dictionary<string, UTexture2D?> _textures =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly List<UTexture2D> _ownedTextures = new();
    private enum Blend { Additive, Masked, Alpha }
    private readonly Dictionary<(string Texture, Blend Blend), UMaterialInterface?>
        _materials = new();
    private UMaterialInterface? _gpuMaterialParent;
    private bool _gpuBillboardsEnabled = true;
    // Static so a debug A/B survives ReleaseSession/StartSessionCore.
    private static bool _spriteRendererEnabled = true;
    private int _spriteUpdates;
    private long _spriteInstancesSubmitted;
    private bool _advancedThisFrame;
    private bool _clockPaused;
    private bool _clockHitch;
    private long _gpuSkippedBuilds;
    private readonly Random _random = new(20261204);
    private float _refreshTimer;
    private long _meshCreates;
    private long _meshUpdates;
    private long _visibilityChanges;
    private long _verticesUploaded;
    private FVector _cameraRight = new(0, 1, 0);
    private FVector _cameraUp = new(0, 0, 1);
    private float _cameraYaw;
    private float _cameraPitch;

    public Pal4EffectView(string dataRoot, AActor owner,
        Func<string, bool, int>? playSound = null, Action<int>? stopSound = null)
    {
        _owner = owner;
        _ownerLocation = owner.ActorLocation;
        _library = new Pal4EffectLibrary(dataRoot);
        _playSound = playSound;
        _stopSound = stopSound;
    }

    public int ActiveCount => _instances.Count;
    public int PlacementCount => _placements.Count;
    public string UploadSummary => $"creates={_meshCreates} updates={_meshUpdates} " +
        $"visibility={_visibilityChanges} vertices={_verticesUploaded} " +
        $"sections={_instances.Sum(i => i.Batches.Count)}";

    public void ResetUploadStats()
    {
        _meshCreates = 0;
        _meshUpdates = 0;
        _visibilityChanges = 0;
        _verticesUploaded = 0;
        _spriteUpdates = 0;
        _spriteInstancesSubmitted = 0;
    }

    public string GpuSummary => $"enabled={_gpuBillboardsEnabled} billboards={_instances.Sum(i=>i.GpuBillboards)} " +
        $"skippedBuilds={_gpuSkippedBuilds} paused={_clockPaused}";

    public static bool SpriteRendererEnabled => _spriteRendererEnabled;
    public string SpriteSummary => $"enabled={_spriteRendererEnabled} " +
        $"batches={_instances.Sum(i => i.SpriteBatchDescs.Count)} " +
        $"instances={_instances.Sum(i => i.SpriteInstances.Count)} " +
        $"updates={_spriteUpdates} submittedInstances={_spriteInstancesSubmitted}";

    public static void SetSpriteRenderer(bool enabled) => _spriteRendererEnabled = enabled;

    public void BeginFrame(float deltaTime)
    {
        _advancedThisFrame=false;
        _clockHitch=deltaTime>.05f;
    }

    public void EndFrame()
    {
        if (!_advancedThisFrame && !_clockPaused) SetShaderClocks(paused:true);
    }

    public void SetGpuBillboards(bool enabled)
    {
        if (_gpuBillboardsEnabled==enabled) return;
        _gpuBillboardsEnabled=enabled;
        foreach(var instance in _instances)
        {
            if (instance.GpuBillboards==0) continue;
            foreach(var renderable in instance.Renderables)
                if (renderable.GpuBillboard!=null)
                {
                    renderable.GpuMaterial!.SetScalarParameterValue(new FName("GpuMode"),enabled?1:0);
                    renderable.GpuUploaded=false;
                    renderable.LastPose=null;
                    // CPU builders update their arrays in place. They must not
                    // mutate the cached GPU bounds or neutral vertex colours.
                    if (!enabled) { renderable.Vertices=null; renderable.Colors=null; }
                }
            UpdateInstance(instance,0f);
        }
        SetShaderClocks(_clockPaused);
    }

    private void SetShaderClocks(bool paused)
    {
        // Only pause/resume, a capped frame or an explicit diagnostic switch
        // writes clock data. Regular fixed animation makes no material calls.
        double now=UGameplayStatics.TimeSeconds;
        foreach(var instance in _instances)
            if (instance.GpuBillboards>0)
                foreach (var renderable in instance.Renderables)
                    renderable.GpuMaterial?.SetVectorParameterValue(new FName("Clock"),
                        new FLinearColor((float)(now-instance.Age),instance.Age,paused?1:0,instance.Loop?1:0));
        _clockPaused=paused;
    }

    private static void SetShaderOrigin(Instance instance)
    {
        var origin = new FLinearColor((float)instance.OriginWorld.X, (float)instance.OriginWorld.Y,
            (float)instance.OriginWorld.Z, instance.Scale);
        foreach (var renderable in instance.Renderables)
            renderable.GpuMaterial?.SetVectorParameterValue(new FName("Origin"), origin);
    }

    public string Describe(string? name = null)
    {
        var text = new System.Text.StringBuilder();
        foreach (Instance instance in _instances)
        {
            if (!string.IsNullOrWhiteSpace(name) && !instance.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            if (text.Length > 0) text.Append("; ");
            text.Append($"{instance.Name}@({instance.Origin.X:0},{instance.Origin.Y:0}," +
                        $"{instance.Origin.Z:0}) loop={instance.Loop} scale={instance.Scale:0.##}");
            foreach (Renderable renderable in instance.Renderables)
            {
                int vertices = 0;
                long fingerprint = 0;
                if (renderable.Section >= 0 && instance.Mesh is { } mesh)
                {
                    fingerprint = UPal3DebugOverlay.FingerprintMeshSection(mesh,
                        renderable.Section, out vertices);
                }

                text.Append($" {renderable.Definition.Kind}:{renderable.Definition.Texture}" +
                            $":p={renderable.Particles?.Count ?? -1}:v={vertices}" +
                            $":f={fingerprint:x}");
                if (renderable.SpriteInstances is { } sprites)
                {
                    text.Append($":sprites={sprites.Count}");
                }
            }
        }

        return text.Length > 0 ? text.ToString() : "none";
    }

    public object Snapshot() => new
    {
        active = _instances.Count, placements = _placements.Count,
        uploads = new { creates = _meshCreates, updates = _meshUpdates,
            visibilityChanges = _visibilityChanges, vertices = _verticesUploaded },
        instances = _instances.Select(i => new
        {
            name = i.Name, anchor = i.Anchor, age = i.Age, loop = i.Loop, weather = i.Weather,
            gob = i.Placement?.GobName,
            rotation = new[] { i.Rotation.X, i.Rotation.Y, i.Rotation.Z },
            position = new[] { i.Origin.X, i.Origin.Y, i.Origin.Z },
            objects = i.Renderables.Select(r =>
            {
                var pose=_gpuBillboardsEnabled && r.GpuBillboard!=null?r.Definition.Sample(i.Age,i.Loop):r.Pose;
                var transform=_gpuBillboardsEnabled && r.GpuBillboard!=null
                    ? Pal4EffectTransforms.Object(r.Definition,pose,i.Rotation,i.Scale):r.Transform;
                return new {
                label = r.Definition.Label, instancePath = r.Definition.InstancePath,
                kind = r.Definition.Kind.ToString(),
                section = r.Section,
                spriteBatch = r.SpriteBatch?.MaterialIndex,
                alphaBlend = BlendFor(r.Definition) == Blend.Alpha,
                model = r.Definition.Model, texture = r.Clump?.Material.Diffuse ?? r.Definition.Texture,
                gpu = r.GpuBillboard!=null && _gpuBillboardsEnabled,
                visible = r.GpuBillboard != null && _gpuBillboardsEnabled ? pose.Visible : r.Visible,
                headVisible = pose.Visible, particles = r.Particles?.Count ?? 0, trailSamples = r.Trail?.Samples.Count ?? 0,
                rotation = new[] { pose.Rotation.X, pose.Rotation.Y, pose.Rotation.Z },
                normal = Direction(Vector3.TransformNormal(Vector3.UnitZ, transform)),
                color = new[] { pose.Color.X, pose.Color.Y, pose.Color.Z, pose.Color.W },
                };
            }).ToArray(),
        }).ToArray(),
    };

    private static float[] Direction(Vector3 direction)
    {
        if (direction.LengthSquared() > 1e-10f) direction = Vector3.Normalize(direction);
        return [direction.X, direction.Y, direction.Z];
    }

    /// <summary>Rebuilds the ambient placement list for a new block.</summary>
    public void BeginScene(Pal4GameSession game)
    {
        RefreshCameraBasis();
        Clear();
        _placements.Clear();
        if (!_library.Available) return;

        foreach (GobPlacement gob in game.Population.Objects)
        {
            if (gob.Kind != GobKind.Effect ||
                gob.Parameters == null)
            {
                continue;
            }

            if (!gob.Parameters.TryGetValue("PAL4_GameObject-effect-name",
                    out object? value) || value is not string rawName)
            {
                continue;
            }

            string name = rawName.Trim();
            if (name.Length == 0) continue;
            _placements.Add(new Placement
            {
                Name = name,
                GobName = gob.Name,
                InitiallyVisible = gob.InitiallyVisible,
                Position = gob.Position,
                Rotation = gob.Rotation,
                Scale = gob.Scale > 0 ? gob.Scale : 1f,
                Times = ParameterInt(gob, "PAL4_GameObject-effect-times", 1),
            });
        }

        if (_placements.Count > 0)
        {
            UnrealSharp.Log.UnrealLogger.Log("Pal4",
                $"[pal4] effect placements {game.Scene}/{game.Block}: {_placements.Count}");
        }

        RefreshAmbient(game);
    }

    /// <summary>Plays a script-requested effect (door circles, cutscene bursts).</summary>
    public void Play(Pal4EffectPlay request)
    {
        if (!_library.Available) return;
        if (request.Anchor != null) Stop(request.Anchor);
        Pal4EffectDefinition? definition = _library.GetDefinition(request.Name);
        if (definition == null) return;
        float duration = MathF.Max(0.1f, definition.Lifetime);
        CreateInstance(request.Name, request.Position, request.Rotation ?? new Vector3(0, request.Yaw, 0), 1f,
            loop: request.Loop, duration, request.Anchor, placement: null);
    }

    /// <summary>Stops the instance attached to an anchor (OBJ/NPC/player).</summary>
    public void Stop(string anchor)
    {
        for (int i = _instances.Count - 1; i >= 0; i--)
        {
            if (!string.Equals(_instances[i].Anchor, anchor, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            DestroyInstance(_instances[i]);
            _instances.RemoveAt(i);
        }
    }

    public void Tick(Pal4GameSession game, float deltaTime, Pal4TickProfile? profile = null)
    {
        _advancedThisFrame=true;
        UpdateWeather(game);
        if (_instances.Count == 0 && _placements.Count == 0) return;
        RefreshCameraBasis();
        _refreshTimer -= deltaTime;
        if (_refreshTimer <= 0f)
        {
            _refreshTimer = 0.5f;
            RefreshAmbient(game);
        }

        for (int i = _instances.Count - 1; i >= 0; i--)
        {
            Instance instance = _instances[i];
            instance.Age += deltaTime;
            if (!instance.Loop && instance.Age >= instance.Duration)
            {
                DestroyInstance(instance);
                _instances.RemoveAt(i);
                continue;
            }

            UpdateAttachment(instance, game);
            UpdateInstance(instance, deltaTime, profile);
        }
        if (_clockPaused || _clockHitch) SetShaderClocks(paused:false);
    }

    private void UpdateAttachment(Instance instance, Pal4GameSession game)
    {
        Vector3 position;
        float angle;
        if (instance.Weather)
        {
            // The captured band is centred on the leader horizontally, above
            // the actor's centre. The EFT adds its own 64-unit height offset.
            position = game.PlayerPosition + new Vector3(0, 70, 0);
            angle = 0;
            Vector3 movement = position - instance.Origin;
            if (movement != Vector3.Zero)
                foreach (var renderable in instance.Renderables)
                    if (renderable.Particles is { } particles)
                        foreach (var particle in particles) particle.Position -= movement;
        }
        else if (!TryResolveAttachedAnchor(instance.Anchor, game, out position, out angle))
        {
            return;
        }
        bool moved = instance.Origin != position;
        Vector3 rotation = new(0, angle, 0);
        if (!moved && instance.Rotation == rotation) return;
        instance.Origin = position;
        instance.Rotation = rotation;
        if (moved)
        {
            instance.OriginWorld = Pal4WorldView.ToUnreal(position.X, position.Y, position.Z);
            instance.Mesh?.SetWorldLocation(instance.OriginWorld, false, out _, true);
            instance.SpriteMesh?.SetWorldLocation(instance.OriginWorld, false, out _, true);
            if (instance.GpuBillboards > 0) SetShaderOrigin(instance);
        }
    }

    /// <summary>
    /// Resolves attach anchors. <c>attach:player:&lt;id&gt;[:L|R]</c> and
    /// <c>attach:npc:&lt;name&gt;[:L|R]</c> follow the character; the optional
    /// hand suffix approximates the hand bone from the character root because
    /// this view does not own the character meshes. A later step can replace
    /// the offset with the actual hook frame matrix.
    /// </summary>
    private static bool TryResolveAttachedAnchor(string? anchor, Pal4GameSession game,
        out Vector3 position, out float angle)
    {
        position = default;
        angle = 0;
        if (string.IsNullOrEmpty(anchor)) return false;
        if (anchor == "attach:player")
        {
            position = game.PlayerPosition;
            angle = game.PlayerAngle;
            return true;
        }

        if (anchor.StartsWith("attach:player:", StringComparison.OrdinalIgnoreCase))
        {
            string rest = anchor[14..];
            bool? left = ReadHandSuffix(ref rest);
            if (!int.TryParse(rest, out int player)) player = 0;
            if (!game.TryGetPlayerPose(player, out Pal4CharacterPose pose)) return false;
            position = left.HasValue ? HandPosition(pose.Position, pose.Angle, left.Value) : pose.Position;
            angle = pose.Angle;
            return true;
        }

        if (anchor.StartsWith("attach:npc:", StringComparison.OrdinalIgnoreCase))
        {
            string rest = anchor[11..];
            bool? left = ReadHandSuffix(ref rest);
            if (!game.TryGetNpcPose(rest, out Pal4CharacterPose pose)) return false;
            position = left.HasValue ? HandPosition(pose.Position, pose.Angle, left.Value) : pose.Position;
            angle = pose.Angle;
            return true;
        }

        return false;
    }

    private static bool? ReadHandSuffix(ref string value)
    {
        if (value.EndsWith(":L", StringComparison.OrdinalIgnoreCase))
        {
            value = value[..^2];
            return true;
        }

        if (value.EndsWith(":R", StringComparison.OrdinalIgnoreCase))
        {
            value = value[..^2];
            return false;
        }

        return null;
    }

    /// <summary>
    /// Approximate PAL4 hand position from the character root. Actor model +X
    /// is the left hand and -X the right hand (verified against the RH/LH hook
    /// frames of 101/105); yaw uses the session's atan2(x,z) convention.
    /// </summary>
    private static Vector3 HandPosition(Vector3 origin, float angleDegrees, bool left)
    {
        float radians = angleDegrees * (MathF.PI / 180f);
        float x = left ? 10f : -10f;
        const float z = 2f;
        float cos = MathF.Cos(radians);
        float sin = MathF.Sin(radians);
        return origin + new Vector3(x * cos + z * sin, 40f, -x * sin + z * cos);
    }

    private void UpdateWeather(Pal4GameSession game)
    {
        string? name = Pal4SceneAtmosphere.WeatherEffect(game.Scene, game.IsNight);
        var current = _instances.Find(i => i.Weather);
        if (current != null && current.Name == name) return;
        if (current != null) { DestroyInstance(current); _instances.Remove(current); }
        if (name != null)
            CreateInstance(name, game.PlayerPosition + new Vector3(0, 70, 0), Vector3.Zero, 1,
                loop: true, duration: 0, anchor: null, placement: null, weather: true);
    }

    private void RefreshAmbient(Pal4GameSession game)
    {
        if (_placements.Count == 0 || _library == null) return;
        Vector3 player = game.PlayerPosition;
        int ambientCount = 0;
        foreach (Instance instance in _instances)
        {
            if (instance.Placement != null) ambientCount++;
        }

        foreach (Placement placement in _placements)
        {
            bool visible = game.TryGetObjectVisible(placement.GobName, out bool value)
                ? value : placement.InitiallyVisible;
            if (!visible)
            {
                RemovePlacementInstance(placement);
                placement.Spawned = false;
                continue;
            }
            float dx = placement.Position.X - player.X;
            float dz = placement.Position.Z - player.Z;
            float distanceSquared = dx * dx + dz * dz;

            if (placement.Times >= 0)
            {
                // One-shot GOB effects (portals, bursts) play when the player
                // comes close, matching the original proximity trigger.
                if (placement.Spawned || distanceSquared > 1200f * 1200f) continue;
                Pal4EffectDefinition? definition = _library.GetDefinition(placement.Name);
                if (definition == null) continue;
                float duration = MathF.Max(4f, definition.Lifetime *
                    Math.Max(1, placement.Times));
                if (CreateInstance(placement.Name, placement.Position, placement.Rotation,
                        placement.Scale, loop: false, duration, anchor: null,
                        placement: placement) != null)
                {
                    placement.Spawned = true;
                }

                continue;
            }

            if (FindPlacementInstance(placement) != null)
            {
                // Drop an ambient instance once the player is far away.
                if (distanceSquared > AmbientRangeSquared * 1.7f)
                {
                    RemovePlacementInstance(placement);
                    ambientCount--;
                }
                continue;
            }

            if (distanceSquared > AmbientRangeSquared) continue;
            if (ambientCount >= MaxAmbientInstances) break;
            if (CreateInstance(placement.Name, placement.Position, placement.Rotation,
                    placement.Scale, loop: true, duration: float.MaxValue, anchor: null,
                    placement) != null)
            {
                ambientCount++;
            }
        }
    }

    private Instance? FindPlacementInstance(Placement placement)
    {
        foreach (Instance instance in _instances)
        {
            if (ReferenceEquals(instance.Placement, placement)) return instance;
        }

        return null;
    }

    private void RemovePlacementInstance(Placement placement)
    {
        for (int i = _instances.Count - 1; i >= 0; i--)
        {
            if (!ReferenceEquals(_instances[i].Placement, placement)) continue;
            DestroyInstance(_instances[i]);
            _instances.RemoveAt(i);
            return;
        }
    }

    private static Blend BlendFor(Pal4EffectObject item) =>
        item.AlphaBlend || (item.Kind == Pal4EffectObjectKind.Clump && item.HasAlphaAnimation)
            ? Blend.Alpha : item.Kind == Pal4EffectObjectKind.Clump ? Blend.Masked : Blend.Additive;

    private static int RenderOrder(Pal4EffectObject effectObject) => effectObject.Kind switch
    {
        Pal4EffectObjectKind.Particle => effectObject.RenderBeforeClump ? 0 : 2,
        Pal4EffectObjectKind.Clump => 2,
        _ => effectObject.RenderLast ? 3 : 1,
    };

    private Instance? CreateInstance(string name, Vector3 origin, Vector3 rotation, float scale,
        bool loop, float duration, string? anchor, Placement? placement, bool weather = false)
    {
        Pal4EffectDefinition? definition = _library.GetDefinition(name);
        if (definition == null) return null;

        FVector originWorld = Pal4WorldView.ToUnreal(origin.X, origin.Y, origin.Z);
        // Keep ordered layers together. A pure particle effect can move as one
        // unit, but mixed alpha clumps/ribbons need a single procedural component.
        bool ordered = definition.Objects.Any(item => BlendFor(item) == Blend.Alpha);
        bool particleQuads = definition.Objects.All(item =>
            item.Kind == Pal4EffectObjectKind.Particle && !item.ParticleStrip);
        var instance = new Instance
        {
            Name = name,
            Definition = definition,
            Anchor = anchor,
            Placement = placement,
            Origin = origin,
            Rotation = rotation,
            Scale = scale,
            Loop = loop,
            Weather = weather,
            Duration = duration,
            OriginWorld = originWorld,
            HasAlphaLayers = ordered,
            CanUseInstancedSprites = _spriteRendererEnabled && (!ordered || particleQuads),
            SoundsFired = new bool[definition.Sounds.Count],
            SoundHandles = new int[definition.Sounds.Count],
        };

        int section = 0;
        // Native queues objects into a normal list and a Render_Last list
        // (default 1), with Render_BeforeClump particles ahead of clumps.
        // Preserve the stable order of layers within each list.
        foreach (Pal4EffectObject effectObject in definition.Objects.OrderBy(RenderOrder))
        {
            if (effectObject.Kind == Pal4EffectObjectKind.Clump)
            {
                if (_library.GetClump(effectObject.Model) is { } parts)
                    foreach (BspDrawSection part in parts)
                        AddRenderable(instance, effectObject, part,
                            Pal4EffectLibrary.ClumpTexture(effectObject.Model, part.Material.Diffuse), ref section);
            }
            else AddRenderable(instance, effectObject, null, effectObject.Texture, ref section,
                allowGpu: loop && placement!=null && definition.Objects.Count(o=>o.Texture==effectObject.Texture)==1);
        }

        if (instance.Renderables.Count == 0 && definition.Sounds.Count == 0)
        {
            DestroyInstance(instance);
            return null;
        }

        if (loop)
        {
            // Fill the loop before the first visible frame; otherwise the
            // cave would be empty for the first few seconds after entry.
            for (int step = 0; step < 40; step++)
            {
                AdvanceInstance(instance, 0.05f, rebuild: false);
            }
        }
        else
        {
            // Attr_PreRender_Time pre-simulates particle emitters so smoke and
            // dust start full instead of filling in over the first seconds.
            foreach (Renderable renderable in instance.Renderables)
            {
                if (renderable.Particles == null || renderable.Definition.PreRenderTime <= 0f) continue;
                int steps = (int)MathF.Ceiling(renderable.Definition.PreRenderTime / 0.05f);
                for (int step = 0; step < steps; step++)
                {
                    AdvanceParticles(renderable, 0.05f);
                }
            }
        }

        if(instance.GpuBillboards>0)
        {
            SetShaderOrigin(instance);
            foreach (var renderable in instance.Renderables)
                if (renderable.GpuMaterial is { } material)
                {
                    // Include the loop warm-up in the initial shader clock.
                    material.SetVectorParameterValue(new FName("Clock"),new FLinearColor(
                        (float)(UGameplayStatics.TimeSeconds-instance.Age),instance.Age,_clockPaused?1:0,loop?1:0));
                    material.SetScalarParameterValue(new FName("GpuMode"),_gpuBillboardsEnabled?1:0);
                }
        }
        UpdateInstance(instance, 0f);
        _instances.Add(instance);
        return instance;
    }

    private UPal4EffectRenderComponent EnsureSpriteMesh(Instance instance)
    {
        if (instance.SpriteMesh is { } existing && existing.IsValid()) return existing;
        UPal4EffectRenderComponent mesh = _owner.AddComponentByClass<UPal4EffectRenderComponent>(
            false, new FTransform(new FRotator(0, 0, 0),
                instance.OriginWorld - _ownerLocation));
        mesh.CastShadow = false;
        instance.SpriteMesh = mesh;
        return mesh;
    }

    private void AddRenderable(Instance instance, Pal4EffectObject effectObject, BspDrawSection? clump,
        string textureName, ref int section, bool allowGpu = false)
    {
        UTexture2D? texture = textureName.Length == 0
            ? UObject.StaticLoadObject<UTexture2D>("/Engine/EngineResources/WhiteSquareTexture.WhiteSquareTexture")
            : GetTexture(textureName);
        if (texture == null) return;
        Pal4GpuBillboard? gpu=allowGpu && Pal4GpuBillboardTrack.TryCreate(effectObject) is {} track
            ? Pal4GpuBillboard.Create(track,instance.Rotation,instance.Scale) : null;
        Blend blend = BlendFor(effectObject);
        UMaterialInterface? material = CreateMaterial(blend, textureName, texture, gpu);
        if (material == null) return;

        // Alpha attenuates earlier additive light, but not later light. End the
        // current merge range without discarding any submitted layers or MIDs.
        if (blend == Blend.Alpha)
        {
            instance.SpriteBatchesByMaterial.Clear();
            instance.AdditiveBatches.Clear();
        }

        bool particle = effectObject.Kind == Pal4EffectObjectKind.Particle;
        bool upright = particle ? effectObject.ParticleAxisXZ : effectObject.UprightBillboard;
        bool sprite = instance.CanUseInstancedSprites && gpu == null &&
            (effectObject.Kind == Pal4EffectObjectKind.Billboard || particle) && !effectObject.ParticleStrip;
        // Preserve the existing live population when changing the submission path.
        int particleCapacity = sprite && !instance.HasAlphaLayers && !effectObject.ParticleAxisXZ
            ? effectObject.MaxParticles
            : Math.Min(effectObject.MaxParticles,
                instance.Weather ? MaxProceduralWeatherParticlesPerEmitter : MaxProceduralParticlesPerEmitter);
        if (sprite)
        {
            UPal4EffectRenderComponent spriteMesh = EnsureSpriteMesh(instance);
            var spriteKey = (material, upright);
            if (blend == Blend.Alpha ||
                !instance.SpriteBatchesByMaterial.TryGetValue(spriteKey, out SpriteDrawBatch? spriteBatch))
            {
                spriteBatch = new SpriteDrawBatch
                {
                    MaterialIndex = instance.SpriteBatches.Count,
                    Upright = upright,
                };
                instance.SpriteBatches.Add(spriteBatch);
                if (blend == Blend.Additive) instance.SpriteBatchesByMaterial.Add(spriteKey, spriteBatch);
                spriteMesh.SetSpriteMaterial(spriteBatch.MaterialIndex, material);
            }
            var spriteFrame = effectObject.SampleFrame(0, instance.Loop);
            var spriteRenderable = new Renderable
            {
                Definition = effectObject,
                Section = -1,
                GpuBillboard = null,
                Pose = spriteFrame.Pose,
                ParentTransform = spriteFrame.ParentTransform,
                Visible = spriteFrame.Pose.Visible,
                Sprite = true,
                SpriteBatch = spriteBatch,
            };
            if (effectObject.Kind == Pal4EffectObjectKind.Particle)
            {
                spriteRenderable.ParticleCapacity = particleCapacity;
                spriteRenderable.Particles = new List<Particle>(particleCapacity);
                spriteRenderable.SpriteInstances = new List<FPal4EffectSpriteInstance>(particleCapacity);
            }
            else
            {
                spriteRenderable.SpriteInstances = new List<FPal4EffectSpriteInstance>(1);
            }
            instance.Renderables.Add(spriteRenderable);
            spriteBatch.Members.Add(spriteRenderable);
            return;
        }

        bool additive = blend == Blend.Additive;
        DrawBatch batch;
        if (additive && instance.AdditiveBatches.TryGetValue(material, out DrawBatch? existing)) batch = existing;
        else
        {
            batch = new DrawBatch { Section = section++ };
            instance.Batches.Add(batch);
            if (additive) instance.AdditiveBatches.Add(material, batch);
            if (instance.Mesh == null)
            {
                instance.Mesh = _owner.AddComponentByClass<UProceduralMeshComponent>(
                    false, new FTransform(new FRotator(0, 0, 0), instance.OriginWorld - _ownerLocation));
                instance.Mesh.CastShadow = false;
            }
            instance.Mesh.SetMaterial(batch.Section, material);
        }
        var initialFrame = effectObject.SampleFrame(0, instance.Loop);
        var renderable = new Renderable
        {
            Definition = effectObject,
            Section = batch.Section,
            Batch = batch,
            Clump = clump,
            GpuBillboard = gpu,
            GpuMaterial = gpu != null ? (UMaterialInstanceDynamic)material : null,
            Pose = initialFrame.Pose,
            ParentTransform = initialFrame.ParentTransform,
            Visible = initialFrame.Pose.Visible,
            Trail = effectObject.Kind == Pal4EffectObjectKind.Strip && effectObject.Trail is {} trail
                ? new Pal4EffectTrailBuffer(trail) : null,
        };
        if (effectObject.Kind == Pal4EffectObjectKind.Particle)
        {
            renderable.ParticleCapacity = particleCapacity;
            renderable.Particles = new List<Particle>(particleCapacity);
        }

        instance.Renderables.Add(renderable);
        batch.Members.Add(renderable);
        if(gpu!=null) instance.GpuBillboards++;
    }

    private UMaterialInterface? CreateMaterial(Blend blend, string textureName, UTexture2D texture, Pal4GpuBillboard? gpu)
    {
        // Vertex colours carry each object's/particle's own tint and fade;
        // changing a shared material parameter would recolour other effects.
        var key = (textureName, blend);
        if (gpu==null && _materials.TryGetValue(key, out var cached) && cached != null && cached.IsValid()) return cached;
        string asset = blend == Blend.Additive ? "M_Pal4Effect" : blend == Blend.Alpha ? "M_Pal4Effect_Alpha" : "M_Pal4Effect_Clump";
        if(gpu!=null) asset="M_Pal4Effect_GpuBillboard";
        var parent = gpu != null && _gpuMaterialParent is { } gpuParent && gpuParent.IsValid()
            ? gpuParent : UObject.StaticLoadObject<UMaterialInterface>($"/Game/PAL4/Materials/{asset}.{asset}");
        if (parent == null) throw new InvalidOperationException($"Missing {asset}; run make_pal4_effect_material.py.");
        if (gpu!=null) _gpuMaterialParent=parent;
        var material = MaterialLibrary.CreateDynamicMaterialInstance(parent);
        if (material == null) return null;
        material.SetTextureParameterValue(new FName("Diffuse"), texture);
        gpu?.Configure(material);
        // Instance clocks/origins belong to their renderer. Ordinary MID
        // uniforms avoid the Vulkan Mobile batched primitive-data path while
        // leaving engine culling and command-building optimizations at defaults.
        // These procedural meshes already own distinct vertex buffers/sections.
        if (gpu==null) _materials[key] = material;
        return material;
    }

    private UTexture2D? GetTexture(string name)
    {
        if (name.Length == 0) return null;
        name = Pal4EffectLibrary.NormalizeTexture(name);
        if (_textures.TryGetValue(name, out UTexture2D? cached)) return cached;
        UTexture2D? texture = _library.LoadTexture(name);
        _textures[name] = texture;
        if (texture != null) _ownedTextures.Add(texture);
        return texture;
    }

    /// <summary>
    /// Fires Sound3DObject entries at their PlaySound3DTask times. Looping
    /// effects re-arm the flags when the authored task cycle wraps so repeated
    /// impact sounds do not stack on every frame.
    /// </summary>
    private void AdvanceSounds(Instance instance)
    {
        if (_playSound == null || _stopSound == null || instance.Definition.Sounds.Count == 0) return;
        IReadOnlyList<Pal4EffectSound> sounds = instance.Definition.Sounds;
        float cycle = 0f;
        for (int i = 0; i < sounds.Count; i++) cycle = MathF.Max(cycle, sounds[i].CycleSeconds);
        int cycleIndex = instance.Loop && cycle > 0f ? (int)(instance.Age / cycle) : 0;
        if (cycleIndex != instance.SoundCycle)
        {
            instance.SoundCycle = cycleIndex;
            // Restart one-shots on the next cycle. A looping sample keeps
            // running and is not re-fired.
            for (int i = 0; i < sounds.Count; i++)
            {
                if (sounds[i].Loop) continue;
                instance.SoundsFired[i] = false;
                if (instance.SoundHandles[i] == 0) continue;
                _stopSound(instance.SoundHandles[i]);
                instance.SoundHandles[i] = 0;
            }
        }

        float local = instance.Loop && cycle > 0f ? instance.Age - cycleIndex * cycle : instance.Age;
        for (int i = 0; i < sounds.Count; i++)
        {
            if (instance.SoundsFired[i] || local + 1e-4f < sounds[i].PlayTime) continue;
            instance.SoundsFired[i] = true;
            if (instance.SoundHandles[i] != 0)
            {
                _stopSound(instance.SoundHandles[i]);
                instance.SoundHandles[i] = 0;
            }

            int handle = _playSound(sounds[i].File, sounds[i].Loop);
            if (handle != 0) instance.SoundHandles[i] = handle;
        }
    }

    private void UpdateInstance(Instance instance, float deltaTime, Pal4TickProfile? profile = null)
    {
        AdvanceInstance(instance, deltaTime, rebuild: true, profile);
    }

    private void AdvanceInstance(Instance instance, float deltaTime, bool rebuild, Pal4TickProfile? profile = null)
    {
        long profileStart = profile?.Begin() ?? 0;
        using (profile is { } buildProfile ? buildProfile.Trace("PAL4.Effects.Build") : default(Pal4TickProfile.TraceRegion))
        {
            BuildInstance(instance, deltaTime, rebuild, profile);
        }
        profile?.End("fx.build", profileStart);
        if (rebuild)
        {
            profileStart = profile?.Begin() ?? 0;
            using var trace = profile is { } submitProfile
                ? submitProfile.Trace("PAL4.Effects.Submit") : default(Pal4TickProfile.TraceRegion);
            foreach (DrawBatch batch in instance.Batches) FlushBatch(instance, batch, profile);
            FlushSpriteBatches(instance, profile);
            profile?.End("fx.submit", profileStart);
        }
    }

    private void BuildInstance(Instance instance, float deltaTime, bool rebuild,
        Pal4TickProfile? profile = null)
    {
        AdvanceSounds(instance);
        FVector right = _cameraRight, up = _cameraUp;
        float yaw = _cameraYaw, pitch = _cameraPitch;
        foreach (Renderable renderable in instance.Renderables)
        {
            long renderableStart = profile?.Begin() ?? 0;
            if(_gpuBillboardsEnabled && renderable.GpuBillboard is {} gpu)
            {
                if(rebuild && !renderable.GpuUploaded)
                {
                    Upload(instance,renderable,gpu.BoundsVertices,QuadTriangles,QuadUv,gpu.NeutralColors);
                    renderable.GpuUploaded=true;
                }
                _gpuSkippedBuilds++;
                if (profile != null && renderableStart != 0)
                    profile.End("fx.build.gpu", renderableStart);
                continue;
            }
            bool wasVisible = renderable.Visible;
            var frame = renderable.Definition.SampleFrame(instance.Age, instance.Loop);
            renderable.Pose = frame.Pose;
            renderable.ParentTransform = frame.ParentTransform;
            renderable.Visible = frame.Pose.Visible;
            Matrix4x4 oldTransform = renderable.Transform;
            renderable.Transform = ObjectTransform(instance, renderable);
            bool uploaded = false;
            if (renderable.Sprite)
            {
                if (renderable.Particles != null)
                {
                    if (deltaTime > 0f) AdvanceParticles(renderable, deltaTime);
                    // The last particle's disappearance still needs one empty upload.
                    if (rebuild && ((renderable.Visible && renderable.Particles.Count > 0) ||
                        renderable.SpriteInstances!.Count > 0))
                    {
                        BuildParticleSpriteInstances(instance, renderable);
                        renderable.SpriteBatch!.Dirty = true;
                    }
                }
                else if (rebuild && (wasVisible != renderable.Visible ||
                    (renderable.Visible && (renderable.LastPose != renderable.Pose ||
                        oldTransform != renderable.Transform))))
                {
                    BuildBillboardSpriteInstance(instance, renderable);
                    renderable.SpriteBatch!.Dirty = true;
                }
            }
            else if (renderable.Trail is {} history && renderable.Definition.Trail is {} trail)
            {
                bool emitting = renderable.Pose.Visible && frame.LocalTime >= trail.Start &&
                    (trail.Duration < 0 || frame.LocalTime < trail.Start + trail.Duration);
                history.Tick(deltaTime, emitting, renderable.Transform, instance.Origin, renderable.Pose.Color);
                renderable.Visible |= history.Samples.Count > 0;
                if (rebuild && (renderable.Visible || renderable.Vertices == null))
                { BuildTrailMesh(instance, renderable, trail.Capacity); uploaded = true; }
            }
            else if (renderable.Particles != null)
            {
                if (deltaTime > 0f) AdvanceParticles(renderable, deltaTime);
                if (rebuild && (renderable.Pose.Visible || renderable.Vertices == null))
                {
                    BuildParticleMesh(instance, renderable, right, up);
                    uploaded = true;
                }
            }
            else if (rebuild && (renderable.Pose.Visible || renderable.Vertices == null) &&
                (renderable.Vertices == null || oldTransform != renderable.Transform || renderable.LastPose != renderable.Pose ||
                 (renderable.Definition.Kind == Pal4EffectObjectKind.Billboard &&
                 (float.IsNaN(renderable.LastYaw) ||
                 MathF.Abs(MathF.IEEERemainder(yaw - renderable.LastYaw, 360f)) > 0.5f ||
                 MathF.Abs(pitch - renderable.LastPitch) > 0.5f))))
            {
                if (renderable.Clump != null) BuildClumpMesh(instance, renderable);
                else if (renderable.Definition.Kind == Pal4EffectObjectKind.Cylinder)
                    BuildCylinderMesh(instance, renderable);
                else BuildBillboardMesh(instance, renderable, right, up);
                uploaded = true;
            }
            if (rebuild)
            {
                if (renderable.Batch is { } batch && (renderable.LastPose == null || wasVisible != renderable.Visible))
                    batch.Dirty = true;
                renderable.LastPose = renderable.Pose;
                // Compare camera motion with the last uploaded geometry, so
                // many small camera steps cannot leave billboards stale.
                if (uploaded)
                {
                    renderable.LastYaw = yaw;
                    renderable.LastPitch = pitch;
                }
            }
            if (profile != null && renderableStart != 0)
                profile.End("fx.build." + KindLabel(renderable), renderableStart);
        }
    }

    private static FVector3f ToFVector3f(FVector value) =>
        new((float)value.X, (float)value.Y, (float)value.Z);

    private void BuildBillboardSpriteInstance(Instance instance, Renderable renderable)
    {
        List<FPal4EffectSpriteInstance> instances = renderable.SpriteInstances!;
        instances.Clear();
        if (!renderable.Pose.Visible) return;
        Pal4EffectObject definition = renderable.Definition;
        float parentScale = Vector3.TransformNormal(Vector3.UnitX,
            renderable.ParentTransform).Length();
        float width = definition.Width * renderable.Pose.Scale.X * instance.Scale * parentScale;
        float height = definition.Height * renderable.Pose.Scale.Y * instance.Scale * parentScale;
        FVector center = ObjectPoint(instance, renderable, Vector3.Zero);
        instances.Add(new FPal4EffectSpriteInstance
        {
            Position = ToFVector3f(center),
            Size = new FVector2f(width, height),
            Rotation = renderable.Pose.Rotation.X * MathF.PI / 180f,
            Color = Color(renderable.Pose.Color),
        });
    }

    private void BuildParticleSpriteInstances(Instance instance, Renderable renderable)
    {
        List<FPal4EffectSpriteInstance> instances = renderable.SpriteInstances!;
        instances.Clear();
        if (!renderable.Pose.Visible) return;
        Pal4EffectObject definition = renderable.Definition;
        List<Particle> particles = renderable.Particles!;
        float parentScale = Vector3.TransformNormal(Vector3.UnitX,
            renderable.ParentTransform).Length();
        float scaleX = MathF.Abs(renderable.Pose.Scale.X) * instance.Scale * parentScale;
        float scaleY = MathF.Abs(renderable.Pose.Scale.Y) * instance.Scale * parentScale;
        foreach (Particle particle in particles)
        {
            float age = Math.Clamp(particle.Age / particle.Life, 0f, 1f);
            float width = (definition.SizeGradual
                ? float.Lerp(particle.StartX, particle.EndX, age) : particle.StartX) * scaleX;
            float height = (definition.SizeGradual
                ? float.Lerp(particle.StartY, particle.EndY, age) : particle.StartY) * scaleY;
            FVector center = ObjectPoint(instance, renderable, particle.Position);
            instances.Add(new FPal4EffectSpriteInstance
            {
                Position = ToFVector3f(center),
                Size = new FVector2f(width, height),
                Rotation = (particle.Rotation + particle.RotationSpeed * particle.Age) * MathF.PI / 180f,
                Color = Color(definition.ParticleColor(age)),
            });
        }
    }

    private void AdvanceParticles(Renderable renderable, float deltaTime)
    {
        Pal4EffectObject definition = renderable.Definition;
        int capacity = renderable.ParticleCapacity;
        // DecressTask lowers the allowed live-particle ceiling over time; the
        // existing particles are not removed, only new emission stops.
        int limit = renderable.Pose.EmissionLimit >= 1f
            ? capacity
            : (int)MathF.Floor(capacity * Math.Clamp(renderable.Pose.EmissionLimit, 0f, 1f));
        renderable.EmitTimer -= deltaTime;
        if (!renderable.Pose.Visible) renderable.EmitTimer = Math.Max(0, renderable.EmitTimer);
        if (renderable.EmitTimer <= 0f && renderable.Pose.Visible)
        {
            renderable.EmitTimer += definition.EmitGap;
            int count = definition.EmitCount;
            if (definition.EmitCountBias > 0)
            {
                count += _random.Next(-definition.EmitCountBias, definition.EmitCountBias + 1);
            }

            for (int i = 0; i < count && renderable.Particles!.Count < limit; i++)
            {
                renderable.Particles.Add(CreateParticle(definition, Vector3.Zero));
            }
        }

        List<Particle> particles = renderable.Particles!;
        Vector3 acceleration = definition.Force;
        bool keepAltitude = definition.KeepParticleAltitude;
        for (int i = particles.Count - 1; i >= 0; i--)
        {
            Particle particle = particles[i];
            particle.Age += deltaTime;
            if (particle.Age >= particle.Life)
            {
                particles.RemoveAt(i);
                continue;
            }

            Vector3 attraction = definition.GravityPosition - particle.Position;
            Vector3 gravity = attraction.LengthSquared() > 1e-6f
                ? Vector3.Normalize(attraction) * definition.Gravity : Vector3.Zero;
            particle.Velocity += (acceleration + gravity) * deltaTime;
            if (keepAltitude) particle.Velocity.Y = 0f;
            particle.Position += particle.Velocity * deltaTime;
        }
    }

    private Particle CreateParticle(Pal4EffectObject definition, Vector3 origin)
    {
        float angle = (float)(_random.NextDouble() * Math.PI * 2.0);
        float radius = MathF.Max(0f, definition.EmitRadius) *
                       MathF.Sqrt((float)_random.NextDouble());
        Vector3 position = origin + new Vector3(
            MathF.Cos(angle) * radius, definition.FlatCylinderEmitter ? 1f : 0f, MathF.Sin(angle) * radius);
        if (definition.BoxEmitter)
            position = origin + new Vector3(Range(-.5f, .5f) * definition.EmitBox.X,
                Range(-.5f, .5f) * definition.EmitBox.Y, Range(-.5f, .5f) * definition.EmitBox.Z);

        Vector3 direction = definition.InitDirection + new Vector3(
            Range(-definition.InitDirectionBias.X, definition.InitDirectionBias.X),
            Range(-definition.InitDirectionBias.Y, definition.InitDirectionBias.Y),
            Range(-definition.InitDirectionBias.Z, definition.InitDirectionBias.Z));
        if (direction.LengthSquared() < 1e-6f) direction = Vector3.UnitY;
        direction = Vector3.Normalize(direction);
        float speed = definition.InitVelocity +
                      Range(-definition.InitVelocityBias, definition.InitVelocityBias);
        float life = MathF.Max(0.1f, definition.Life +
            Range(-definition.LifeBias, definition.LifeBias));
        return new Particle
        {
            Position = position,
            Velocity = direction * speed,
            Life = life,
            StartX = MathF.Max(0f, definition.StartSizeX +
                Range(-definition.StartSizeBiasX, definition.StartSizeBiasX)),
            StartY = MathF.Max(0f, definition.StartSizeY +
                Range(-definition.StartSizeBiasY, definition.StartSizeBiasY)),
            EndX = MathF.Max(0f, definition.EndSizeX +
                Range(-definition.EndSizeBiasX, definition.EndSizeBiasX)),
            EndY = MathF.Max(0f, definition.EndSizeY +
                Range(-definition.EndSizeBiasY, definition.EndSizeBiasY)),
            Rotation = definition.StartRotation +
                       Range(-definition.RotationBias, definition.RotationBias),
            RotationSpeed = (definition.EndRotation - definition.StartRotation) / life,
        };
    }

    private static FLinearColor Color(Vector4 color)
    {
        static float Linear(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
        return new FLinearColor(Linear(color.X), Linear(color.Y), Linear(color.Z), color.W);
    }

    private static Matrix4x4 ObjectTransform(Instance instance, Renderable renderable)
        => Pal4EffectTransforms.Object(renderable.Definition, renderable.Pose, instance.Rotation, instance.Scale, renderable.ParentTransform);

    private static FVector ObjectPoint(Instance instance, Renderable renderable, Vector3 point)
    {
        Vector3 local = Vector3.Transform(point, renderable.Transform);
        return Pal4WorldView.ToUnreal(local.X, local.Y, local.Z);
    }

    private void Upload(Instance instance, Renderable renderable, FVector[] vertices,
        int[] triangles, FVector2D[] uv, FLinearColor[] colors)
    {
        renderable.Vertices = vertices;
        renderable.Triangles = triangles;
        renderable.Uv = uv;
        renderable.Colors = colors;
        renderable.Batch!.Dirty = true;
    }

    private void FlushSpriteBatches(Instance instance, Pal4TickProfile? profile = null)
    {
        if (instance.SpriteMesh is not { } mesh || !mesh.IsValid()) return;
        bool dirty = false;
        foreach (SpriteDrawBatch batch in instance.SpriteBatches)
            if (batch.Dirty) { dirty = true; break; }
        if (!dirty) return;
        long profileStart = profile?.Begin() ?? 0;

        instance.SpriteInstances.Clear();
        instance.SpriteBatchDescs.Clear();
        foreach (SpriteDrawBatch batch in instance.SpriteBatches)
        {
            int first = instance.SpriteInstances.Count;
            foreach (Renderable member in batch.Members)
            {
                if (member.SpriteInstances is { } list)
                    instance.SpriteInstances.AddRange(list);
            }
            int count = instance.SpriteInstances.Count - first;
            if (count > 0)
            {
                instance.SpriteBatchDescs.Add(new FPal4EffectSpriteBatchDesc
                {
                    FirstInstance = first,
                    NumInstances = count,
                    MaterialIndex = batch.MaterialIndex,
                    Flags = batch.Upright ? 1 : 0,
                });
            }
            batch.Dirty = false;
        }
        if (mesh.SetSpriteData(instance.SpriteInstances, instance.SpriteBatchDescs))
        {
            _spriteUpdates++;
            _spriteInstancesSubmitted += instance.SpriteInstances.Count;
        }
        if (profile != null && profileStart != 0)
            profile.End("fx.submit.sprite", profileStart);
    }

    private static string KindLabel(Renderable renderable)
    {
        if (renderable.Sprite)
            return renderable.Particles != null ? "sprite-particle" : "sprite-billboard";
        if (renderable.Clump != null) return "clump";
        if (renderable.Trail != null) return "trail";
        return renderable.Definition.Kind switch
        {
            Pal4EffectObjectKind.Billboard => "billboard",
            Pal4EffectObjectKind.Particle => "particle",
            Pal4EffectObjectKind.Strip => "strip",
            Pal4EffectObjectKind.Cylinder => "cylinder",
            _ => "other",
        };
    }

    private static string SubmitLabel(DrawBatch batch)
    {
        if (batch.Members.Count == 0) return "empty";
        string label = KindLabel(batch.Members[0]);
        for (int i = 1; i < batch.Members.Count; i++)
            if (KindLabel(batch.Members[i]) != label) return "mixed";
        return label;
    }

    private void FlushBatch(Instance instance, DrawBatch batch, Pal4TickProfile? profile = null)
    {
        if (!batch.Dirty) return;
        batch.Dirty = false;
        long profileStart = profile?.Begin() ?? 0;
        bool visible = batch.Members.Any(r => r.Visible);
        if (visible)
        {
            if (batch.Members.Count == 1)
            {
                Renderable item = batch.Members[0];
                UploadBatch(instance, batch, item.Vertices!, item.Triangles!, item.Uv!, item.Colors!);
            }
            else
            {
                int vertices = 0, indices = 0;
                foreach (Renderable item in batch.Members)
                {
                    vertices += item.Vertices!.Length;
                    indices += item.Triangles!.Length;
                }
                bool topologyChanged = batch.Vertices?.Length != vertices || batch.Triangles?.Length != indices;
                if (topologyChanged)
                {
                    batch.Vertices = new FVector[vertices];
                    batch.Triangles = new int[indices];
                    batch.Uv = new FVector2D[vertices];
                    batch.Colors = new FLinearColor[vertices];
                }
                int vertexOffset = 0, indexOffset = 0;
                foreach (Renderable item in batch.Members)
                {
                    int count = item.Vertices!.Length;
                    if (item.Visible)
                    {
                        Array.Copy(item.Vertices, 0, batch.Vertices!, vertexOffset, count);
                        Array.Copy(item.Colors!, 0, batch.Colors!, vertexOffset, count);
                    }
                    else
                    {
                        Array.Clear(batch.Vertices!, vertexOffset, count);
                        Array.Clear(batch.Colors!, vertexOffset, count);
                    }
                    Array.Copy(item.Uv!, 0, batch.Uv!, vertexOffset, count);
                    if (topologyChanged)
                        for (int i = 0; i < item.Triangles!.Length; i++)
                            batch.Triangles![indexOffset + i] = item.Triangles[i] + vertexOffset;
                    vertexOffset += count;
                    indexOffset += item.Triangles!.Length;
                }
                UploadBatch(instance, batch, batch.Vertices!, batch.Triangles!, batch.Uv!, batch.Colors!);
            }
        }
        if (batch.UploadedVertices >= 0 && batch.Visible != visible)
        {
            instance.Mesh!.SetMeshSectionVisible(batch.Section, visible);
            _visibilityChanges++;
        }
        batch.Visible = visible;
        if (profile != null && profileStart != 0)
            profile.End("fx.submit." + SubmitLabel(batch), profileStart);
    }

    private void UploadBatch(Instance instance, DrawBatch batch, FVector[] vertices,
        int[] triangles, FVector2D[] uv, FLinearColor[] colors)
    {
        // A renderable owns one immutable topology. Recreating the section on
        // every animated frame rebuilds its scene proxy, collision and RHI buffers.
        if (batch.UploadedVertices == vertices.Length && batch.UploadedIndices == triangles.Length)
        {
            // EFT UVs/topology are immutable; preserve them in the native section.
            instance.Mesh!.UpdateMeshSection(batch.Section, vertices, Array.Empty<FVector>(),
                Array.Empty<FVector2D>(), Array.Empty<FVector2D>(), Array.Empty<FVector2D>(), Array.Empty<FVector2D>(),
                colors, Array.Empty<FProcMeshTangent>(), false);
            _meshUpdates++;
        }
        else
        {
            var gpu=batch.Members.Count==1?batch.Members[0].GpuBillboard:null;
            instance.Mesh!.CreateMeshSection(batch.Section, vertices, triangles, Array.Empty<FVector>(),
                uv, gpu?.Uv1??Array.Empty<FVector2D>(), gpu?.Uv2??Array.Empty<FVector2D>(), gpu?.Uv3??Array.Empty<FVector2D>(),
                colors, Array.Empty<FProcMeshTangent>(), false, false);
            batch.UploadedVertices = vertices.Length;
            batch.UploadedIndices = triangles.Length;
            _meshCreates++;
        }
        _verticesUploaded += vertices.Length;
    }

    private void BuildParticleMesh(Instance instance, Renderable renderable, FVector right, FVector up)
    {
        if (renderable.Definition.ParticleStrip)
        {
            BuildParticleStripMesh(instance, renderable, right, up);
            return;
        }

        if (renderable.Definition.ParticleAxisXZ)
        {
            // Original Axis_XZ billboards keep world Y as up and face the
            // camera horizontally (effect_visual_object.cpp property branch).
            FVector forward = new(
                right.Y * up.Z - right.Z * up.Y,
                right.Z * up.X - right.X * up.Z,
                right.X * up.Y - right.Y * up.X);
            float planarX = (float)forward.X, planarY = (float)forward.Y;
            float length = MathF.Sqrt(planarX * planarX + planarY * planarY);
            if (length > 1e-5f)
            {
                right = new FVector(-planarY / length, planarX / length, 0);
            }

            up = new FVector(0, 0, 1);
        }
        var particles = renderable.Particles!;
        var definition = renderable.Definition;
        int count = particles.Count;
        int capacity = renderable.ParticleCapacity;
        if (renderable.ParticleVertices == null)
        {
            renderable.ParticleVertices = new FVector[capacity * 4];
            renderable.ParticleUv = new FVector2D[capacity * 4];
            renderable.ParticleColors = new FLinearColor[capacity * 4];
            renderable.ParticleTriangles = new int[capacity * 6];
            for (int i = 0; i < capacity; i++)
            {
                int v = i * 4, t = i * 6;
                renderable.ParticleUv[v] = new(0, 0); renderable.ParticleUv[v + 1] = new(1, 0);
                renderable.ParticleUv[v + 2] = new(1, 1); renderable.ParticleUv[v + 3] = new(0, 1);
                renderable.ParticleTriangles[t] = v; renderable.ParticleTriangles[t + 1] = v + 1;
                renderable.ParticleTriangles[t + 2] = v + 2; renderable.ParticleTriangles[t + 3] = v;
                renderable.ParticleTriangles[t + 4] = v + 2; renderable.ParticleTriangles[t + 5] = v + 3;
            }
        }
        var vertices = renderable.ParticleVertices;
        var uv = renderable.ParticleUv!;
        var colors = renderable.ParticleColors!;
        var triangles = renderable.ParticleTriangles!;
        float parentScale = Vector3.TransformNormal(Vector3.UnitX, renderable.ParentTransform).Length();
        for (int i = 0; i < count; i++)
        {
            Particle particle = particles[i];
            float age = Math.Clamp(particle.Age / particle.Life, 0f, 1f);
            float x = definition.SizeGradual ? float.Lerp(particle.StartX, particle.EndX, age) : particle.StartX;
            float y = definition.SizeGradual ? float.Lerp(particle.StartY, particle.EndY, age) : particle.StartY;
            x *= MathF.Abs(renderable.Pose.Scale.X) * instance.Scale * parentScale * 0.5f;
            y *= MathF.Abs(renderable.Pose.Scale.Y) * instance.Scale * parentScale * 0.5f;
            float radians = (particle.Rotation + particle.RotationSpeed * particle.Age) * MathF.PI / 180f;
            FVector axisX = right * MathF.Cos(radians) + up * MathF.Sin(radians);
            FVector axisY = up * MathF.Cos(radians) - right * MathF.Sin(radians);
            FVector center = ObjectPoint(instance, renderable, particle.Position);
            Vector4 tint = definition.ParticleColor(age);
            FLinearColor color = Color(tint);
            int v = i * 4;
            vertices[v] = center - axisX * x - axisY * y;
            vertices[v + 1] = center + axisX * x - axisY * y;
            vertices[v + 2] = center + axisX * x + axisY * y;
            vertices[v + 3] = center - axisX * x + axisY * y;
            Array.Fill(colors, color, v, 4);
        }
        // Inactive slots remain degenerate and transparent. Live/dead count
        // changes now update data without reallocating the vertex/index buffers.
        if (count < renderable.LastParticleCount)
        {
            Array.Clear(vertices, count * 4, (renderable.LastParticleCount - count) * 4);
            Array.Clear(colors, count * 4, (renderable.LastParticleCount - count) * 4);
        }
        renderable.LastParticleCount = count;
        Upload(instance, renderable, vertices, triangles, uv, colors);
    }

    /// <summary>
    /// <c>Attr_Prt_Strip</c>: consecutive live particles form one camera-facing
    /// ribbon instead of independent quads. Rtk's PTank strip mode connects
    /// particles in emission order; the particle list keeps that order (new
    /// particles append, expired ones RemoveAt). One winding is enough because
    /// the effect materials are two-sided.
    /// </summary>
    private void BuildParticleStripMesh(Instance instance, Renderable renderable,
        FVector right, FVector up)
    {
        var particles = renderable.Particles!;
        var definition = renderable.Definition;
        int count = particles.Count;
        int capacity = renderable.ParticleCapacity;
        int segments = Math.Max(0, count - 1);
        if (renderable.ParticleVertices == null ||
            renderable.ParticleVertices.Length != capacity * 4)
        {
            renderable.ParticleVertices = new FVector[capacity * 4];
            renderable.ParticleUv = new FVector2D[capacity * 4];
            renderable.ParticleColors = new FLinearColor[capacity * 4];
            renderable.ParticleTriangles = new int[capacity * 6];
        }

        var vertices = renderable.ParticleVertices;
        var uv = renderable.ParticleUv!;
        var colors = renderable.ParticleColors!;
        var triangles = renderable.ParticleTriangles!;
        float parentScale = Vector3.TransformNormal(Vector3.UnitX, renderable.ParentTransform).Length();
        double forwardX = right.Y * up.Z - right.Z * up.Y;
        double forwardY = right.Z * up.X - right.X * up.Z;
        double forwardZ = right.X * up.Y - right.Y * up.X;

        for (int i = 0; i < segments; i++)
        {
            Particle first = particles[i], second = particles[i + 1];
            FVector p0 = ObjectPoint(instance, renderable, first.Position);
            FVector p1 = ObjectPoint(instance, renderable, second.Position);
            double tx = p1.X - p0.X, ty = p1.Y - p0.Y, tz = p1.Z - p0.Z;
            double sx = ty * forwardZ - tz * forwardY;
            double sy = tz * forwardX - tx * forwardZ;
            double sz = tx * forwardY - ty * forwardX;
            double length = Math.Sqrt(sx * sx + sy * sy + sz * sz);
            if (length < 1e-5)
            {
                sx = right.X; sy = right.Y; sz = right.Z; length = 1;
            }

            sx /= length; sy /= length; sz /= length;
            float age0 = Math.Clamp(first.Age / first.Life, 0f, 1f);
            float age1 = Math.Clamp(second.Age / second.Life, 0f, 1f);
            float width0 = (definition.SizeGradual
                ? float.Lerp(first.StartX, first.EndX, age0) : first.StartX) *
                MathF.Abs(renderable.Pose.Scale.X) * instance.Scale * parentScale * 0.5f;
            float width1 = (definition.SizeGradual
                ? float.Lerp(second.StartX, second.EndX, age1) : second.StartX) *
                MathF.Abs(renderable.Pose.Scale.X) * instance.Scale * parentScale * 0.5f;
            double half0 = width0 * 0.5, half1 = width1 * 0.5;
            int v = i * 4;
            vertices[v] = new FVector(p0.X - sx * half0, p0.Y - sy * half0, p0.Z - sz * half0);
            vertices[v + 1] = new FVector(p0.X + sx * half0, p0.Y + sy * half0, p0.Z + sz * half0);
            vertices[v + 2] = new FVector(p1.X + sx * half1, p1.Y + sy * half1, p1.Z + sz * half1);
            vertices[v + 3] = new FVector(p1.X - sx * half1, p1.Y - sy * half1, p1.Z - sz * half1);
            float v0 = count > 1 ? (float)i / (count - 1) : 0f;
            float v1 = count > 1 ? (float)(i + 1) / (count - 1) : 1f;
            uv[v] = new(0, v0); uv[v + 1] = new(1, v0);
            uv[v + 2] = new(1, v1); uv[v + 3] = new(0, v1);
            colors[v] = colors[v + 1] = Color(definition.ParticleColor(age0));
            colors[v + 2] = colors[v + 3] = Color(definition.ParticleColor(age1));
            int t = i * 6;
            triangles[t] = v; triangles[t + 1] = v + 1; triangles[t + 2] = v + 2;
            triangles[t + 3] = v; triangles[t + 4] = v + 2; triangles[t + 5] = v + 3;
        }

        int previous = renderable.LastParticleCount;
        if (segments < previous)
        {
            Array.Clear(vertices, segments * 4, (previous - segments) * 4);
            Array.Clear(colors, segments * 4, (previous - segments) * 4);
        }

        // Keep the index buffer length fixed so the procedural section is not
        // recreated whenever a particle is born/dies. Unused quads point at
        // three distinct, never-written (zero) vertices: zero area, no stray
        // geometry, and no "degenerate triangle with non-unique indices" hit.
        int indexCount = capacity * 6;
        int unusedVertex = segments * 4;
        for (int i = segments * 6; i < indexCount; i++)
            triangles[i] = unusedVertex + (i - segments * 6) % 3;

        renderable.LastParticleCount = segments;
        Upload(instance, renderable, vertices, triangles, uv, colors);
    }

    private void BuildTrailMesh(Instance instance, Renderable renderable, int capacity)
    {
        int slots = capacity + 1, vertexCount = slots * 4;
        bool initialize = renderable.Vertices == null || renderable.Vertices.Length != vertexCount;
        var vertices = initialize ? new FVector[vertexCount] : renderable.Vertices!;
        var colors = initialize ? new FLinearColor[vertexCount] : renderable.Colors!;
        var uv = initialize ? new FVector2D[vertexCount] : renderable.Uv!;
        var triangles = initialize ? new int[slots * 6] : renderable.Triangles!;
        if (initialize)
            for (int i = 0; i < slots; i++)
            {
                for (int k = 0; k < 4; k++) uv[i * 4 + k] = QuadUv[k];
                for (int k = 0; k < 6; k++) triangles[i * 6 + k] = i * 4 + QuadTriangles[k];
            }
        Array.Clear(vertices); Array.Clear(colors);
        float x = renderable.Definition.Width * .5f, y = renderable.Definition.Height * .5f;
        void WriteQuad(int slot, Matrix4x4 transform, Vector3 origin, Vector4 tint)
        {
            int first = slot * 4;
            Vector3 relative = origin - instance.Origin;
            FLinearColor color = Color(tint);
            for (int k = 0; k < 4; k++)
            {
                Vector3 corner = new(k is 0 or 3 ? -x : x, k < 2 ? -y : y, 0);
                Vector3 point = Vector3.Transform(corner, transform) + relative;
                vertices[first + k] = Pal4WorldView.ToUnreal(point.X, point.Y, point.Z);
                colors[first + k] = color;
            }
        }
        if (renderable.Pose.Visible) WriteQuad(0, renderable.Transform, instance.Origin, renderable.Pose.Color);
        var samples = renderable.Trail!.Samples;
        for (int i = 0; i < samples.Count; i++)
            WriteQuad(i + 1, samples[i].Transform, samples[i].Origin, samples[i].Color);
        Upload(instance, renderable, vertices, triangles, uv, colors);
    }

    private void BuildBillboardMesh(Instance instance, Renderable renderable, FVector right, FVector up)
    {
        var definition = renderable.Definition;
        float x = definition.Width * 0.5f, y = definition.Height * 0.5f;
        FVector[] vertices = renderable.Vertices is { Length: 4 } previous ? previous : new FVector[4];
        if (definition.Kind == Pal4EffectObjectKind.Billboard)
        {
            if (definition.UprightBillboard) up = new FVector(0, 0, 1);
            FVector center = ObjectPoint(instance, renderable, Vector3.Zero);
            float parentScale = Vector3.TransformNormal(Vector3.UnitX, renderable.ParentTransform).Length();
            x *= renderable.Pose.Scale.X * instance.Scale * parentScale;
            y *= renderable.Pose.Scale.Y * instance.Scale * parentScale;
            // Native BillBordObject stores its screen-plane roll in X. H_065's
            // +100 X track leaves the captured camera normal unchanged.
            float angle = renderable.Pose.Rotation.X * MathF.PI / 180f;
            FVector axisX = right * MathF.Cos(angle) + up * MathF.Sin(angle);
            FVector axisY = up * MathF.Cos(angle) - right * MathF.Sin(angle);
            vertices[0] = center - axisX * x - axisY * y;
            vertices[1] = center + axisX * x - axisY * y;
            vertices[2] = center + axisX * x + axisY * y;
            vertices[3] = center - axisX * x + axisY * y;
        }
        else
        {
            // A strip is an authored plane, not always a camera-facing card.
            // In H_121 its X=90 rotation places the ring on the ground.
            vertices[0] = ObjectPoint(instance, renderable, new(-x, -y, 0));
            vertices[1] = ObjectPoint(instance, renderable, new(x, -y, 0));
            vertices[2] = ObjectPoint(instance, renderable, new(x, y, 0));
            vertices[3] = ObjectPoint(instance, renderable, new(-x, y, 0));
        }
        var colors = renderable.Colors is { Length: 4 } oldColors ? oldColors : new FLinearColor[4];
        Array.Fill(colors, Color(renderable.Pose.Color));
        Upload(instance, renderable, vertices, QuadTriangles, QuadUv, colors);
    }

    private void BuildCylinderMesh(Instance instance, Renderable renderable)
    {
        var definition = renderable.Definition;
        int segments = Math.Clamp(definition.BorderCount, 3, 64);
        int vertexCount = (segments + 1) * 2;
        var vertices = renderable.Vertices is { } oldVertices && oldVertices.Length == vertexCount ? oldVertices : new FVector[vertexCount];
        var uv = renderable.Uv is { } oldUv && oldUv.Length == vertexCount ? oldUv : new FVector2D[vertexCount];
        var colors = renderable.Colors is { } oldColors && oldColors.Length == vertexCount ? oldColors : new FLinearColor[vertexCount];
        var triangles = renderable.Triangles is { } oldTriangles && oldTriangles.Length == segments * 6 ? oldTriangles : new int[segments * 6];
        Array.Fill(colors, Color(renderable.Pose.Color));
        for (int i = 0; i <= segments; i++)
        {
            float angle = i * MathF.Tau / segments;
            float cos = MathF.Cos(angle), sin = MathF.Sin(angle);
            int v = i * 2;
            vertices[v] = ObjectPoint(instance, renderable,
                new(cos * definition.BottomRadius, 0, sin * definition.BottomRadius));
            vertices[v + 1] = ObjectPoint(instance, renderable,
                new(cos * definition.TopRadius, definition.CylinderHeight, sin * definition.TopRadius));
            uv[v] = new FVector2D((float)i / segments, definition.FlipUv ? 1 : 0);
            uv[v + 1] = new FVector2D((float)i / segments, definition.FlipUv ? 0 : 1);
            if (i == segments) continue;
            int t = i * 6;
            triangles[t] = v; triangles[t + 1] = v + 1; triangles[t + 2] = v + 3;
            triangles[t + 3] = v; triangles[t + 4] = v + 3; triangles[t + 5] = v + 2;
        }
        Upload(instance, renderable, vertices, triangles, uv, colors);
    }

    private void BuildClumpMesh(Instance instance, Renderable renderable)
    {
        var part = renderable.Clump!;
        int vertexCount = part.Vertices.Count;
        var vertices = renderable.Vertices is { } oldVertices && oldVertices.Length == vertexCount ? oldVertices : new FVector[vertexCount];
        var uv = renderable.Uv is { } oldUv && oldUv.Length == vertexCount ? oldUv : new FVector2D[vertexCount];
        var colors = renderable.Colors is { } oldColors && oldColors.Length == vertexCount ? oldColors : new FLinearColor[vertexCount];
        Array.Fill(colors, Color(renderable.Pose.Color));
        for (int i = 0; i < vertices.Length; i++)
        {
            var vertex = part.Vertices[i];
            vertices[i] = ObjectPoint(instance, renderable, new Vector3(vertex.Position.X, vertex.Position.Y, vertex.Position.Z));
            if (renderable.Uv == null) uv[i] = new FVector2D(vertex.Uv0.X, vertex.Uv0.Y);
        }
        Upload(instance, renderable, vertices, renderable.Triangles ?? part.Indices.ToArray(), uv, colors);
    }

    private void RefreshCameraBasis()
    {
        APlayerCameraManager? camera = UGameplayStatics.GetPlayerCameraManager(0);
        double yaw = camera?.CameraRotation.Yaw ?? 0.0;
        _cameraYaw = (float)yaw;
        _cameraPitch = (float)(camera?.CameraRotation.Pitch ?? 0.0);
        double radians = yaw * Math.PI / 180.0;
        double pitch = _cameraPitch * Math.PI / 180.0;
        _cameraRight = new FVector(-Math.Sin(radians), Math.Cos(radians), 0);
        _cameraUp = new FVector(-Math.Sin(pitch) * Math.Cos(radians),
            -Math.Sin(pitch) * Math.Sin(radians), Math.Cos(pitch));
    }

    private float Range(float minimum, float maximum) =>
        minimum + (float)_random.NextDouble() * (maximum - minimum);

    private static int ParameterInt(GobPlacement gob, string key, int fallback)
    {
        if (gob.Parameters != null &&
            gob.Parameters.TryGetValue(key, out object? value))
        {
            return value switch
            {
                int number => number,
                float number => (int)number,
                _ => fallback,
            };
        }

        return fallback;
    }

    private void Clear()
    {
        foreach (Instance instance in _instances)
        {
            DestroyInstance(instance);
        }

        _instances.Clear();
    }

    private void DestroyInstance(Instance instance)
    {
        if (_stopSound != null)
        {
            foreach (int handle in instance.SoundHandles)
            {
                if (handle != 0) _stopSound(handle);
            }
        }

        Array.Clear(instance.SoundHandles, 0, instance.SoundHandles.Length);

        if (instance.Mesh is { } mesh && mesh.IsValid())
        {
            mesh.DestroyComponent(_owner);
        }
        if (instance.SpriteMesh is { } spriteMesh && spriteMesh.IsValid())
        {
            spriteMesh.DestroyComponent(_owner);
        }

        instance.Mesh = null;
        instance.SpriteMesh = null;
        // GPU MIDs are owned by the component/renderable and leave with this
        // instance. CPU materials remain shared through the view-level cache.
        instance.Renderables.Clear();
        foreach (DrawBatch batch in instance.Batches) batch.Members.Clear();
        instance.Batches.Clear();
        foreach (SpriteDrawBatch batch in instance.SpriteBatches) batch.Members.Clear();
        instance.SpriteBatches.Clear();
        instance.SpriteBatchesByMaterial.Clear();
        instance.SpriteInstances.Clear();
        instance.SpriteBatchDescs.Clear();
        instance.AdditiveBatches.Clear();
    }

    public void Dispose()
    {
        Clear();
        _placements.Clear();
        foreach (UTexture2D texture in _ownedTextures)
        {
            if (texture.IsValid()) UPal3AssetHelper.ReleaseTransientAsset(texture);
        }

        _ownedTextures.Clear();
        _textures.Clear();
        _materials.Clear();
        _gpuMaterialParent = null;
        _library.Dispose();
    }
}
