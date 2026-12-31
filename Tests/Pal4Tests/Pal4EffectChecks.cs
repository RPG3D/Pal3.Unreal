using Pal4.Core.Archive;
using System.Numerics;
using Pal4.Core.Formats;

internal static class Pal4EffectChecks
{
    public static void Run(Action<bool, string> check)
    {
        CheckEmitter(check);
        string? root = Environment.GetEnvironmentVariable("PAL4_DATA_PATH");
        if (string.IsNullOrEmpty(root)) return;
        if (Directory.Exists(Path.Combine(root, "gamedata"))) root = Path.Combine(root, "gamedata");

        using var archive = Pal4CpkArchive.Open(Path.Combine(root, "Effect.cpk"));
        Pal4EffectDefinition? Load(string name)
        {
            Pal4CpkEntry? entry = archive.FindByPath($"script/{name}.eft") ?? archive.Find($"{name}.eft");
            return entry == null ? null : Pal4EffectDefinition.Parse(name, archive.ReadAllBytes(entry));
        }

        // Attr_Prt_AlphaBlend_off defaults to 0: native SetProperties writes
        // dst=ONE (additive). AlphaBlend_off=1 switches to dst=INVSRCALPHA.
        Pal4EffectDefinition? defaultBlend = Load("foot_2");
        check(defaultBlend?.Objects.Where(o => o.Kind == Pal4EffectObjectKind.Particle)
                .All(o => !o.AlphaBlend) == true,
            "Particles with AlphaBlend_off absent use additive blending");

        Pal4EffectDefinition? alpha = Load("H_B06_X02.1");
        check(alpha?.Objects.Any(o => o.Kind == Pal4EffectObjectKind.Particle && o.AlphaBlend) == true,
            "Particles with AlphaBlend_off=1 use standard alpha blending");

        // Billboards/strips/cylinders default to Attr_Auto_AlphaBlend=1,
        // which the native render state maps to dst=ONE (additive).
        Pal4EffectDefinition? billboard = Load("H_006");
        check(billboard?.Objects.Where(o => o.Kind == Pal4EffectObjectKind.Billboard)
                .All(o => !o.AlphaBlend) == true,
            "Billboards default to additive blending when Auto_AlphaBlend is absent");

        // DecressTask lowers (or raises, with Incress=1) the live-particle
        // ceiling over Attr_Task_Decress_Time. Find a real authored instance.
        bool decressChecked = false;
        bool preRenderChecked = false;
        bool axisXzChecked = false;
        bool renderLastChecked = false;
        bool stripChecked = false;
        bool pointChecked = false;
        bool facePointChecked = false;
        bool soundChecked = false;
        bool soundLoopChecked = false;
        bool soundDelayChecked = false;
        foreach (Pal4CpkEntry entry in archive.Entries)
        {
            if (!entry.IsFile || entry.IsDeleted ||
                !entry.FullPath.EndsWith(".eft", StringComparison.OrdinalIgnoreCase)) continue;
            Pal4EffectDefinition? definition;
            try { definition = Pal4EffectDefinition.Parse(Path.GetFileNameWithoutExtension(entry.FullPath), archive.ReadAllBytes(entry)); }
            catch (Exception) { continue; }
            if (definition == null) continue;

            if (!decressChecked)
            {
                Pal4EffectObject? particle = definition.Objects.FirstOrDefault(o => o.Kind == Pal4EffectObjectKind.Particle);
                Pal4EffectTask? task = particle?.Tasks.FirstOrDefault(t => t.Kind == "DecressTask" && t.DecressEnabled);
                if (particle != null && task != null)
                {
                    float early = particle.Sample(task.Start + 0.001f, false).EmissionLimit;
                    float late = particle.Sample(task.Start + task.DecressTime, false).EmissionLimit;
                    check(task.DecressIncrease ? late >= early : late < early,
                        $"DecressTask ramps the emission ceiling in {definition.Name}");
                    decressChecked = true;
                }
            }

            if (!preRenderChecked)
            {
                Pal4EffectObject? particle = definition.Objects.FirstOrDefault(o =>
                    o.Kind == Pal4EffectObjectKind.Particle && o.PreRenderTime > 0f);
                if (particle != null)
                {
                    check(particle.PreRenderTime > 0f,
                        $"PreRender_Time is parsed for {definition.Name}");
                    preRenderChecked = true;
                }
            }

            if (!axisXzChecked &&
                definition.Objects.Any(o => o.Kind == Pal4EffectObjectKind.Particle && o.ParticleAxisXZ))
            {
                check(true, $"Particle Axis_XZ flag is parsed for {definition.Name}");
                axisXzChecked = true;
            }

            if (!renderLastChecked && definition.Objects.Any(o =>
                    o.Kind is Pal4EffectObjectKind.Billboard or Pal4EffectObjectKind.Strip
                        or Pal4EffectObjectKind.Cylinder && !o.RenderLast))
            {
                check(true, $"Render_Last=0 is parsed for {definition.Name}");
                renderLastChecked = true;
            }

            if (!stripChecked && definition.Objects.Any(o =>
                    o.Kind == Pal4EffectObjectKind.Particle && o.ParticleStrip))
            {
                check(true, $"Particle Prt_Strip is parsed for {definition.Name}");
                stripChecked = true;
            }

            if (!pointChecked && definition.Objects.Any(o =>
                    o.Kind == Pal4EffectObjectKind.Particle && o.ParticlePoint))
            {
                check(true, $"Particle Is_Point is parsed for {definition.Name}");
                pointChecked = true;
            }

            if (!facePointChecked && definition.Objects.Any(o =>
                    o.Kind == Pal4EffectObjectKind.Particle && o.ParticleFacePoint))
            {
                check(true, $"Particle Axis_FacePoint is parsed for {definition.Name}");
                facePointChecked = true;
            }

            if (!soundChecked && definition.Sounds.Count > 0 &&
                definition.Sounds.All(s => s.File.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)))
            {
                check(true, $"Sound3DObject is parsed for {definition.Name}");
                soundChecked = true;
            }

            if (!soundLoopChecked && definition.Sounds.Any(s => s.Loop))
            {
                check(true, $"PlaySound3DTask loop>0 is parsed for {definition.Name}");
                soundLoopChecked = true;
            }

            if (!soundDelayChecked && definition.Sounds.Any(s => s.PlayTime > 0.5f))
            {
                check(true, $"PlaySound3DTask Wait_Time is parsed for {definition.Name}");
                soundDelayChecked = true;
            }

            if (decressChecked && preRenderChecked && axisXzChecked && renderLastChecked &&
                stripChecked && pointChecked && facePointChecked && soundChecked &&
                soundLoopChecked && soundDelayChecked) break;
        }
        check(decressChecked, "A shipped effect exercises DecressTask");
        check(preRenderChecked, "A shipped effect exercises PreRender_Time");
        check(axisXzChecked, "A shipped effect exercises particle Axis_XZ");
        check(renderLastChecked, "A shipped effect sets Render_Last=0");
        check(stripChecked, "A shipped effect exercises particle Prt_Strip");
        check(pointChecked, "A shipped effect exercises particle Is_Point");
        check(facePointChecked, "A shipped effect exercises particle Axis_FacePoint");
        check(soundChecked, "A shipped effect carries Sound3DObject");
        check(soundLoopChecked, "A shipped effect exercises PlaySound3DTask loop");
        check(soundDelayChecked, "A shipped effect delays PlaySound3DTask");
    }

    private static void CheckEmitter(Action<bool, string> check)
    {
        var definition = new Pal4EffectObject
        {
            EmitGap = .1f, EmitCount = 4, Life = 1, StartSizeX = 2, EndSizeX = 6,
            StartSizeY = 8, EndSizeY = 4, EndRotation = 180, InitVelocity = 2,
            Force = new(0, -2, 0), PreRenderTime = .1f
        };
        var pose = new Pal4EffectPose(default, default, Vector3.One, Vector4.One, true, .5f);
        var emitter = new Pal4ParticleEmitter(definition, 6, new Random(17));
        emitter.Advance(pose, .5f);
        var sample = emitter[0];
        check(emitter.Count == 3 && sample.Size == new Vector2(4, 6) &&
              sample.Position == new Vector3(0, .5f, 0) && Math.Abs(sample.Radians - MathF.PI / 2) < .001f &&
              sample.Color == definition.ParticleColor(.5f), "EFT count, semi-implicit motion, size, spin and tint");
        emitter.ShiftOrigin(new(10, 0, 0));
        emitter.Advance(pose with { EmissionLimit = 0 }, .1f);
        check(emitter.Count == 3 && emitter[0].Position.X == -10, "weather shift and emission gate preserve live drops");
        emitter.Advance(pose with { Visible = false }, .5f);
        check(emitter.Count == 0, "invisible particles expire");
        emitter.Prewarm(pose);
        check(emitter.Count == 3, "prewarm honours capacity");
        var spray = new Pal4EffectObject { EmitCount = 2, EmitGap = .1f, Life = .3f,
            EmitBox = new(1, 2, 3), BoxEmitter = true, InitVelocity = 0, Force = default };
        var a = new Pal4ParticleEmitter(spray, 5, new Random(7));
        var b = new Pal4ParticleEmitter(spray, 5, new Random(7));
        var partial = pose with { EmissionLimit = .65f };
        for (int i = 0; i < 2; ++i) { a.Advance(partial, .1f); b.Advance(partial, .1f); }
        check(a[0] == b[0] && a[1] == b[1] && a[0] != a[1], "seeded EFT replay");
        // 2 spawns + 1 limited spawn + 2 spawns - 2 expired. The second wave now leads the strip.
        var survivor = a[2].Position;
        a.Advance(pose with { EmissionLimit = 1 }, .1f);
        check(a.Count == 3 && a[0].Position == survivor, "particle expiration preserves strip order");
    }
}
