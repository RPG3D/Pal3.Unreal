namespace Pal4.Core.Formats;

using System;
using System.Collections.Generic;
using System.Numerics;

public readonly record struct Pal4EffectTrailSample(Matrix4x4 Transform, Vector3 Origin, Vector4 Color);

/// <summary>Bounded RumpShahdowTask history. Each sample keeps its old world
/// pose while the source continues orbiting. No transport or rendering API.</summary>
public sealed class Pal4EffectTrailBuffer(Pal4EffectTrail settings)
{
    private readonly List<Pal4EffectTrailSample> _samples = new(settings.Capacity);
    private float _timer;
    private Pal4EffectTrailSample? _previous;
    public IReadOnlyList<Pal4EffectTrailSample> Samples => _samples;

    public void Tick(float delta, bool emit, Matrix4x4 transform, Vector3 origin, Vector4 color)
    {
        // D3D9 retains a sample's hue and attenuates its existing alpha.
        // The life/sample-rate ratio is fitted to H_065's adjacent captured
        // frames: 24/10 gives ~4% loss per 60 Hz update, independent of FPS.
        float fade = MathF.Exp(-Math.Max(0, delta) * settings.Fps / settings.Life);
        for (int i = _samples.Count - 1; i >= 0; i--)
        {
            var sample = _samples[i];
            Vector4 faded = sample.Color; faded.W *= fade;
            if (faded.W < .5f / 255f) _samples.RemoveAt(i);
            else _samples[i] = sample with { Color = faded };
        }
        if (!emit) { _timer = 0; _previous = null; return; }
        _timer -= Math.Max(0, delta);
        if (_timer <= 0)
        {
            _timer = 1 / settings.Fps;
            // Native trail heads lag the current orbit by one update; avoid
            // drawing a duplicate of the current head on emission frames.
            if (_previous is {} previous)
            {
                if (_samples.Count == settings.Capacity) _samples.RemoveAt(_samples.Count - 1);
                _samples.Insert(0, previous);
            }
        }
        _previous = new(transform, origin, color);
    }
}
