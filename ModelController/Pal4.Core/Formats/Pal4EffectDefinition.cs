namespace Pal4.Core.Formats
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Numerics;

    public enum Pal4EffectObjectKind
    {
        Particle,
        Billboard,
        Strip,
        Cylinder,
        Clump,
    }

    /// <summary>
    /// One renderable object inside a PAL4 <c>.eft</c> particle effect. The
    /// values come from the <c>Attr_*</c> properties of the object's
    /// <c>OxnList</c> block. Each object keeps its own transform, colour and
    /// task track; nested EffectObjects retain their parent transform.
    /// </summary>
    public sealed class Pal4EffectObject
    {
        public Pal4EffectObjectKind Kind { get; init; }
        public string Texture { get; init; } = string.Empty;
        public string Model { get; init; } = string.Empty;
        public bool HasAlphaAnimation => VertexColor.A < 255 || System.Linq.Enumerable.Any(Tasks,
            t => t.Kind == "ChangeColorTask" && (t.Color.W < 1 || t.StartColor is { W: < 1 }));

        /// <summary>Offset from the effect origin, in PAL4 units.</summary>
        public Vector3 Offset { get; init; }
        public Vector3 Rotation { get; internal set; }
        public float Scale { get; init; } = 1f;

        /// <summary>Task RotateTask target around Y (degrees), e.g. 柳府 gate 200.</summary>
        public float SpinDegrees { get; init; }
        public string Label { get; internal set; } = string.Empty;
        public string InstancePath { get; internal set; } = string.Empty;
        internal float CycleSeconds { get; set; }
        public Vector3 ObjectScale { get; internal set; } = Vector3.One;
        public Matrix4x4 ParentTransform { get; internal set; } = Matrix4x4.Identity;
        private IReadOnlyList<Pal4EffectObject> _parents = Array.Empty<Pal4EffectObject>();
        private bool _hasParentTasks;
        internal IReadOnlyList<Pal4EffectObject> Parents
        {
            get => _parents;
            set
            {
                _parents = value; HasAnimatedParents = false; _hasParentTasks = false;
                for (int i = 0; i < value.Count; i++)
                    for (int t = 0; t < value[i].Tasks.Count; t++)
                    {
                        var task = value[i].Tasks[t];
                        _hasParentTasks = true;
                        // Immediate looping playback changes neither the
                        // parent transform nor the shader's persistent clock.
                        HasAnimatedParents |= !(task.Start == 0 &&
                            (task.Kind == "PlayEffectTask" && task.PlayLoop || task.Kind == "ShowobjTask"));
                    }
            }
        }
        public bool HasAnimatedParents { get; private set; }
        public Pal4EffectTrail? Trail { get; private set; }
        private IReadOnlyList<Pal4EffectTask> _tasks = Array.Empty<Pal4EffectTask>();
        internal float TaskEnd { get; private set; }
        internal bool HasHideTasks { get; private set; }
        internal bool HasShowTasks { get; private set; }
        internal bool HasPlayTasks { get; private set; }
        internal IReadOnlyList<Pal4EffectTask> Tasks
        {
            get => _tasks;
            set
            {
                TaskEnd = 0; HasHideTasks = false; HasShowTasks = false; HasPlayTasks = false; Trail = null;
                for (int i = 0; i < value.Count; i++)
                {
                    var task = value[i];
                    TaskEnd = Math.Max(TaskEnd, task.Start + Math.Max(0, task.Duration));
                    HasHideTasks |= task.Kind == "HideobjTask";
                    HasShowTasks |= task.Kind == "ShowobjTask";
                    HasPlayTasks |= task.Kind == "PlayEffectTask";
                    if (task.Kind == "RumpShahdowTask")
                        Trail = new(task.Start, task.Duration, task.ShadowFps, task.ShadowLife, task.ShadowCount);
                }
                _tasks = Pal4EffectAnimation.Bind(this, value);
            }
        }
        public Pal4EffectPose Sample(float time, bool loop) => SampleFrame(time, loop).Pose;

        public Pal4EffectFrame SampleFrame(float time, bool loop)
        {
            Matrix4x4 parentTransform = ParentTransform;
            bool visible = true;
            if (_hasParentTasks)
            {
                if (HasAnimatedParents) parentTransform = Matrix4x4.Identity;
                // Parent objects own their tracks and playback origin. The
                // child clock starts at PlayEffectTask, not scene creation.
                for (int i = 0; i < Parents.Count; i++)
                {
                    var parent = Parents[i];
                    float parentTime = Pal4EffectAnimation.LocalTime(parent, time, loop);
                    var parentPose = Pal4EffectAnimation.Sample(parent, parentTime, false);
                    visible &= parentPose.Visible;
                    if (HasAnimatedParents) parentTransform = Pal4EffectTransforms.Parent(parentPose) * parentTransform;
                    for (int t = 0; t < parent.Tasks.Count; t++)
                    {
                        var task = parent.Tasks[t];
                        if (task.Kind == "PlayEffectTask" && parentTime >= task.Start)
                        { time = parentTime - task.Start; loop = task.PlayLoop; }
                    }
                }
            }
            float local = Pal4EffectAnimation.LocalTime(this, time, loop);
            var pose = Pal4EffectAnimation.Sample(this, local, false);
            return new(pose with { Visible = pose.Visible && visible }, parentTransform, local);
        }

        // ---- particle emitter ------------------------------------------
        public int MaxParticles { get; init; } = 20;
        public float EmitGap { get; init; } = 0.1f;
        public int EmitCount { get; init; } = 1;
        public int EmitCountBias { get; init; }
        public float EmitRadius { get; init; }
        public bool BoxEmitter { get; init; }
        public bool FlatCylinderEmitter { get; init; }
        public bool KeepParticleAltitude => FlatCylinderEmitter && InitDirection.Y == 0f && InitDirectionBias.Y == 0f;
        public Vector3 EmitBox { get; init; }
        public bool AlphaBlend { get; init; }
        public bool AutoAlphaFade { get; init; }
        /// <summary>Seconds of particle simulation to run before the first visible frame.</summary>
        public float PreRenderTime { get; init; }
        public bool UprightBillboard { get; init; }
        /// <summary>Particle quad uses world Y as its up axis (Attr_Prt_Axis_XZ).</summary>
        public bool ParticleAxisXZ { get; init; }
        public float Life { get; init; } = 1f;
        public float LifeBias { get; init; }
        public Vector3 InitDirection { get; init; } = new(0, 1, 0);
        public Vector3 InitDirectionBias { get; init; }
        public float InitVelocity { get; init; } = 1f;
        public float InitVelocityBias { get; init; }
        public Vector3 Force { get; init; }
        public float Gravity { get; init; }
        public Vector3 GravityPosition { get; init; }
        public float StartSizeX { get; init; } = 1f;
        public float StartSizeY { get; init; } = 1f;
        public float StartSizeBiasX { get; init; }
        public float StartSizeBiasY { get; init; }
        public float EndSizeX { get; init; } = 1f;
        public float EndSizeY { get; init; } = 1f;
        public float EndSizeBiasX { get; init; }
        public float EndSizeBiasY { get; init; }
        public bool SizeGradual { get; init; } = true;
        public Color32 StartColor { get; init; } = new(255, 255, 255, 255);
        public Color32 StartColorBias { get; init; }
        public Color32 EndColor { get; init; } = new(255, 255, 255, 0);
        public Color32 EndColorBias { get; init; }
        public bool ColorGradual { get; init; } = true;
        public float StartRotation { get; init; }
        public float EndRotation { get; init; }
        public float RotationBias { get; init; }

        // ---- static geometry -------------------------------------------
        public float Width { get; init; } = 1f;
        public float Height { get; init; } = 1f;
        public float TopRadius { get; init; } = 1f;
        public float BottomRadius { get; init; } = 1f;
        public float CylinderHeight { get; init; } = 1f;
        public int BorderCount { get; init; } = 8;
        public bool FlipUv { get; init; }
        public Color32 VertexColor { get; init; } = new(255, 255, 255, 255);

        // ---- render queue ----------------------------------------------
        /// <summary><c>Attr_Render_Last</c> defaults to 1 on every visual kind.</summary>
        public bool RenderLast { get; init; } = true;
        /// <summary>Particle <c>Attr_Render_BeforeClump</c> draws ahead of clumps.</summary>
        public bool RenderBeforeClump { get; init; }

        // ---- particle shape --------------------------------------------
        /// <summary><c>Attr_Prt_Strip</c>: consecutive particles form a ribbon.</summary>
        public bool ParticleStrip { get; init; }
        /// <summary><c>Attr_Prt_Strip_Twice</c> (default 1) selects the native
        /// PTank frame-transform variant; parsed for parity, no extra geometry.</summary>
        public bool ParticleStripTwice { get; init; } = true;
        public bool ParticlePoint { get; init; }
        public bool ParticleFacePoint { get; init; }

        public Vector4 Tint
        {
            get
            {
                Color32 color = Kind == Pal4EffectObjectKind.Particle ? StartColor : VertexColor;
                return new Vector4(color.R / 255f, color.G / 255f, color.B / 255f, color.A / 255f);
            }
        }

        public Vector4 ParticleColor(float age)
        {
            age = Math.Clamp(age, 0, 1);
            var start = new Vector4(StartColor.R, StartColor.G, StartColor.B, StartColor.A) / 255f;
            var end = new Vector4(EndColor.R, EndColor.G, EndColor.B, EndColor.A) / 255f;
            var color = ColorGradual ? Vector4.Lerp(start, end, age) : start;
            // Alpha_AutoGradual is an extra envelope, in addition to Start/EndCol.
            // w_fog_L3 reaches alpha 20 at half life, not 40 (D3D9 vertex evidence).
            if (AutoAlphaFade) color.W *= 1 - age;
            return color;
        }
    }

    /// <summary>
    /// One <c>Sound3DObject</c> entry. The class name is historical: retail
    /// assets set <c>Attr_Sound3D_2D=0</c> and the native flag branch then takes
    /// the ordinary two-dimensional sample route; audio playback is not
    /// positional. A <c>PlaySound3DTask</c> on the same ObjectList index
    /// supplies the start time and repeat flag.
    /// </summary>
    public sealed class Pal4EffectSound
    {
        public string File { get; init; } = string.Empty;
        public bool Spatial { get; init; }
        public Vector3 Offset { get; init; }
        public float PlayTime { get; init; }
        public bool Loop { get; init; }
        public Matrix4x4 ParentTransform { get; init; } = Matrix4x4.Identity;
        public IReadOnlyList<Pal4EffectObject> Parents { get; init; } =
            Array.Empty<Pal4EffectObject>();
        public string InstancePath { get; init; } = string.Empty;
        /// <summary>Authored task loop length; 0 for a one-shot effect.</summary>
        public float CycleSeconds { get; init; }
    }

    /// <summary>A parsed PAL4 effect script (<c>script/*.eft</c>).</summary>
    public sealed class Pal4EffectDefinition
    {
        private Pal4EffectDefinition(string name, IReadOnlyList<Pal4EffectObject> objects,
            IReadOnlyList<Pal4EffectSound> sounds)
        {
            Name = name;
            Objects = objects;
            Sounds = sounds;
        }

        public string Name { get; }
        public IReadOnlyList<Pal4EffectObject> Objects { get; }
        public IReadOnlyList<Pal4EffectSound> Sounds { get; }

        /// <summary>Finite playback bound including nested start delays and
        /// fading trails. Persistent effects are owned by the caller's loop.</summary>
        public float Lifetime
        {
            get
            {
                float lifetime = 2f;
                foreach (Pal4EffectObject effectObject in Objects)
                {
                    float delay = 0;
                    foreach (var parent in effectObject.Parents)
                    {
                        float playStart = 0;
                        foreach (var task in parent.Tasks)
                        {
                            lifetime = MathF.Max(lifetime, delay + task.Start + MathF.Max(0, task.Duration));
                            if (task.Kind == "PlayEffectTask") playStart = MathF.Max(playStart, task.Start);
                        }
                        delay += playStart;
                    }
                    float localLifetime = 2;
                    if (effectObject.Kind == Pal4EffectObjectKind.Particle)
                    {
                        localLifetime = MathF.Max(localLifetime,
                            effectObject.Life + effectObject.LifeBias + 1f);
                    }
                    foreach (var task in effectObject.Tasks)
                        localLifetime = MathF.Max(localLifetime, task.Start + MathF.Max(0, task.Duration));
                    if (effectObject.Trail is { Duration: >= 0 } trail)
                        localLifetime = MathF.Max(localLifetime, trail.Start + trail.Duration +
                            trail.Life / trail.Fps * MathF.Log(510)); // Fade 1.0 below 0.5/255.
                    lifetime = MathF.Max(lifetime, delay + localLifetime);
                }

                // A delayed PlaySound3DTask must still fire; the sound owner
                // lives as long as the effect instance.
                foreach (Pal4EffectSound sound in Sounds)
                    lifetime = MathF.Max(lifetime, sound.PlayTime + 1f);

                return lifetime;
            }
        }

        public static Pal4EffectDefinition? Parse(string name, byte[] data)
        {
            if (data.Length == 0) return null;
            var objects = new List<Pal4EffectObject>();
            var sounds = new List<Pal4EffectSound>();
            foreach (var root in Pal4EffectNode.Read(data)) ReadEffect(root, Matrix4x4.Identity, objects, sounds);
            return objects.Count == 0 && sounds.Count == 0
                ? null : new Pal4EffectDefinition(name, objects, sounds);
        }

        private static void ReadEffect(Pal4EffectNode effect, Matrix4x4 parent,
            List<Pal4EffectObject> objects, List<Pal4EffectSound> sounds,
            string parentPath = "", IReadOnlyList<Pal4EffectObject>? parents = null)
        {
            var tracks = Pal4EffectAnimation.Read(effect);
            var list = effect.Child("OxnList");
            if (list == null) return;
            var references = effect.Child("ObjectList");
            float cycle = 0;
            bool infinite = false;
            foreach (var tasks in tracks.Values)
                foreach (var task in tasks)
                {
                    infinite |= task.Duration < 0;
                    cycle = MathF.Max(cycle, task.Start + MathF.Max(0, task.Duration));
                }
            if (infinite) cycle = 0;
            // OxnList is a definition pool. Render the ordered ObjectList:
            // ignore unused definitions, preserve repeated references.
            int count = references?.Children.Count ?? list.Children.Count;
            for (int index = 0; index < count; index++)
            {
                Pal4EffectNode? node = null;
                if (references == null) node = list.Children[index];
                else
                {
                    string label = references.Children[index].Text("ObjectId");
                    foreach (var definition in list.Children)
                        if (definition.Text("Attr_Label") == label) { node = definition; break; }
                }
                if (node == null) continue;
                string instancePath = parentPath + index + ":" + node.Text("Attr_Label");
                if (node.Name == "EffectObject")
                {
                    var track = new Pal4EffectObject {
                        Kind = Pal4EffectObjectKind.Clump,
                        Offset = node.Vector("Attr_EffectObject_Position_"),
                        Rotation = node.Vector("Attr_EffectObject_Rotate_"),
                        ObjectScale = node.Vector("Attr_EffectObject_Scale_", 1),
                        CycleSeconds = cycle,
                    };
                    var transform = Pal4EffectTransforms.Parent(new(track.Offset, track.Rotation,
                        track.ObjectScale, Vector4.One, true)) * parent;
                    if (tracks.TryGetValue(index, out var parentTasks)) track.Tasks = parentTasks;
                    var chain = new List<Pal4EffectObject>(parents ?? Array.Empty<Pal4EffectObject>()) { track };
                    foreach (var nested in node.Children)
                        ReadEffect(nested, transform, objects, sounds, instancePath + "/", chain);
                    continue;
                }
                var values = new Dictionary<string, AttributeValue>(StringComparer.Ordinal);
                foreach (var pair in node.Values)
                {
                    string key = pair.Key.StartsWith("Attr_", StringComparison.Ordinal) ? pair.Key[5..] : pair.Key;
                    values[key] = pair.Value switch
                    {
                        string text => new AttributeValue(text, 0, 0),
                        int value => new AttributeValue(null, value, value),
                        float value => new AttributeValue(null, 0, value),
                        _ => default,
                    };
                }
                string Text(string key) => values.TryGetValue(key, out var v) ? v.Text ?? "" : "";
                if (node.Name == "Sound3DObject")
                {
                    string file = Text("Sound3D_SoundFile");
                    if (file.Length > 0)
                    {
                        var offset = new Vector3(
                            Number(values, "Sound3D_SoundPos_x"),
                            Number(values, "Sound3D_SoundPos_y"),
                            Number(values, "Sound3D_SoundPos_z"));
                        bool spatial = Int(values, "Sound3D_2D", 0) != 0;
                        // A nested Sound3DObject starts at the parent's
                        // PlayEffectTask delay, exactly like the child object
                        // clock in SampleFrame.
                        float parentDelay = 0f;
                        if (parents != null)
                        {
                            foreach (Pal4EffectObject parentObject in parents)
                            {
                                foreach (Pal4EffectTask parentTask in parentObject.Tasks)
                                {
                                    if (parentTask.Kind == "PlayEffectTask")
                                        parentDelay += MathF.Max(0f, parentTask.Start);
                                }
                            }
                        }
                        bool added = false;
                        if (tracks.TryGetValue(index, out var soundTasks))
                        {
                            foreach (Pal4EffectTask task in soundTasks)
                            {
                                if (task.Kind != "PlaySound3DTask") continue;
                                sounds.Add(new Pal4EffectSound
                                {
                                    File = file, Spatial = spatial, Offset = offset,
                                    PlayTime = parentDelay + MathF.Max(0f, task.Start), Loop = task.SoundLoop,
                                    ParentTransform = parent, Parents = parents ?? Array.Empty<Pal4EffectObject>(),
                                    InstancePath = instancePath, CycleSeconds = cycle,
                                });
                                added = true;
                            }
                        }
                        if (!added)
                        {
                            sounds.Add(new Pal4EffectSound
                            {
                                File = file, Spatial = spatial, Offset = offset,
                                ParentTransform = parent, Parents = parents ?? Array.Empty<Pal4EffectObject>(),
                                InstancePath = instancePath, CycleSeconds = cycle,
                            });
                        }
                    }

                    continue;
                }

                Pal4EffectObject? obj = node.Name switch
                {
                    "RtkPrtStdAtomicObject" => BuildParticle(Text("Prt_Texture"), values, default, default, 1, 0),
                    "BillBordObject" => BuildBillboard(Text("BillBord_Texture"), values, default, default, 1, 0),
                    "CylinderObject" => BuildCylinder(Text("Cylinder_Texture"), values, default, default, 1, 0),
                    "StripObject" => BuildStrip(Text("Strip_Texture"), values, default, default, 1, 0, 0),
                    "ClumpObject" => new Pal4EffectObject {
                        Kind = Pal4EffectObjectKind.Clump, Model = Text("Clump_FileName"),
                        Offset = node.Vector("Attr_Clump_Position_"),
                        VertexColor = Color(values, "Clump_Color_", new Color32(255, 255, 255, 255)),
                        RenderLast = Int(values, "Render_Last", 1) != 0,
                    },
                    _ => null,
                };
                if (obj == null || (obj.Texture.Length == 0 && obj.Model.Length == 0)) continue;
                obj.Label = node.Text("Attr_Label");
                obj.InstancePath = instancePath;
                obj.CycleSeconds = cycle;
                obj.ParentTransform = parent;
                obj.Parents = parents ?? Array.Empty<Pal4EffectObject>();
                string prefix = obj.Kind switch
                {
                    Pal4EffectObjectKind.Particle => "Attr_Prt_Atomic_",
                    Pal4EffectObjectKind.Billboard => "Attr_BillBord_",
                    Pal4EffectObjectKind.Cylinder => "Attr_Cylinder_",
                    Pal4EffectObjectKind.Clump => "Attr_Clump_",
                    _ => "Attr_Strip_",
                };
                obj.ObjectScale = obj.Kind == Pal4EffectObjectKind.Billboard
                    ? new Vector3(node.Number(prefix + "Scale_Width", 1), node.Number(prefix + "Scale_Height", 1), 1)
                    : node.Vector(prefix + "Scale_", 1);
                obj.Rotation = node.Vector(prefix + "Rotate_");
                if (tracks.TryGetValue(index, out var objectTasks)) obj.Tasks = objectTasks;
                // Preserve every authored layer. Simulation particle limits live
                // in the renderer, not in the asset parser.
                objects.Add(obj);
            }
        }

        private static Pal4EffectObject BuildParticle(string texture,
            Dictionary<string, AttributeValue> values, Vector3 effectOffset,
            Vector3 effectRotation, float effectScale, float spin)
        {
            Vector3 offset = effectOffset + new Vector3(
                Number(values, "Prt_Atomic_Position_x"),
                Number(values, "Prt_Atomic_Position_y"),
                Number(values, "Prt_Atomic_Position_z"));
            string emitterType = TextValue(values, "Prt_EmitterType");
            // Rtk dimensions are X/Z/Y. A cylinder with both other sizes at
            // zero uses Size_y as the diameter of its horizontal emission disc.
            Vector3 emitterSize = new(Number(values, "Prt_Size_x"), Number(values, "Prt_Size_z"),
                Number(values, "Prt_Size_y"));
            bool flatCylinder = emitterType == "圆柱体" && emitterSize.X == 0f && emitterSize.Y == 0f && emitterSize.Z > 0f;

            return new Pal4EffectObject
            {
                Kind = Pal4EffectObjectKind.Particle,
                Texture = texture,
                Offset = offset,
                Rotation = effectRotation,
                Scale = effectScale,
                SpinDegrees = spin,
                MaxParticles = Math.Clamp(Int(values, "Prt_MaxPrt", 20), 1, 4096),
                EmitGap = MathF.Max(0, Number(values, "Prt_EmitGap", 0.1f)),
                EmitCount = Math.Clamp(Int(values, "Prt_PrtEmit", 1), 1, 100),
                EmitCountBias = Math.Clamp(Int(values, "Prt_PrtEmit_Bias", 0), 0, 50),
                EmitRadius = MathF.Max(0f, (flatCylinder ? emitterSize.Z : emitterSize.X) * 0.5f),
                BoxEmitter = emitterType == "长方体",
                FlatCylinderEmitter = flatCylinder,
                EmitBox = emitterSize,
                // The native bool is stored as "alpha blend" but its destination
                // factor is ONE, i.e. additive. Only AlphaBlend_off=1 selects
                // standard SRC_ALPHA/INV_SRC_ALPHA blending.
                AlphaBlend = Int(values, "Prt_AlphaBlend_off", 0) != 0,
                AutoAlphaFade = Int(values, "Prt_Alpha_AutoGradual", 0) != 0,
                ParticleAxisXZ = Int(values, "Prt_Axis_XZ", 0) != 0,
                ParticlePoint = Int(values, "Prt_Is_Point", 0) != 0,
                ParticleFacePoint = Int(values, "Prt_Axis_FacePoint", 0) != 0,
                ParticleStrip = Int(values, "Prt_Strip", 0) != 0,
                ParticleStripTwice = Int(values, "Prt_Strip_Twice", 1) != 0,
                RenderBeforeClump = Int(values, "Render_BeforeClump", 0) != 0,
                PreRenderTime = Math.Clamp(Number(values, "PreRender_Time", 0f), 0f, 10f),
                Life = MathF.Max(0.1f, Number(values, "Prt_PrtLife", 1f)),
                LifeBias = MathF.Abs(Number(values, "Prt_PrtLife_Bias", 0f)),
                InitDirection = new Vector3(
                    Number(values, "Prt_InitDir_x", 0f),
                    Number(values, "Prt_InitDir_y", 1f),
                    Number(values, "Prt_InitDir_z", 0f)),
                InitDirectionBias = new Vector3(
                    Number(values, "Prt_InitDir_Bias_x", 0f),
                    Number(values, "Prt_InitDir_Bias_y", 0f),
                    Number(values, "Prt_InitDir_Bias_z", 0f)),
                InitVelocity = Number(values, "Prt_InitVel", 1f),
                InitVelocityBias = MathF.Abs(Number(values, "Prt_initVel_Bias", 0f)),
                Force = new Vector3(
                    Number(values, "Prt_Force_x", 0f),
                    Number(values, "Prt_Force_y", 0f),
                    Number(values, "Prt_Force_z", 0f)),
                Gravity = Number(values, "Prt_Gravitate", 0f),
                GravityPosition = new Vector3(
                    Number(values, "Prt_Gravitate_Pos_x", 0f),
                    Number(values, "Prt_Gravitate_Pos_y", 0f),
                    Number(values, "Prt_Gravitate_Pos_z", 0f)),
                StartSizeX = Number(values, "Prt_StartSize_x", 1f),
                StartSizeY = Number(values, "Prt_StartSize_y", 1f),
                StartSizeBiasX = MathF.Abs(Number(values, "Prt_StartSizeBias_x", 0f)),
                StartSizeBiasY = MathF.Abs(Number(values, "Prt_StartSizeBias_y", 0f)),
                EndSizeX = Number(values, "Prt_EndSize_x", 1f),
                EndSizeY = Number(values, "Prt_EndSize_y", 1f),
                EndSizeBiasX = MathF.Abs(Number(values, "Prt_EndSizeBias_x", 0f)),
                EndSizeBiasY = MathF.Abs(Number(values, "Prt_EndSizeBias_y", 0f)),
                SizeGradual = Int(values, "Prt_SizeGradual", 1) != 0,
                StartColor = Color(values, "Prt_StartCol_", new Color32(255, 255, 255, 255)),
                StartColorBias = Color(values, "Prt_StartColBias_", default),
                EndColor = Color(values, "Prt_EndCol_", new Color32(255, 255, 255, 0)),
                EndColorBias = Color(values, "Prt_EndColBias_", default),
                ColorGradual = Int(values, "Prt_ColorGradual", 1) != 0,
                StartRotation = Number(values, "Prt_Start2DRotate", 0f),
                EndRotation = Number(values, "Prt_End2DRotate", 0f),
                RotationBias = MathF.Abs(Number(values, "Prt_Start2DRotateBias", 0f)),
            };
        }

        private static Pal4EffectObject BuildBillboard(string texture,
            Dictionary<string, AttributeValue> values, Vector3 effectOffset,
            Vector3 effectRotation, float effectScale, float spin)
        {
            Vector3 offset = effectOffset + new Vector3(
                Number(values, "BillBord_Position_x"),
                Number(values, "BillBord_Position_y"),
                Number(values, "BillBord_Position_z"));
            return new Pal4EffectObject
            {
                Kind = Pal4EffectObjectKind.Billboard,
                Texture = texture,
                Offset = offset,
                Rotation = effectRotation,
                Scale = effectScale,
                SpinDegrees = spin,
                Width = MathF.Max(1f, Number(values, "BillBord_Width", 1f)),
                Height = MathF.Max(1f, Number(values, "BillBord_Height", 1f)),
                // The document default is upright (Attr_BillBord_AxisBillbord=1).
                UprightBillboard = Int(values, "BillBord_AxisBillbord", 1) != 0,
                // Auto_AlphaBlend is the additive/dst=ONE switch; only an
                // explicit 0 uses standard source-alpha blending.
                AlphaBlend = Int(values, "Auto_AlphaBlend", 1) == 0,
                RenderLast = Int(values, "Render_Last", 1) != 0,
                VertexColor = Color(values, "BillBord_Color_", new Color32(255, 255, 255, 255)),
            };
        }

        private static Pal4EffectObject BuildCylinder(string texture,
            Dictionary<string, AttributeValue> values, Vector3 effectOffset,
            Vector3 effectRotation, float effectScale, float spin)
        {
            Vector3 offset = effectOffset + new Vector3(
                Number(values, "Cylinder_Position_x"),
                Number(values, "Cylinder_Position_y"),
                Number(values, "Cylinder_Position_z"));
            float scale = effectScale;

            return new Pal4EffectObject
            {
                Kind = Pal4EffectObjectKind.Cylinder,
                Texture = texture,
                Offset = offset,
                Rotation = effectRotation,
                Scale = scale,
                TopRadius = MathF.Max(0.1f, Number(values, "Cylinder_Top_Raidus", 1f)),
                BottomRadius = MathF.Max(0.1f, Number(values, "Cylinder_Bottom_Raidus", 1f)),
                CylinderHeight = MathF.Max(0.1f, Number(values, "Cylinder_Height", 1f)),
                BorderCount = Math.Clamp(Int(values, "Cylinder_BorderNumb", 8), 3, 32),
                FlipUv = Int(values, "Cylinder_FlipUV", 1) != 0,
                AlphaBlend = Int(values, "Auto_AlphaBlend", 1) == 0,
                RenderLast = Int(values, "Render_Last", 1) != 0,
                VertexColor = Color(values, "Cylinder_Vertex_Col_",
                    new Color32(255, 255, 255, 255)),
            };
        }

        private static Pal4EffectObject BuildStrip(string texture,
            Dictionary<string, AttributeValue> values, Vector3 effectOffset,
            Vector3 effectRotation, float effectScale, float spin, int index)
        {
            Vector3 offset = effectOffset + new Vector3(
                Number(values, "Strip_Position_x"),
                Number(values, "Strip_Position_y"),
                Number(values, "Strip_Position_z"));
            float width = Number(values, "Strip_Wdith", 1f);
            float height = Number(values, "Strip_Height", 1f);
            if (index > 0)
            {
                // Additional strip textures in one object are usually
                // layered beams; nudge them sideways so all stay visible.
                offset.X += (index & 1) == 0 ? 4f : -4f;
            }

            return new Pal4EffectObject
            {
                Kind = Pal4EffectObjectKind.Strip,
                Texture = texture,
                Offset = offset,
                Rotation = effectRotation,
                Scale = effectScale,
                SpinDegrees = spin,
                Width = MathF.Max(1f, width),
                Height = MathF.Max(1f, height),
                AlphaBlend = Int(values, "Auto_AlphaBlend", 1) == 0,
                RenderLast = Int(values, "Render_Last", 1) != 0,
                VertexColor = Color(values, "Strip_Vertex_Col_",
                    new Color32(255, 255, 255, 255)),
            };
        }

        private static string TextValue(Dictionary<string, AttributeValue> values, string key) =>
            values.TryGetValue(key, out var value) ? value.Text ?? string.Empty : string.Empty;

        private static float Number(Dictionary<string, AttributeValue> values, string key,
            float fallback = 0f)
        {
            return values.TryGetValue(key, out AttributeValue value) ? value.Number : fallback;
        }

        private static int Int(Dictionary<string, AttributeValue> values, string key,
            int fallback = 0)
        {
            return values.TryGetValue(key, out AttributeValue value) ? value.Integer : fallback;
        }

        private static Color32 Color(Dictionary<string, AttributeValue> values, string prefix,
            Color32 fallback)
        {
            int r = Int(values, prefix + "Red", -1);
            int g = Int(values, prefix + "Green", -1);
            int b = Int(values, prefix + "Blue", -1);
            int a = Int(values, prefix + "Alpha", -1);
            if (r < 0 && g < 0 && b < 0 && a < 0) return fallback;
            return new Color32(
                (byte)Math.Clamp(r < 0 ? fallback.R : r, 0, 255),
                (byte)Math.Clamp(g < 0 ? fallback.G : g, 0, 255),
                (byte)Math.Clamp(b < 0 ? fallback.B : b, 0, 255),
                (byte)Math.Clamp(a < 0 ? fallback.A : a, 0, 255));
        }

        private readonly record struct AttributeValue(string? Text, int Integer, float Number);

    }

    public readonly record struct Color32(byte R, byte G, byte B, byte A);
}
