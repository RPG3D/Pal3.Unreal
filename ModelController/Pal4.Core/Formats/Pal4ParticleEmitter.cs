namespace Pal4.Core.Formats;

using System;
using System.Numerics;

/// <summary>Local-space EFT output shared by instanced sprites, quads and strips.</summary>
public readonly record struct Pal4ParticleSample(Vector3 Position, Vector2 Size, float Radians, Vector4 Color);

public sealed class Pal4ParticleEmitter
{
    private struct Particle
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

    private readonly Pal4EffectObject _definition;
    private readonly Random _random;
    private readonly Particle[] _particles;
    private float _emitTimer;

    public int Count { get; private set; }
    public int Capacity => _particles.Length;

    public Pal4ParticleEmitter(Pal4EffectObject definition, int capacity, Random random)
    {
        _definition = definition;
        _random = random;
        _particles = new Particle[capacity];
    }

    public Pal4ParticleSample this[int index]
    {
        get
        {
            if ((uint)index >= Count) throw new ArgumentOutOfRangeException(nameof(index));
            ref readonly var p = ref _particles[index];
            float age = Math.Clamp(p.Age / p.Life, 0, 1);
            float x = _definition.SizeGradual ? Pal.Compat.MathUtil.Lerp(p.StartX, p.EndX, age) : p.StartX;
            float y = _definition.SizeGradual ? Pal.Compat.MathUtil.Lerp(p.StartY, p.EndY, age) : p.StartY;
            return new(p.Position, new(x, y), (p.Rotation + p.RotationSpeed * p.Age) * MathF.PI / 180f,
                _definition.ParticleColor(age));
        }
    }

    // Weather moves its emitter with the player. Already spawned drops remain in world space.
    public void ShiftOrigin(Vector3 movement)
    {
        for (int i = 0; i < Count; i++) _particles[i].Position -= movement;
    }

    public void Prewarm(Pal4EffectPose pose)
    {
        int steps = (int)MathF.Ceiling(_definition.PreRenderTime / 0.05f);
        for (int i = 0; i < steps; ++i) Advance(pose, 0.05f);
    }

    public void Advance(Pal4EffectPose pose, float deltaTime)
    {
        if (!(deltaTime > 0) || !float.IsFinite(deltaTime)) return;
        var definition = _definition;
        int capacity = Capacity;
        // DecressTask lowers the allowed live-particle ceiling over time; the
        // existing particles are not removed, only new emission stops.
        int limit = pose.EmissionLimit >= 1f
            ? capacity
            : (int)MathF.Floor(capacity * Math.Clamp(pose.EmissionLimit, 0f, 1f));
        _emitTimer -= deltaTime;
        if (!pose.Visible) _emitTimer = Math.Max(0, _emitTimer);
        if (_emitTimer <= 0f && pose.Visible)
        {
            _emitTimer += definition.EmitGap;
            int count = definition.EmitCount;
            if (definition.EmitCountBias > 0)
            {
                count += _random.Next(-definition.EmitCountBias, definition.EmitCountBias + 1);
            }

            for (int i = 0; i < count && Count < limit; i++)
            {
                _particles[Count++] = CreateParticle(definition);
            }
        }

        // Compact in spawn order so a strip remains connected and alpha order is stable.
        int live = 0;
        for (int i = 0; i < Count; ++i)
        {
            var particle = _particles[i];
            particle.Age += deltaTime;
            if (particle.Age >= particle.Life) continue;
            Vector3 attraction = definition.GravityPosition - particle.Position;
            Vector3 gravity = attraction.LengthSquared() > 1e-6f
                ? Vector3.Normalize(attraction) * definition.Gravity : Vector3.Zero;
            particle.Velocity += (definition.Force + gravity) * deltaTime;
            if (definition.KeepParticleAltitude) particle.Velocity.Y = 0;
            particle.Position += particle.Velocity * deltaTime;
            _particles[live++] = particle;
        }
        Count = live;
    }

    private float Range(float minimum, float maximum) =>
        minimum + (float)_random.NextDouble() * (maximum - minimum);

    private Particle CreateParticle(Pal4EffectObject definition)
    {
        float angle = (float)(_random.NextDouble() * Math.PI * 2.0);
        float radius = MathF.Max(0f, definition.EmitRadius) *
                       MathF.Sqrt((float)_random.NextDouble());
        Vector3 position = new Vector3(
            MathF.Cos(angle) * radius, definition.FlatCylinderEmitter ? 1f : 0f, MathF.Sin(angle) * radius);
        if (definition.BoxEmitter)
            position = new Vector3(Range(-.5f, .5f) * definition.EmitBox.X,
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
}
