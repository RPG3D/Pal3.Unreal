namespace Pal5.Core.Game
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Numerics;
    using Pal4.Core.Formats;
    using Pal5.Core.Formats;

    internal readonly record struct Pal5ActorVertex(Vector3 Position, Vector3 Normal, uint Indices, Vector4 Weights);

    public sealed class Pal5ActorSection
    {
        public DffMaterial Material { get; init; } = null!;
        public Pal5DffSurface Surface { get; init; }
        public Vector2[] Uv { get; init; } = [];
        public int[] Triangles { get; init; } = [];
        public Vector3[] Positions { get; init; } = [];
        public Vector3[] Normals { get; init; } = [];
        public bool IsSkinned => InverseBind.Length != 0;
        internal Matrix4x4[] InverseBind { get; init; } = [];
        internal int AttachmentFrame { get; init; } = -1;
        internal Pal5ActorVertex[] Vertices { get; init; } = [];
    }

    /// <summary>
    /// PAL5 actor model: one RenderWare clump with HAnim bones, skin plugin
    /// and ANM tracks. Skin matrices are indexed by each HAnim bone's
    /// <c>index</c> field (RenderWare's matrix slot); animation tracks follow
    /// the HAnim bone list order. A model can carry a different inverse-bind
    /// table per geometry, so each section keeps its own.
    /// </summary>
    public sealed partial class Pal5ActorModel
    {
        // Tang manor guard (retail model 510) faces -Z in bind space.
        // Resolve the asset rather than assuming IDs agree between editions.
        public static float YawOffsetDegrees(string path) =>
            path.EndsWith("NpcP5/tangjiazhen/010.dff", StringComparison.OrdinalIgnoreCase) ? 180f : 0f;

        private readonly DffFrame[] _frames;
        private readonly int[] _trackFrames;
        private readonly int[] _indexToFrame;
        private readonly Matrix4x4[] _bindLocals;
        private readonly Matrix4x4[] _local;
        private readonly Matrix4x4[] _world;
        private readonly int[] _frameOrder;
        private readonly List<Pal5ActorSection> _sections;
        private readonly List<Matrix4x4[]> _skins;

        private Pal5ActorModel(DffFrame[] frames, int[] trackFrames, int[] indexToFrame,
            List<Pal5ActorSection> sections)
        {
            _frames = frames;
            _trackFrames = trackFrames;
            _indexToFrame = indexToFrame;
            _bindLocals = frames.Select(DffTransforms.Local).ToArray();
            _local = new Matrix4x4[frames.Length];
            _world = new Matrix4x4[frames.Length];
            _frameOrder = BuildFrameOrder(frames);
            _sections = sections;
            _skins = sections.Select(section => new Matrix4x4[section.InverseBind.Length]).ToList();
            Sample(null, 0f);
        }

        public IReadOnlyList<Pal5ActorSection> Sections => _sections;
        public int BoneCount => _trackFrames.Length;
        public int FrameCount => _frames.Length;

        private readonly Dictionary<int, int> _sockets = new();

        // Lua uses the character code inside the DFF frame marker (49 = [@1]).
        // Evaluate only that parent chain, even with GPU skinning active.
        public bool TrySocket(int slot, Pal4Animation? clip, float time, out Matrix4x4 pose)
        {
            pose = Matrix4x4.Identity;
            if (!_sockets.TryGetValue(slot, out int index)) return false;
            for (int i = index; i >= 0; i = _frames[i].Parent)
            {
                int track = Array.IndexOf(_trackFrames, i);
                pose *= clip != null && track >= 0 ? clip.Sample(track, time) : _bindLocals[i];
                if (_frames[i].Parent == i) break;
            }
            return true;
        }

        public static Pal5ActorModel Read(byte[] data, bool asProp = false)
        {
            IReadOnlyList<DffClump> clumps = DffReader.Read(data);
            if (clumps.Count == 0) throw new InvalidDataException("PAL5 DFF has no clump");
            DffClump clump = clumps[0];
            (int[] trackFrames, int[] indexToFrame) = ReadSkeleton(data, clump.Frames);
            var sections = new List<Pal5ActorSection>();

            foreach (DffAtomic atomic in clump.Atomics)
            {
                DffGeometry geometry = clump.Geometries[atomic.Geometry];
                if (geometry.Vertices.Count != geometry.VertexCount ||
                    geometry.Triangles.Count == 0 || geometry.TexCoords.Count == 0) continue;

                RwbsChunk? skinChunk = geometry.Extensions.FirstOrDefault(extension => extension.Type == 0x116);
                Pal5ActorVertex[] vertices;
                Matrix4x4[] inverseBind;
                if (skinChunk != null)
                {
                    (vertices, inverseBind) = ReadSkin(data, skinChunk, geometry, indexToFrame.Length);
                }
                else
                {
                    vertices = new Pal5ActorVertex[geometry.VertexCount];
                    inverseBind = Array.Empty<Matrix4x4>();
                    for (int i = 0; i < vertices.Length; i++)
                    {
                        vertices[i] = new Pal5ActorVertex(
                            DffTransforms.Vector(geometry.Vertices[i]),
                            i < geometry.Normals.Count ? DffTransforms.Vector(geometry.Normals[i]) : Vector3.UnitY,
                            default, Vector4.Zero);
                    }
                }

                // Skinned vertices are authored in model space (the skin
                // matrices already carry the bind pose); the atomic's frame is
                // a bone attachment, not an extra model transform. Applying it
                // rotated/translated PAL5 characters away from their bind pose.
                // Rigid attachments follow the animated parent chain. Using
                // just their local offset leaves e.g. JYF's props at his feet.
                int attachment = skinChunk == null && atomic.Frame >= 0 && atomic.Frame < clump.Frames.Count
                    ? atomic.Frame : -1;

                // Two parts of the same atlas can use different MatFX and prt data.
                var builders = new Dictionary<ushort, SectionBuilder>();
                foreach ((ushort a, ushort b, ushort c, ushort materialIndex) in geometry.Triangles)
                {
                    if (materialIndex >= geometry.Materials.Count) continue;
                    DffMaterial material = geometry.Materials[materialIndex];
                    if (!builders.TryGetValue(materialIndex, out SectionBuilder? builder))
                    {
                        builder = new SectionBuilder(material);
                        builders.Add(materialIndex, builder);
                    }

                    AddVertex(a, builder);
                    AddVertex(b, builder);
                    AddVertex(c, builder);
                }

                foreach (SectionBuilder builder in builders.Values)
                {
                    sections.Add(builder.Build(data, inverseBind, attachment));
                }

                void AddVertex(ushort index, SectionBuilder builder)
                {
                    if (index >= vertices.Length) return;
                    if (!builder.Offsets.TryGetValue(index, out int offset))
                    {
                        offset = builder.Vertices.Count;
                        builder.Offsets.Add(index, offset);
                        builder.Vertices.Add(vertices[index]);
                        builder.Uv.Add(geometry.TexCoords[0][index]);
                    }

                    builder.Indices.Add(offset);
                }
            }

            if (sections.Count == 0) throw new InvalidDataException("PAL5 actor has no renderable sections");
            var model = new Pal5ActorModel(clump.Frames.ToArray(), trackFrames, indexToFrame, sections);
            if (asProp)
            {
                // The owner's animated socket replaces the exported root.
                model._bindLocals[0] = Matrix4x4.Identity;
                model.Sample(null, 0);
            }
            else
            {
                for (int i = 0; i < clump.Frames.Count; i++)
                foreach (var array in RwbsMaterials.ReadUserDataArrays(data, clump.Frames[i].Extensions))
                {
                    if (array.Name != "prt") continue;
                    foreach (string name in array.Strings)
                        if (name.Length >= 4 && name.StartsWith("[@", StringComparison.Ordinal) && name[3] == ']')
                            model._sockets.TryAdd(name[2], i);
                }
            }
            return model;
        }

        public void Sample(Pal4Animation? clip, float time) => Sample(clip, time, updateNormals: true);

        // The procedural mesh path only replaces positions after creation.
        // Preserve the original bind normals for later instances of this model.
        public void SamplePositions(Pal4Animation? clip, float time) => Sample(clip, time, updateNormals: false);

        private void Sample(Pal4Animation? clip, float time, bool updateNormals)
        {
            SamplePose(clip, time);
            for (int s = 0; s < _sections.Count; s++)
            {
                Pal5ActorSection section = _sections[s];
                Matrix4x4[] skin = _skins[s];
                for (int bone = 0; bone < skin.Length; bone++)
                {
                    int frame = _indexToFrame[bone];
                    skin[bone] = frame >= 0 ? section.InverseBind[bone] * _world[frame] : section.InverseBind[bone];
                }

                for (int v = 0; v < section.Vertices.Length; v++)
                {
                    Pal5ActorVertex vertex = section.Vertices[v];
                    Vector3 position;
                    Vector3 normal;
                    if (vertex.Weights == Vector4.Zero || skin.Length == 0)
                    {
                        position = vertex.Position;
                        normal = vertex.Normal;
                    }
                    else
                    {
                        position = Vector3.Zero;
                        normal = Vector3.Zero;
                        for (int k = 0; k < 4; k++)
                        {
                            float weight = vertex.Weights[k];
                            if (weight <= 0f) continue;
                            int bone = (byte)(vertex.Indices >> (k * 8));
                            if (bone >= skin.Length) continue;
                            Matrix4x4 matrix = skin[bone];
                            position += weight * Vector3.Transform(vertex.Position, matrix);
                            if (updateNormals) normal += weight * Vector3.TransformNormal(vertex.Normal, matrix);
                        }

                        if (updateNormals)
                            normal = normal.LengthSquared() > 1e-8f ? Vector3.Normalize(normal) : vertex.Normal;
                    }

                    if (section.AttachmentFrame >= 0)
                    {
                        position = Vector3.Transform(position, _world[section.AttachmentFrame]);
                        if (updateNormals) normal = Vector3.TransformNormal(normal, _world[section.AttachmentFrame]);
                    }

                    section.Positions[v] = position;
                    if (updateNormals) section.Normals[v] = normal;
                }
            }
        }

        // Accept only rigid, constant-speed half-turns about the model X axis.
        // Sample the pose once at load. The frontend rotates the component,
        // leaving the unskinned support and the vertex buffers untouched.
        public bool TryReadRotor(Pal4Animation clip, out Vector3 pivot, out float degreesPerSecond)
        {
            pivot = default;
            degreesPerSecond = 0;
            if (clip.Duration <= 0 || clip.Tracks.Count != BoneCount) return false;
            int bone = -1;
            foreach (Pal5ActorSection section in _sections)
            {
                if (!section.IsSkinned) continue;
                foreach (Pal5ActorVertex vertex in section.Vertices)
                {
                    int index = (byte)vertex.Indices;
                    if (bone < 0) bone = index;
                    if (index != bone || vertex.Weights != Vector4.UnitX) return false;
                }
            }
            if (bone < 0 || bone >= _indexToFrame.Length) return false;
            int frame = _indexToFrame[bone];
            if (frame < 0) return false;

            Sample(clip, 0);
            Matrix4x4 initial = _world[frame];
            pivot = initial.Translation;
            initial.Translation = default;
            for (int step = 1; step <= 8; step++)
            {
                SamplePose(clip, clip.Duration * step / 8f);
                Matrix4x4 current = _world[frame];
                if (Vector3.DistanceSquared(pivot, current.Translation) > 0.0001f) return false;
                Matrix4x4 delta = Matrix4x4.Transpose(initial) * current;
                float angle = MathF.Atan2(delta.M32, delta.M22);
                if (step == 1) degreesPerSecond = MathF.CopySign(180f, angle) / clip.Duration;
                float expected = MathF.CopySign(MathF.PI * step / 8f, degreesPerSecond);
                if (MathF.Abs(delta.M11 - 1) > 0.0001f || MathF.Cos(angle - expected) < 0.9999f) return false;
            }
            return true;
        }

        private void SamplePose(Pal4Animation? clip, float time)
        {
            Array.Copy(_bindLocals, _local, _bindLocals.Length);
            if (clip != null)
            {
                for (int i = 0; i < _trackFrames.Length; i++)
                {
                    _local[_trackFrames[i]] = clip.Sample(i, time);
                }
            }

            foreach (int frame in _frameOrder)
            {
                int parent = _frames[frame].Parent;
                _world[frame] = parent < 0 || parent == frame ? _local[frame] : _local[frame] * _world[parent];
            }
        }

        private static (int[] TrackFrames, int[] IndexToFrame) ReadSkeleton(byte[] data, IReadOnlyList<DffFrame> frames)
        {
            var byId = new Dictionary<uint, int>();
            (uint Id, uint Index)[]? bones = null;
            for (int frame = 0; frame < frames.Count; frame++)
            {
                RwbsChunk? chunk = frames[frame].Extensions.FirstOrDefault(extension => extension.Type == 0x11e);
                if (chunk == null) continue;

                var reader = new RwbsPayloadReader(data, chunk);
                reader.ReadU32(); // HAnim version
                uint id = reader.ReadU32();
                uint count = reader.ReadU32();
                if (!byId.TryAdd(id, frame) || count > 255) throw new InvalidDataException("Invalid PAL5 HAnim map");
                if (count > 0)
                {
                    if (bones != null) throw new InvalidDataException("PAL5 actor has more than one HAnim hierarchy");
                    reader.ReadBytes(8);
                    reader.RequireCount(count, 12);
                    bones = new (uint, uint)[(int)count];
                    for (int i = 0; i < bones.Length; i++)
                    {
                        bones[i] = (reader.ReadU32(), reader.ReadU32());
                        reader.ReadU32(); // hierarchy flags
                    }
                }

                reader.RequireEnd();
            }

            if (bones == null) throw new InvalidDataException("PAL5 actor has no HAnim hierarchy");
            var trackFrames = new int[bones.Length];
            var indexToFrame = Enumerable.Repeat(-1, bones.Length).ToArray();
            for (int i = 0; i < bones.Length; i++)
            {
                (uint id, uint index) = bones[i];
                if (index >= indexToFrame.Length || !byId.TryGetValue(id, out int frame) || indexToFrame[index] >= 0)
                {
                    throw new InvalidDataException($"Invalid PAL5 HAnim bone {id} at index {index}");
                }

                trackFrames[i] = frame;
                indexToFrame[index] = frame;
            }

            return (trackFrames, indexToFrame);
        }

        private static (Pal5ActorVertex[] Vertices, Matrix4x4[] InverseBind) ReadSkin(
            byte[] data, RwbsChunk chunk, DffGeometry geometry, int boneCount)
        {
            var reader = new RwbsPayloadReader(data, chunk);
            uint flags = reader.ReadU32();
            if ((flags & 0xff) != boneCount)
            {
                throw new InvalidDataException($"PAL5 skin matrix count {(flags & 0xff)} != HAnim bones {boneCount}");
            }

            reader.ReadBytes((int)((flags >> 8) & 0xff));
            reader.RequireCount(geometry.VertexCount, 20);
            var vertices = new Pal5ActorVertex[geometry.VertexCount];
            var indices = new uint[vertices.Length];
            for (int i = 0; i < indices.Length; i++) indices[i] = reader.ReadU32();
            for (int i = 0; i < vertices.Length; i++)
            {
                var weights = new Vector4(reader.ReadF32(), reader.ReadF32(), reader.ReadF32(), reader.ReadF32());
                float total = 0f;
                for (int k = 0; k < 4; k++)
                {
                    if (!float.IsFinite(weights[k]) || weights[k] < 0f) weights[k] = 0f;
                    total += weights[k];
                }

                Vector4 normalized = total > 0f ? weights / total : Vector4.Zero;
                vertices[i] = new Pal5ActorVertex(
                    DffTransforms.Vector(geometry.Vertices[i]),
                    i < geometry.Normals.Count ? DffTransforms.Vector(geometry.Normals[i]) : Vector3.UnitY,
                    indices[i], normalized);
            }

            var inverseBind = new Matrix4x4[boneCount];
            for (int i = 0; i < inverseBind.Length; i++)
            {
                Vector3 right = DffTransforms.Vector(reader.ReadVec3());
                reader.ReadU32();
                Vector3 up = DffTransforms.Vector(reader.ReadVec3());
                reader.ReadU32();
                Vector3 at = DffTransforms.Vector(reader.ReadVec3());
                reader.ReadU32();
                Vector3 position = DffTransforms.Vector(reader.ReadVec3());
                reader.ReadU32();
                inverseBind[i] = DffTransforms.Affine(right, up, at, position);
            }

            return (vertices, inverseBind);
        }

        private static int[] BuildFrameOrder(DffFrame[] frames)
        {
            var order = new List<int>(frames.Length);
            var state = new byte[frames.Length];
            for (int i = 0; i < frames.Length; i++) Visit(i);
            return order.ToArray();

            void Visit(int i)
            {
                if (state[i] == 2) return;
                if (state[i] == 1) throw new InvalidDataException("Cycle in PAL5 actor frames");
                state[i] = 1;
                int parent = frames[i].Parent;
                if (parent >= 0 && parent != i) Visit(parent);
                order.Add(i);
                state[i] = 2;
            }
        }



        private sealed class SectionBuilder(DffMaterial material)
        {
            public DffMaterial Material { get; } = material;
            public Dictionary<ushort, int> Offsets { get; } = new();
            public List<Pal5ActorVertex> Vertices { get; } = new();
            public List<Vector2> Uv { get; } = new();
            public List<int> Indices { get; } = new();

            public Pal5ActorSection Build(byte[] data, Matrix4x4[] inverseBind, int attachment) =>
                new()
                {
                    Material = Material,
                    Surface = inverseBind.Length == 0 ? default : Pal5DffSurface.Read(data, Material),
                    Vertices = Vertices.ToArray(),
                    Uv = Uv.ToArray(),
                    Triangles = Indices.ToArray(),
                    Positions = new Vector3[Vertices.Count],
                    Normals = new Vector3[Vertices.Count],
                    InverseBind = inverseBind,
                    AttachmentFrame = attachment,
                };
        }
    }
}
