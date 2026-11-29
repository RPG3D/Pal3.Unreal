namespace Pal4.Core.AngelScript
{
    using System.Collections.Generic;

    /// <summary>A type name reference inside a module (ret/param types, handles).</summary>
    public sealed class AsTypeReference
    {
        public AsTypeReference(string name)
        {
            Name = name;
        }

        public string Name { get; }

        public override string ToString() => Name;
    }

    /// <summary>
    /// Serialized type descriptor used for function signatures. The trailing
    /// four bytes and the leading flag/unknown word are kept verbatim; their
    /// exact meaning is not needed by the interpreter.
    /// </summary>
    public sealed class AsDataType
    {
        public byte Flag { get; set; }
        public uint Unknown { get; set; }
        public AsTypeReference TypeRef { get; set; } = new AsTypeReference(string.Empty);
        public byte Unknown2 { get; set; }
        public byte Unknown3 { get; set; }
        public byte Unknown4 { get; set; }
        public byte Unknown5 { get; set; }

        public override string ToString() => TypeRef.Name;
    }

    /// <summary>One decoded instruction: opcode plus its raw operand bytes.</summary>
    public sealed class AsInstruction
    {
        public AsInstruction(int offset, byte opcode, byte[] operands)
        {
            Offset = offset;
            Opcode = opcode;
            Operands = operands;
        }

        /// <summary>Byte offset inside the function's instruction stream.</summary>
        public int Offset { get; }

        public byte Opcode { get; }

        /// <summary>Operand bytes (encoded length minus the 4-byte opcode word).</summary>
        public byte[] Operands { get; }

        public override string ToString()
        {
            string ops = Operands.Length == 0
                ? string.Empty
                : " [" + System.BitConverter.ToString(Operands) + "]";
            return $"{(AsOpcode)Opcode}{ops}";
        }
    }

    /// <summary>A serialized script function.</summary>
    public sealed class AsFunction
    {
        public string Name { get; set; } = string.Empty;
        public AsDataType ReturnType { get; set; } = new AsDataType();
        public List<AsDataType> ParameterTypes { get; set; } = new List<AsDataType>();
        public uint UnknownDword1 { get; set; }

        /// <summary>
        /// Instruction stream in the VM's in-memory layout: each instruction
        /// starts on a 4-byte boundary (opcode byte, three zero bytes, then
        /// the operands).
        /// </summary>
        public byte[] Inst { get; set; } = System.Array.Empty<byte>();

        /// <summary>Decoded instruction list (offsets refer to <see cref="Inst"/>).</summary>
        public List<AsInstruction> Instructions { get; set; } = new List<AsInstruction>();

        public List<AsTypeReference> TypeRefs { get; set; } = new List<AsTypeReference>();
        public List<uint> DwordWithTypeRef { get; set; } = new List<uint>();
        public uint UnknownDword { get; set; }
        public AsTypeReference TypeRef { get; set; } = new AsTypeReference(string.Empty);
        public List<uint> DwordVec { get; set; } = new List<uint>();

        public override string ToString() => Name;
    }

    /// <summary>One entry of the module's named-globals block.</summary>
    public sealed class AsNamedGlobal
    {
        public string Name { get; set; } = string.Empty;
        public uint Kind { get; set; }
        public uint Index { get; set; }
    }

    /// <summary>
    /// A parsed PAL4 <c>.csb</c> module: a 4-byte prefix, type tables, the
    /// named-globals block, loading/unloading functions, the function table,
    /// the string table and the struct-initializer table.
    /// </summary>
    public sealed class AsModule
    {
        public List<AsTypeReference> TypeDefinitions { get; } = new List<AsTypeReference>();
        public List<AsTypeReference> TypeReferences { get; } = new List<AsTypeReference>();
        public List<AsNamedGlobal> NamedGlobals { get; } = new List<AsNamedGlobal>();
        public AsFunction ModuleLoading { get; set; } = new AsFunction();
        public AsFunction ModuleUnloading { get; set; } = new AsFunction();
        public List<AsFunction> Functions { get; } = new List<AsFunction>();
        public List<string> Strings { get; } = new List<string>();
        public List<AsFunction> StructInitializers { get; } = new List<AsFunction>();

        /// <summary>
        /// Module-local globals. PAL4's shipped modules declare none, so
        /// positive-index global accesses evaluate to 0; the list is kept
        /// for parity with the reference VM and for tolerant writes.
        /// </summary>
        public List<uint> Globals { get; } = new List<uint>();

        public int FunctionIndex(string name)
        {
            for (int i = 0; i < Functions.Count; i++)
            {
                if (string.Equals(Functions[i].Name, name, System.StringComparison.Ordinal))
                {
                    return i;
                }
            }

            return -1;
        }
    }
}
