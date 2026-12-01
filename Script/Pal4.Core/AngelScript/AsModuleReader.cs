namespace Pal4.Core.AngelScript
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;

    /// <summary>
    /// Parser for PAL4's serialized AngelScript modules (<c>.csb</c>).
    ///
    /// Layout (little-endian): a 4-byte prefix, type definitions, type
    /// references, the named-globals block, the module loading/unloading
    /// functions, the function table, the string table and the
    /// struct-initializer table. Strings are GBK with a u32 byte length.
    /// </summary>
    public static class AsModuleReader
    {
        private static readonly Encoding Gbk;

        static AsModuleReader()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            Gbk = Encoding.GetEncoding(936);
        }

        /// <summary>
        /// Instruction-stream encoding. The function's declared size counts
        /// the VM's word-aligned in-memory form (4 bytes per opcode word +
        /// operands), while the file itself stores the packed form (opcode
        /// byte immediately followed by its operands). Verified against the
        /// shipped M10.csb: the packed byte pattern is present, the aligned
        /// one is not.
        /// </summary>
        private enum Layout
        {
            Packed,
            Aligned,
        }

        public static AsModule Read(byte[] buffer)
        {
            List<Exception> errors = new List<Exception>();
            foreach (Layout layout in new[] { Layout.Packed, Layout.Aligned })
            {
                try
                {
                    Reader reader = new Reader(buffer, layout);
                    AsModule module = reader.ReadModule();
                    if (reader.Position != buffer.Length)
                    {
                        throw new InvalidDataException(
                            $"module ended at 0x{reader.Position:x} of 0x{buffer.Length:x} bytes");
                    }

                    return module;
                }
                catch (Exception ex)
                {
                    errors.Add(new InvalidDataException($"{layout}: {ex.Message}", ex));
                }
            }

            throw new AggregateException("failed to parse module", errors);
        }

        private sealed class Reader
        {
            private readonly byte[] _data;
            private readonly Layout _layout;
            private int _pos;

            public Reader(byte[] data, Layout layout)
            {
                _data = data;
                _layout = layout;
            }

            public int Position => _pos;

            public AsModule ReadModule()
            {
                _pos = 4; // module id / reserved prefix

                AsModule module = new AsModule();

                int typeDefCount = ReadCount("type_defs");
                for (int i = 0; i < typeDefCount; i++)
                {
                    module.TypeDefinitions.Add(new AsTypeReference(ReadString($"type_defs[{i}]")));
                }

                int typeRefCount = ReadCount("type_refs");
                for (int i = 0; i < typeRefCount; i++)
                {
                    module.TypeReferences.Add(new AsTypeReference(ReadString($"type_refs[{i}]")));
                }

                module.NamedGlobals.AddRange(ReadNamedGlobals());

                module.ModuleLoading = ReadFunction("module_loading");
                module.ModuleUnloading = ReadFunction("module_unloading");

                int functionCount = ReadCount("functions");
                for (int i = 0; i < functionCount; i++)
                {
                    module.Functions.Add(ReadFunction($"functions[{i}]"));
                }

                int stringCount = ReadCount("strings");
                for (int i = 0; i < stringCount; i++)
                {
                    module.Strings.Add(ReadString($"strings[{i}]"));
                }

                int structInitCount = ReadCount("astruct_vec2");
                for (int i = 0; i < structInitCount; i++)
                {
                    module.StructInitializers.Add(ReadFunction($"astruct_vec2[{i}]"));
                }

                return module;
            }

            private List<AsNamedGlobal> ReadNamedGlobals()
            {
                List<AsNamedGlobal> result = new List<AsNamedGlobal>();
                int count = ReadCount("named_globals");
                for (int i = 0; i < count; i++)
                {
                    int length = checked((int)ReadU32());
                    string name = ReadGbk(length, $"named_globals[{i}].name");

                    if (ReadU8() != 0)
                    {
                        throw Error($"named_globals[{i}]: expected NUL after name");
                    }

                    uint kind = ReadU32();

                    byte[] pad = ReadBytes(8);
                    for (int b = 0; b < pad.Length; b++)
                    {
                        if (pad[b] != 0)
                        {
                            throw Error($"named_globals[{i}]: expected 8 zero pad bytes");
                        }
                    }

                    uint index = ReadU32();
                    if (index != (uint)i)
                    {
                        throw Error($"named_globals[{i}]: index field is {index}");
                    }

                    result.Add(new AsNamedGlobal { Name = name, Kind = kind, Index = index });
                }

                uint duplicated = ReadU32();
                if (duplicated != (uint)count)
                {
                    throw Error(
                        $"named_globals: count terminator is {duplicated}, expected {count}");
                }

                return result;
            }

            private AsFunction ReadFunction(string context)
            {
                AsFunction function = new AsFunction
                {
                    Name = ReadString($"{context}.name"),
                };

                function.ReturnType = ReadDataType($"{context}.ret_type");

                int parameterCount = ReadCount($"{context}.params");
                for (int i = 0; i < parameterCount; i++)
                {
                    function.ParameterTypes.Add(ReadDataType($"{context}.param[{i}]"));
                }

                function.UnknownDword1 = ReadU32();

                int declaredSize = checked((int)ReadU32());
                function.Inst = ReadInstructions(declaredSize, context);
                function.Instructions = DecodeInstructions(function.Inst, context);

                int typeRefCount = ReadCount($"{context}.type_refs");
                for (int i = 0; i < typeRefCount; i++)
                {
                    function.TypeRefs.Add(new AsTypeReference(ReadString($"{context}.type_refs[{i}]")));
                    function.DwordWithTypeRef.Add(ReadU32());
                }

                function.UnknownDword = ReadU32();
                function.TypeRef = new AsTypeReference(ReadString($"{context}.trailing_type_ref"));

                int dwordCount = ReadCount($"{context}.dwords");
                for (int i = 0; i < dwordCount; i++)
                {
                    function.DwordVec.Add(ReadU32());
                }

                return function;
            }

            private byte[] ReadInstructions(int declaredSize, string context)
            {
                // One decoded instruction byte is at most four packed file bytes;
                // validate before allocating from the file-controlled size.
                if (declaredSize < 0 || declaredSize > 4L * (_data.Length - _pos))
                {
                    throw Error($"{context}: instruction stream size {declaredSize} exceeds the module");
                }

                byte[] inst = new byte[declaredSize];
                int memoryOffset = 0;
                int instructionIndex = 0;

                while (memoryOffset < declaredSize)
                {
                    int instructionStart = _pos;
                    byte opcode = ReadU8();
                    int length = AsInstructionInfo.GetLength(opcode);
                    if (length < 4)
                    {
                        throw Error(
                            $"{context}: unknown opcode 0x{opcode:x2} at 0x{instructionStart:x} " +
                            $"(instruction {instructionIndex}, memory offset 0x{memoryOffset:x})");
                    }

                    inst[memoryOffset] = opcode;
                    memoryOffset += 4;

                    if (_layout == Layout.Aligned)
                    {
                        ReadBytes(3);
                    }

                    int operandCount = length - 4;
                    if (memoryOffset + operandCount > declaredSize)
                    {
                        throw Error(
                            $"{context}: opcode 0x{opcode:x2} at 0x{instructionStart:x} overruns the " +
                            $"declared instruction stream (0x{declaredSize:x} bytes)");
                    }

                    byte[] operands = ReadBytes(operandCount);
                    Buffer.BlockCopy(operands, 0, inst, memoryOffset, operandCount);
                    memoryOffset += operandCount;
                    instructionIndex++;
                }

                return inst;
            }

            private static List<AsInstruction> DecodeInstructions(byte[] inst, string context)
            {
                List<AsInstruction> result = new List<AsInstruction>();
                int pc = 0;
                while (pc < inst.Length)
                {
                    byte opcode = inst[pc];
                    int length = AsInstructionInfo.GetLength(opcode);
                    if (length < 4 || pc + length > inst.Length)
                    {
                        throw new InvalidDataException(
                            $"{context}: bad opcode 0x{opcode:x2} at instruction-stream offset 0x{pc:x}");
                    }

                    byte[] operands = new byte[length - 4];
                    Buffer.BlockCopy(inst, pc + 4, operands, 0, operands.Length);
                    result.Add(new AsInstruction(pc, opcode, operands));
                    pc += length;
                }

                return result;
            }

            private AsDataType ReadDataType(string context)
            {
                byte flag = ReadU8();
                if (flag != 0)
                {
                    throw Error($"{context}: expected flag 0, got {flag}");
                }

                AsDataType type = new AsDataType
                {
                    Flag = flag,
                    Unknown = ReadU32(),
                    TypeRef = new AsTypeReference(ReadString($"{context}.type_ref")),
                    Unknown2 = ReadU8(),
                    Unknown3 = ReadU8(),
                    Unknown4 = ReadU8(),
                    Unknown5 = ReadU8(),
                };
                return type;
            }

            private int ReadCount(string context)
            {
                uint value = ReadU32();
                if (value > int.MaxValue)
                {
                    throw Error($"{context}: count {value} is too large");
                }

                return (int)value;
            }

            private string ReadString(string context)
            {
                int length = checked((int)ReadU32());
                return ReadGbk(length, context);
            }

            private string ReadGbk(int length, string context)
            {
                byte[] bytes = ReadBytes(length);
                return Gbk.GetString(bytes);
            }

            private byte ReadU8()
            {
                if (_pos >= _data.Length)
                {
                    throw Error("unexpected end of module");
                }

                return _data[_pos++];
            }

            private uint ReadU32()
            {
                if ((long)_pos + 4 > _data.Length)
                {
                    throw Error("unexpected end of module while reading u32");
                }

                uint value = BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(_pos, 4));
                _pos += 4;
                return value;
            }

            private byte[] ReadBytes(int count)
            {
                if (count < 0 || (long)_pos + count > _data.Length)
                {
                    throw Error($"unexpected end of module (wanted {count} bytes)");
                }

                byte[] result = new byte[count];
                Buffer.BlockCopy(_data, _pos, result, 0, count);
                _pos += count;
                return result;
            }

            private InvalidDataException Error(string message) =>
                new InvalidDataException($"0x{_pos:x}: {message}");
        }
    }
}
