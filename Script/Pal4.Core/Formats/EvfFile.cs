namespace Pal4.Core.Formats
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;

    public readonly struct Vec3f
    {
        public Vec3f(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public float X { get; }
        public float Y { get; }
        public float Z { get; }

        public override string ToString() => $"({X:0.##}, {Y:0.##}, {Z:0.##})";
    }

    /// <summary>Trigger volume vertex as stored in an EVF event.</summary>
    public sealed class EvfTriggerVertex
    {
        public Vec3f Center { get; set; }
        public Vec3f HalfSize { get; set; }
        public Vec3f Max { get; set; }
        public Vec3f Min { get; set; }
        public Vec3f Unknown1 { get; set; }
        public Vec3f Unknown2 { get; set; }
        public uint Unknown3 { get; set; }
        public uint Unknown4 { get; set; }
    }

    /// <summary>Script entry point a trigger fires.</summary>
    public sealed class EvfFunctionInfo
    {
        public uint Unknown1 { get; set; }
        public uint Unknown2 { get; set; }
        public string Scene { get; set; } = string.Empty;
        public string Block { get; set; } = string.Empty;
        public string Function { get; set; } = string.Empty;
    }

    /// <summary>One event of a scene block's EVF file.</summary>
    public sealed class EvfEvent
    {
        public string Name { get; set; } = string.Empty;
        public uint Unknown1 { get; set; }
        public uint Unknown2 { get; set; }
        public string Unknown3 { get; set; } = string.Empty;
        public EvfFunctionInfo Function { get; set; } = new EvfFunctionInfo();
        public List<EvfTriggerVertex> Vertices { get; } = new List<EvfTriggerVertex>();

        public override string ToString() =>
            $"{Name} -> {Function.Scene}/{Function.Block}:{Function.Function}";
    }

    /// <summary>
    /// Parser for PAL4 EVF event files
    /// (<c>/gamedata/scenedata/&lt;scene&gt;/&lt;block&gt;/&lt;block&gt;.evf</c>).
    /// The file is a flat list of events; each event names a script
    /// function and carries the trigger volume geometry.
    /// </summary>
    public static class EvfReader
    {
        private static readonly Encoding Gbk;

        static EvfReader()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            Gbk = Encoding.GetEncoding(936);
        }

        public static List<EvfEvent> Read(byte[] data)
        {
            Reader reader = new Reader(data);
            int count = checked((int)reader.ReadU32());
            List<EvfEvent> events = new List<EvfEvent>(count);

            for (int i = 0; i < count; i++)
            {
                EvfEvent ev = new EvfEvent
                {
                    Name = reader.ReadSizedString(),
                    Unknown1 = reader.ReadU32(),
                    Unknown2 = reader.ReadU32(),
                    Unknown3 = reader.ReadSizedString(),
                };

                ev.Function = new EvfFunctionInfo
                {
                    Unknown1 = reader.ReadU32(),
                    Unknown2 = reader.ReadU32(),
                    Scene = reader.ReadSizedString(),
                    Block = reader.ReadSizedString(),
                    Function = reader.ReadSizedString(),
                };

                int vertexCount = checked((int)reader.ReadU32());
                for (int v = 0; v < vertexCount; v++)
                {
                    ev.Vertices.Add(new EvfTriggerVertex
                    {
                        Center = reader.ReadVec3(),
                        HalfSize = reader.ReadVec3(),
                        Max = reader.ReadVec3(),
                        Min = reader.ReadVec3(),
                        Unknown1 = reader.ReadVec3(),
                        Unknown2 = reader.ReadVec3(),
                        Unknown3 = reader.ReadU32(),
                        Unknown4 = reader.ReadU32(),
                    });
                }

                reader.ReadU32(); // unknown4
                reader.ReadU32(); // unknown5

                // Trailing RenderWare clump chunk: 12-byte header, then the
                // clump payload (the file stores it truncated by 0x20 bytes).
                uint chunkLength = reader.ReadChunkHeaderAndGetLength();
                reader.Skip(checked((int)chunkLength) - 12 - 0x20);

                events.Add(ev);
            }

            return events;
        }

        private sealed class Reader
        {
            private readonly byte[] _data;
            private int _pos;

            public Reader(byte[] data)
            {
                _data = data;
            }

            public uint ReadU32()
            {
                if (_pos + 4 > _data.Length)
                {
                    throw new EndOfStreamException($"EVF: u32 past end at 0x{_pos:x}");
                }

                uint value = BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(_pos, 4));
                _pos += 4;
                return value;
            }

            public string ReadSizedString()
            {
                int length = checked((int)ReadU32());
                if (length < 0 || _pos + length > _data.Length)
                {
                    throw new EndOfStreamException($"EVF: string past end at 0x{_pos:x}");
                }

                int end = length;
                if (end > 0 && _data[_pos + end - 1] == 0)
                {
                    end--;
                }

                string value = Gbk.GetString(_data, _pos, end);
                _pos += length;
                return value;
            }

            public Vec3f ReadVec3()
            {
                float x = ReadF32();
                float y = ReadF32();
                float z = ReadF32();
                return new Vec3f(x, y, z);
            }

            private float ReadF32()
            {
                if (_pos + 4 > _data.Length)
                {
                    throw new EndOfStreamException($"EVF: float past end at 0x{_pos:x}");
                }

                float value = BinaryPrimitives.ReadSingleLittleEndian(_data.AsSpan(_pos, 4));
                _pos += 4;
                return value;
            }

            public uint ReadChunkHeaderAndGetLength()
            {
                ReadU32(); // chunk type
                uint length = ReadU32();
                ReadU32(); // build number + version
                return length;
            }

            public void Skip(int count)
            {
                if (count < 0 || _pos + count > _data.Length)
                {
                    throw new EndOfStreamException($"EVF: skip {count} past end at 0x{_pos:x}");
                }

                _pos += count;
            }
        }
    }
}
