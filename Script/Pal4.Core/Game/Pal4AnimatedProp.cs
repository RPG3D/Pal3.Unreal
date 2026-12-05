namespace Pal4.Core.Game
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Numerics;
    using Pal4.Core.Formats;

    /// <summary>
    /// A non-skinned PAL4 GOB whose DFF frames are driven by an <c>.anm</c>
    /// clip. The scene renderer keeps the geometry in atomic-local space and
    /// gives every atomic component its frame transform, so playback costs a
    /// handful of transform updates per frame instead of a vertex upload.
    ///
    /// This covers the animated entrance arrows (OT01/OT02) and similar prop
    /// actions: <c>PAL4_GameObject-action</c> selects the clip shipped next to
    /// the DFF as <c>&lt;model&gt;.anm</c>.
    /// </summary>
    public sealed class Pal4AnimatedProp
    {
        public sealed record Section(BspDrawSection Mesh, int Frame);

        private readonly DffClump _clump;
        private readonly Pal4Animation _clip;
        private readonly int[] _trackFrames;
        private readonly int[] _order;
        private readonly Matrix4x4[] _local;
        private readonly Matrix4x4[] _world;

        public Pal4AnimatedProp(DffClump clump, Pal4Animation clip)
        {
            if (clump.BoneFrames is not { Count: > 0 } boneFrames)
            {
                throw new InvalidDataException("DFF has no HAnim bone map");
            }

            if (clip.Tracks.Count != boneFrames.Count)
            {
                throw new InvalidDataException(
                    $"ANM has {clip.Tracks.Count} tracks for {boneFrames.Count} DFF bones");
            }

            if (!float.IsFinite(clip.Duration) || clip.Duration <= 0)
            {
                throw new InvalidDataException("ANM has no duration");
            }

            _clump = clump;
            _clip = clip;
            _trackFrames = new int[boneFrames.Count];
            for (int i = 0; i < _trackFrames.Length; i++)
            {
                _trackFrames[i] = boneFrames[i];
            }

            _local = new Matrix4x4[clump.Frames.Count];
            _world = new Matrix4x4[clump.Frames.Count];
            _order = BuildFrameOrder(clump.Frames);
            Sections = BuildSections(clump);
            Duration = clip.Duration;
            Sample(0f);
        }

        public float Duration { get; }

        public IReadOnlyList<Section> Sections { get; }

        public Matrix4x4 FrameWorld(int frame) => _world[frame];

        /// <summary>Samples all tracks at <paramref name="time"/> seconds and rebuilds frame worlds.</summary>
        public void Sample(float time)
        {
            float localTime = Duration > 0 ? time % Duration : 0f;
            if (localTime < 0)
            {
                localTime += Duration;
            }

            for (int frame = 0; frame < _clump.Frames.Count; frame++)
            {
                DffFrame definition = _clump.Frames[frame];
                Matrix4x4 local = DffTransforms.Local(definition);
                if (definition.Parent < 0)
                {
                    // The GOB placement already carries the root position.
                    local.Translation = Vector3.Zero;
                }

                _local[frame] = local;
            }

            for (int track = 0; track < _trackFrames.Length; track++)
            {
                _local[_trackFrames[track]] = _clip.Sample(track, localTime);
            }

            foreach (int frame in _order)
            {
                int parent = _clump.Frames[frame].Parent;
                _world[frame] = parent < 0 || parent == frame
                    ? _local[frame]
                    : _local[frame] * _world[parent];
            }
        }

        private static int[] BuildFrameOrder(IReadOnlyList<DffFrame> frames)
        {
            var ordered = new List<int>(frames.Count);
            var state = new byte[frames.Count];
            for (int i = 0; i < frames.Count; i++)
            {
                Visit(i);
            }

            return ordered.ToArray();

            void Visit(int frame)
            {
                if (state[frame] == 2)
                {
                    return;
                }

                if (state[frame] == 1)
                {
                    throw new InvalidDataException("Cycle in PAL4 prop frames");
                }

                state[frame] = 1;
                int parent = frames[frame].Parent;
                if (parent >= 0 && parent != frame)
                {
                    Visit(parent);
                }

                ordered.Add(frame);
                state[frame] = 2;
            }
        }

        private static IReadOnlyList<Section> BuildSections(DffClump clump)
        {
            var sections = new List<Section>();
            foreach (DffAtomic atomic in clump.Atomics)
            {
                DffGeometry geometry = clump.Geometries[atomic.Geometry];
                if (geometry.Vertices.Count != geometry.VertexCount)
                {
                    throw new InvalidDataException("PAL4 animated geometry has no base positions");
                }

                var byMaterial = new Dictionary<BspMaterialBinding, BspDrawSection>();
                var vertexMaps = new Dictionary<BspMaterialBinding, Dictionary<int, int>>();
                foreach (var triangle in geometry.Triangles)
                {
                    DffMaterial material = geometry.Materials[triangle.Material];
                    var binding = new BspMaterialBinding(
                        material.TextureName.ToUpperInvariant(), string.Empty, material.UserDataName);
                    if (!byMaterial.TryGetValue(binding, out BspDrawSection? section))
                    {
                        section = new BspDrawSection(binding);
                        byMaterial.Add(binding, section);
                        vertexMaps.Add(binding, new Dictionary<int, int>());
                    }

                    Dictionary<int, int> map = vertexMaps[binding];
                    AddVertex(section, map, geometry, triangle.A);
                    AddVertex(section, map, geometry, triangle.B);
                    AddVertex(section, map, geometry, triangle.C);
                }

                foreach (BspDrawSection section in byMaterial.Values)
                {
                    sections.Add(new Section(section, atomic.Frame));
                }
            }

            return sections;
        }

        private static void AddVertex(BspDrawSection section, Dictionary<int, int> map,
            DffGeometry geometry, ushort index)
        {
            if (map.TryGetValue(index, out int local))
            {
                section.Indices.Add(local);
                return;
            }

            local = section.Vertices.Count;
            map.Add(index, local);
            section.Vertices.Add(new BspDrawVertex(
                geometry.Vertices[index],
                index < geometry.Normals.Count ? geometry.Normals[index] : new Vec3f(0, 1, 0),
                geometry.TexCoords.Count != 0 ? geometry.TexCoords[0][index] : default,
                default));
            section.Indices.Add(local);
        }
    }
}
