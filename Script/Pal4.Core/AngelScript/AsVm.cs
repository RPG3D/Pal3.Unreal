namespace Pal4.Core.AngelScript
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;

    /// <summary>
    /// Interpreter for PAL4's AngelScript bytecode.
    ///
    /// The machine is the one the shipped game uses: a byte-addressed
    /// operand stack that grows downwards (64 KiB), a frame pointer, two
    /// return registers, an object register for the single heap type
    /// (string), a call stack of (module, function, pc, fp) frames, the
    /// AngelScript shared globals and a host-function table dispatched by
    /// ordinal.
    /// </summary>
    public sealed class AsVm
    {
        public const int StackSize = 65536;

        private readonly byte[] _stack = new byte[StackSize];
        private readonly List<string?> _heap = new List<string?>();
        private readonly List<AsFrame> _callStack = new List<AsFrame>();
        private readonly List<Func<AsVm, float, AsContinuationState>> _continuations =
            new List<Func<AsVm, float, AsContinuationState>>();

        private int _sp = StackSize;
        private int _fp = StackSize;
        private uint _r1;
        private uint _r2;
        private uint _storeReg;
        private int _robj;

        private AsModule? _module;
        private int _functionIndex = -1;
        private int _pc;
        private bool _faulted;
        private string _faultReason = string.Empty;

        public AsVm(AsGlobalContext context)
        {
            Context = context;
        }

        public AsGlobalContext Context { get; }

        public Action<string>? Log { get; set; }

        public bool TraceHostCalls { get; set; }

        public bool TraceInstructions { get; set; }

        private int _instructionTraceCount;

        public bool IsRunning => _module != null;

        public int Sp => _sp;

        public int Fp => _fp;

        public int ObjectRegister => _robj;

        public AsModule? Module => _module;

        public int FunctionIndex => _functionIndex;

        public string CurrentFunctionName =>
            _module != null && _functionIndex >= 0 && _functionIndex < _module.Functions.Count
                ? _module.Functions[_functionIndex].Name
                : "<none>";

        public IReadOnlyList<string?> Heap => _heap;

        public int StubbedHostCalls { get; private set; }

        private readonly Dictionary<string, int> _stubCallCounts = new(StringComparer.Ordinal);

        /// <summary>
        /// Cumulative per-name count of host calls that fell through to an
        /// empty stub. Feeds the <c>stub-stats</c> diagnostic so we can see
        /// which unimplemented APIs a scene actually exercises.
        /// </summary>
        public IReadOnlyDictionary<string, int> StubCallCounts => _stubCallCounts;

        public int FaultCount { get; private set; }

        public int AbortCount { get; private set; }

        public long ExecutedInstructions { get; private set; }

        /// <summary>Maximum instructions per <see cref="Execute"/> call; 0 disables the guard.</summary>
        public int InstructionBudget { get; set; } = 5_000_000;

        public void Reset()
        {
            _module = null;
            _functionIndex = -1;
            _pc = 0;
            _callStack.Clear();
            _continuations.Clear();
            _faulted = false;
            _faultReason = string.Empty;
            RebaseStack("reset");
        }

        public void SetFunction(AsModule module, int functionIndex)
        {
            if (functionIndex < 0 || functionIndex >= module.Functions.Count)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(functionIndex),
                    $"function index {functionIndex} out of range (module has {module.Functions.Count})");
            }

            if (_module != null)
            {
                _callStack.Add(new AsFrame(_module, _functionIndex, _pc, _fp));
            }
            else if (_callStack.Count == 0)
            {
                RebaseStack("set_function");
            }

            _module = module;
            _functionIndex = functionIndex;
            _pc = 0;
            _fp = _sp;
        }

        public bool SetFunctionByName(AsModule module, string name)
        {
            int index = module.FunctionIndex(name);
            if (index < 0)
            {
                return false;
            }

            SetFunction(module, index);
            return true;
        }

        public void AbortScript(string reason)
        {
            AbortCount++;
            Log?.Invoke($"[as] aborting script '{CurrentFunctionName}': {reason}");
            _module = null;
            _functionIndex = -1;
            _callStack.Clear();
            _continuations.Clear();
            _faulted = false;
            _faultReason = string.Empty;
            RebaseStack("abort");
        }

        public void LogHostStub(string name)
        {
            StubbedHostCalls++;
            if (!string.IsNullOrEmpty(name))
            {
                _stubCallCounts.TryGetValue(name, out int count);
                _stubCallCounts[name] = count + 1;
            }

            if (TraceHostCalls)
            {
                Log?.Invoke($"[as] stub host call: {name} (fn={CurrentFunctionName})");
            }
        }

        /// <summary>
        /// Runs the active script until the next suspension point (a host
        /// call, <c>Suspend</c>, a function return or a fault).
        /// </summary>
        public void Execute(float deltaSeconds)
        {
            long budgetStart = ExecutedInstructions;
            while (true)
            {
                if (_module == null)
                {
                    return;
                }

                if (_faulted)
                {
                    Log?.Invoke(
                        $"[as] stack fault in {CurrentFunctionName} (sp={_sp}, fp={_fp}): {_faultReason}");
                    _faulted = false;
                    _faultReason = string.Empty;
                    _module = null;
                    _functionIndex = -1;
                    _callStack.Clear();
                    _continuations.Clear();
                    RebaseStack("stack fault recovery");
                    return;
                }

                AsModule moduleSnapshot = _module;
                int functionSnapshot = _functionIndex;

                bool wait = RunContinuations(deltaSeconds);

                if (_module == null)
                {
                    return;
                }

                if (!ReferenceEquals(_module, moduleSnapshot) || _functionIndex != functionSnapshot)
                {
                    // A continuation switched modules/functions (giArenaLoad).
                    continue;
                }

                if (wait)
                {
                    return;
                }

                AsFunction function = _module.Functions[_functionIndex];
                if (_pc < 0 || (long)_pc + 4 > function.Inst.Length)
                {
                    Fault($"pc {_pc} outside '{function.Name}' ({function.Inst.Length} bytes)");
                    continue;
                }

                AsOpcode opcode = (AsOpcode)function.Inst[_pc];
                ExecutedInstructions++;
                if (InstructionBudget > 0 && ExecutedInstructions - budgetStart > InstructionBudget)
                {
                    Fault($"instruction budget exceeded ({InstructionBudget}) in {function.Name}");
                    continue;
                }

                if (TraceInstructions && _instructionTraceCount < 400)
                {
                    _instructionTraceCount++;
                    Log?.Invoke($"[as] {function.Name}+0x{_pc:x} {opcode} sp={_sp} fp={_fp} r1={_r1}");
                }
                _pc += 4;

                if (!Dispatch(opcode, function))
                {
                    // Dispatch asked to return to the director.
                    return;
                }
            }
        }

        /// <summary>Returns false when execution should return to the caller.</summary>
        private bool Dispatch(AsOpcode opcode, AsFunction function)
        {
            switch (opcode)
            {
                case AsOpcode.Pop:
                    _sp += ReadU16() * 4;
                    return true;
                case AsOpcode.Push:
                    _sp -= ReadU16() * 4;
                    return true;
                case AsOpcode.Set4:
                {
                    uint value = ReadU32();
                    _sp -= 4;
                    WriteU32(_sp, value);
                    return true;
                }
                case AsOpcode.Rd4:
                {
                    int pos = (int)ReadU32At(_sp);
                    uint data = ReadU32At(pos);
                    WriteU32(_sp, data);
                    return true;
                }
                case AsOpcode.Rdsf4:
                {
                    short index = (short)ReadU16();
                    uint data = ReadU32At(_fp - index * 4);
                    _sp -= 4;
                    WriteU32(_sp, data);
                    return true;
                }
                case AsOpcode.Wrt4:
                    Wrt4();
                    return true;
                case AsOpcode.Mov4:
                    Wrt4();
                    _sp += 4;
                    return true;
                case AsOpcode.Psf:
                {
                    short index = (short)ReadU16();
                    int pos = _fp - index * 4;
                    _sp -= 4;
                    WriteU32(_sp, (uint)pos);
                    return true;
                }
                case AsOpcode.Movsf4:
                {
                    short index = (short)ReadU16();
                    int pos = _fp - index * 4;
                    WriteU32(pos, ReadU32At(_sp));
                    _sp += 4;
                    return true;
                }
                case AsOpcode.Swap4:
                {
                    uint a = ReadU32At(_sp);
                    uint b = ReadU32At(_sp + 4);
                    WriteU32(_sp, b);
                    WriteU32(_sp + 4, a);
                    return true;
                }
                case AsOpcode.Store4:
                    _storeReg = ReadU32At(_sp);
                    return true;
                case AsOpcode.Recall4:
                    _sp -= 4;
                    WriteU32(_sp, _storeReg);
                    return true;
                case AsOpcode.Call:
                {
                    uint functionIndex = ReadU32();
                    if (_module == null || functionIndex >= (uint)_module.Functions.Count)
                    {
                        Fault($"function index {functionIndex} out of range (module has {_module?.Functions.Count ?? 0})");
                        return true;
                    }

                    SetFunction(_module, (int)functionIndex);
                    return true;
                }
                case AsOpcode.Ret:
                {
                    ushort paramWords = ReadU16();
                    Ret(paramWords);
                    return false;
                }
                case AsOpcode.Jmp:
                {
                    int offset = ReadI32();
                    JumpRelative(offset, function);
                    return true;
                }
                case AsOpcode.Jz:
                case AsOpcode.Jnz:
                {
                    int offset = ReadI32();
                    int value = (int)ReadU32At(_sp);
                    _sp += 4;
                    bool taken = opcode == AsOpcode.Jz ? value == 0 : value != 0;
                    if (taken)
                    {
                        JumpRelative(offset, function);
                    }

                    return true;
                }
                case AsOpcode.Tz:
                    TransformAtSp(v => v == 0 ? 1 : 0);
                    return true;
                case AsOpcode.Tnz:
                    TransformAtSp(v => v != 0 ? 1 : 0);
                    return true;
                case AsOpcode.Ts:
                    TransformAtSp(v => v < 0 ? 1 : 0);
                    return true;
                case AsOpcode.Tns:
                    TransformAtSp(v => v >= 0 ? 1 : 0);
                    return true;
                case AsOpcode.Tp:
                    TransformAtSp(v => v > 0 ? 1 : 0);
                    return true;
                case AsOpcode.Tnp:
                    TransformAtSp(v => v <= 0 ? 1 : 0);
                    return true;
                case AsOpcode.Addi:
                    BinaryAtSp((a, b) => unchecked(b + a));
                    return true;
                case AsOpcode.Subi:
                    BinaryAtSp((a, b) => unchecked(b - a));
                    return true;
                case AsOpcode.Muli:
                    BinaryAtSp((a, b) => unchecked(b * a));
                    return true;
                case AsOpcode.Divi:
                    DivideInt(remainder: false);
                    return true;
                case AsOpcode.Modi:
                    DivideInt(remainder: true);
                    return true;
                case AsOpcode.Negi:
                    TransformAtSp(v => unchecked(-v));
                    return true;
                case AsOpcode.Cmpi:
                    BinaryAtSp((a, b) => b > a ? 1 : a > b ? -1 : 0);
                    return true;
                case AsOpcode.Inci:
                {
                    int pos = (int)ReadU32At(_sp);
                    WriteU32(pos, unchecked(ReadU32At(pos) + 1));
                    return true;
                }
                case AsOpcode.Deci:
                {
                    int pos = (int)ReadU32At(_sp);
                    WriteU32(pos, unchecked(ReadU32At(pos) - 1));
                    return true;
                }
                case AsOpcode.I2f:
                    TransformAtSp(v => BitConverter.SingleToInt32Bits((float)v));
                    return true;
                case AsOpcode.Addf:
                    BinaryAtSp((a, b) => BitConverter.SingleToInt32Bits(
                        BitConverter.Int32BitsToSingle(b) + BitConverter.Int32BitsToSingle(a)));
                    return true;
                case AsOpcode.Subf:
                    BinaryAtSp((a, b) => BitConverter.SingleToInt32Bits(
                        BitConverter.Int32BitsToSingle(b) - BitConverter.Int32BitsToSingle(a)));
                    return true;
                case AsOpcode.Mulf:
                    BinaryAtSp((a, b) => BitConverter.SingleToInt32Bits(
                        BitConverter.Int32BitsToSingle(b) * BitConverter.Int32BitsToSingle(a)));
                    return true;
                case AsOpcode.Divf:
                    DivideFloat(remainder: false);
                    return true;
                case AsOpcode.Modf:
                    DivideFloat(remainder: true);
                    return true;
                case AsOpcode.Negf:
                    TransformAtSpBits(v => BitConverter.SingleToInt32Bits(
                        -BitConverter.Int32BitsToSingle(v)));
                    return true;
                case AsOpcode.Cmpf:
                    BinaryAtSp((a, b) =>
                    {
                        float fa = BitConverter.Int32BitsToSingle(a);
                        float fb = BitConverter.Int32BitsToSingle(b);
                        return fb > fa ? 1 : fa > fb ? -1 : 0;
                    });
                    return true;
                case AsOpcode.Incf:
                {
                    int pos = (int)ReadU32At(_sp);
                    WriteU32(pos, BitConverter.SingleToInt32Bits(
                        BitConverter.Int32BitsToSingle(unchecked((int)ReadU32At(pos))) + 1f));
                    return true;
                }
                case AsOpcode.Decf:
                {
                    int pos = (int)ReadU32At(_sp);
                    WriteU32(pos, BitConverter.SingleToInt32Bits(
                        BitConverter.Int32BitsToSingle(unchecked((int)ReadU32At(pos))) - 1f));
                    return true;
                }
                case AsOpcode.F2i:
                    TransformAtSpBits(v => (int)BitConverter.Int32BitsToSingle(v));
                    return true;
                case AsOpcode.Bnot:
                    TransformAtSp(v => unchecked(~v));
                    return true;
                case AsOpcode.Band:
                    BinaryAtSp((a, b) => unchecked(b & a));
                    return true;
                case AsOpcode.Bor:
                    BinaryAtSp((a, b) => unchecked(b | a));
                    return true;
                case AsOpcode.Bxor:
                    BinaryAtSp((a, b) => unchecked(b ^ a));
                    return true;
                case AsOpcode.Bsll:
                    BinaryAtSp((a, b) => unchecked(b << (int)(a & 0xFF)));
                    return true;
                case AsOpcode.Bsrl:
                    BinaryAtSp((a, b) => unchecked((int)((uint)b >> (int)(a & 0xFF))));
                    return true;
                case AsOpcode.Bsra:
                    BinaryAtSp((a, b) => unchecked((int)b >> (int)(a & 0xFF)));
                    return true;
                case AsOpcode.Ui2f:
                    TransformAtSp(v => BitConverter.SingleToInt32Bits((float)(uint)v));
                    return true;
                case AsOpcode.F2ui:
                    TransformAtSpBits(v => (int)(uint)BitConverter.Int32BitsToSingle(v));
                    return true;
                case AsOpcode.Cmpu:
                    CompareUnsigned();
                    return true;
                case AsOpcode.Sb:
                    TransformAtSp(v => (sbyte)v);
                    return true;
                case AsOpcode.Sw:
                    TransformAtSp(v => (short)v);
                    return true;
                case AsOpcode.Ub:
                    TransformAtSp(v => (byte)v);
                    return true;
                case AsOpcode.Uw:
                    TransformAtSp(v => (ushort)v);
                    return true;
                case AsOpcode.Wrt1:
                {
                    int pos = (int)ReadU32At(_sp);
                    _sp += 4;
                    byte value = (byte)ReadU32At(_sp);
                    WriteU8(pos, value);
                    return true;
                }
                case AsOpcode.Wrt2:
                {
                    int pos = (int)ReadU32At(_sp);
                    _sp += 4;
                    ushort value = (ushort)ReadU32At(_sp);
                    WriteU16(pos, value);
                    return true;
                }
                case AsOpcode.Inci16:
                case AsOpcode.Deci16:
                {
                    int pos = (int)ReadU32At(_sp);
                    short value = ReadI16At(pos);
                    WriteU16(pos, unchecked((ushort)(value + (opcode == AsOpcode.Inci16 ? 1 : -1))));
                    return true;
                }
                case AsOpcode.Inci8:
                case AsOpcode.Deci8:
                {
                    int pos = (int)ReadU32At(_sp);
                    sbyte value = (sbyte)ReadU8At(pos);
                    WriteU8(pos, unchecked((byte)(value + (opcode == AsOpcode.Inci8 ? 1 : -1))));
                    return true;
                }
                case AsOpcode.PushZero:
                    _sp -= 4;
                    WriteU32(_sp, 0);
                    return true;
                case AsOpcode.Copy:
                {
                    ushort count = ReadU16();
                    int dst = (int)ReadU32At(_sp);
                    _sp += 4;
                    int src = (int)ReadU32At(_sp);
                    for (int i = 0; i < count; i++)
                    {
                        WriteU32(dst + i, ReadU32At(src + i));
                    }

                    return true;
                }
                case AsOpcode.Pga:
                {
                    int index = ReadI32();
                    uint value = ReadSharedGlobal(index, out _);
                    _sp -= 4;
                    WriteU32(_sp, value);
                    return true;
                }
                case AsOpcode.Set8:
                {
                    ulong value = ReadU64();
                    _sp -= 8;
                    WriteU64(_sp, value);
                    return true;
                }
                case AsOpcode.Wrt8:
                {
                    int pos = (int)ReadU32At(_sp);
                    _sp += 4;
                    WriteU64(pos, ReadU64At(_sp));
                    return true;
                }
                case AsOpcode.Rd8:
                {
                    int pos = (int)ReadU32At(_sp);
                    _sp -= 4;
                    WriteU64(_sp, ReadU64At(pos));
                    return true;
                }
                case AsOpcode.Negd:
                    TransformDoubleAtSp(v => -v);
                    return true;
                case AsOpcode.Incd:
                case AsOpcode.Decd:
                {
                    int pos = (int)ReadU32At(_sp);
                    WriteF64(pos, ReadF64At(pos) + (opcode == AsOpcode.Incd ? 1d : -1d));
                    return true;
                }
                case AsOpcode.Addd:
                    BinaryDoubleAtSp((a, b) => b + a);
                    return true;
                case AsOpcode.Subd:
                    BinaryDoubleAtSp((a, b) => b - a);
                    return true;
                case AsOpcode.Muld:
                    BinaryDoubleAtSp((a, b) => b * a);
                    return true;
                case AsOpcode.Divd:
                    DivideDouble(remainder: false);
                    return true;
                case AsOpcode.Modd:
                    DivideDouble(remainder: true);
                    return true;
                case AsOpcode.Swapd:
                {
                    ulong a = ReadU64At(_sp);
                    ulong b = ReadU64At(_sp + 8);
                    WriteU64(_sp, b);
                    WriteU64(_sp + 8, a);
                    return true;
                }
                case AsOpcode.Cmpd:
                    BinaryDoubleAtSp((a, b) => b > a ? 1 : a > b ? -1 : 0);
                    return true;
                case AsOpcode.D2i:
                    ConvertDoubleToInt(false, false);
                    return true;
                case AsOpcode.D2ui:
                    ConvertDoubleToInt(true, false);
                    return true;
                case AsOpcode.D2f:
                    ConvertDoubleToInt(false, true);
                    return true;
                case AsOpcode.I2d:
                case AsOpcode.U2d:
                case AsOpcode.F2d:
                    ConvertToDouble(opcode);
                    return true;
                case AsOpcode.Jmpp:
                {
                    // JMPP has no inline operand. The selector is on the
                    // operand stack; each following jump-table row is 8 bytes.
                    int data = PopI32();
                    JumpRelative(8L * data, function);
                    return true;
                }
                case AsOpcode.Sret4:
                    _r1 = ReadU32At(_sp);
                    _sp += 4;
                    return true;
                case AsOpcode.Sret8:
                    _r1 = ReadU32At(_sp);
                    _sp += 4;
                    _r2 = ReadU32At(_sp);
                    _sp += 4;
                    return true;
                case AsOpcode.Rret4:
                    _sp -= 4;
                    WriteU32(_sp, _r1);
                    return true;
                case AsOpcode.Rret8:
                    _sp -= 4;
                    WriteU32(_sp, _r2);
                    _sp -= 4;
                    WriteU32(_sp, _r1);
                    return true;
                case AsOpcode.Str:
                {
                    ushort index = ReadU16();
                    if (_module == null || index >= _module.Strings.Count)
                    {
                        Fault($"string index {index} out of range (module has {_module?.Strings.Count ?? 0})");
                        return true;
                    }

                    string text = _module.Strings[index];
                    _sp -= 4;
                    WriteU32(_sp, index);

                    // The reference pushes the UTF-8 byte length of the decoded
                    // string (Rust String::len), not the UTF-16 unit count.
                    _sp -= 4;
                    WriteU32(_sp, (uint)System.Text.Encoding.UTF8.GetByteCount(text));
                    return true;
                }
                case AsOpcode.Js:
                case AsOpcode.Jns:
                case AsOpcode.Jp:
                case AsOpcode.Jnp:
                {
                    int offset = ReadI32();
                    int value = ReadI32At(_sp);
                    _sp += 4;
                    bool taken = opcode switch
                    {
                        AsOpcode.Js => value < 0,
                        AsOpcode.Jns => value >= 0,
                        AsOpcode.Jp => value > 0,
                        _ => value <= 0,
                    };
                    if (TraceInstructions)
                    {
                        Log?.Invoke($"[as]   {opcode} value={value} offset={offset} taken={taken}");
                    }
                    if (taken)
                    {
                        JumpRelative(offset, function);
                    }

                    return true;
                }
                case AsOpcode.Cmpii:
                {
                    int rhs = ReadI32();
                    int value = ReadI32At(_sp);
                    if (TraceInstructions)
                    {
                        Log?.Invoke($"[as]   cmpii lhs={value} rhs={rhs}");
                    }
                    WriteU32(_sp, unchecked((uint)(value > rhs ? 1 : value < rhs ? -1 : 0)));
                    return true;
                }
                case AsOpcode.Cmpiui:
                {
                    uint rhs = ReadU32();
                    uint value = ReadU32At(_sp);
                    WriteU32(_sp, value > rhs ? 1u : value < rhs ? 0xFFFFFFFFu : 0u);
                    return true;
                }
                case AsOpcode.CallSys:
                {
                    int operand = ReadI32();
                    CallSys(operand);
                    return false;
                }
                case AsOpcode.CallBnd:
                {
                    ReadI32();
                    Log?.Invoke("[as] CallBnd is not used by PAL4 modules; ignored");
                    return true;
                }
                case AsOpcode.Rdga4:
                {
                    int offset = ReadI32();
                    uint value = ReadSharedGlobal(offset, out _);
                    _sp -= 4;
                    WriteU32(_sp, value);
                    return true;
                }
                case AsOpcode.Movga4:
                {
                    int offset = ReadI32();
                    uint value = ReadU32At(_sp);
                    WriteSharedGlobal(offset, value);
                    _sp += 4;
                    return true;
                }
                case AsOpcode.Addii:
                {
                    int rhs = ReadI32();
                    WriteU32(_sp, unchecked(ReadU32At(_sp) + (uint)rhs));
                    return true;
                }
                case AsOpcode.Subii:
                {
                    int rhs = ReadI32();
                    WriteU32(_sp, unchecked(ReadU32At(_sp) - (uint)rhs));
                    return true;
                }
                case AsOpcode.Cmpif:
                {
                    float rhs = ReadF32();
                    float value = BitConverter.Int32BitsToSingle(ReadI32At(_sp));
                    int result = value > rhs ? 1 : value < rhs ? -1 : 0;
                    WriteU32(_sp, unchecked((uint)result));
                    return true;
                }
                case AsOpcode.Addif:
                {
                    float rhs = ReadF32();
                    float value = BitConverter.Int32BitsToSingle(ReadI32At(_sp));
                    WriteU32(_sp, BitConverter.SingleToInt32Bits(value + rhs));
                    return true;
                }
                case AsOpcode.Subif:
                {
                    float rhs = ReadF32();
                    float value = BitConverter.Int32BitsToSingle(ReadI32At(_sp));
                    WriteU32(_sp, BitConverter.SingleToInt32Bits(value - rhs));
                    return true;
                }
                case AsOpcode.Mulii:
                {
                    int rhs = ReadI32();
                    WriteU32(_sp, unchecked(ReadU32At(_sp) * (uint)rhs));
                    return true;
                }
                case AsOpcode.Mulif:
                {
                    float rhs = ReadF32();
                    float value = BitConverter.Int32BitsToSingle(ReadI32At(_sp));
                    WriteU32(_sp, BitConverter.SingleToInt32Bits(value * rhs));
                    return true;
                }
                case AsOpcode.Suspend:
                    return false;
                case AsOpcode.Alloc:
                {
                    ReadI32(); // this
                    ReadI32(); // constructor function index
                    int dest = (int)ReadU32At(_sp);
                    int heapIndex = PushObject(string.Empty);
                    WriteU32(dest, (uint)heapIndex);
                    return true;
                }
                case AsOpcode.Free:
                {
                    ReadU32(); // object type
                    int reference = (int)ReadU32At(_sp);
                    _sp += 4;
                    int heapIndex = (int)ReadU32At(reference);
                    if (heapIndex >= 0 && heapIndex < _heap.Count)
                    {
                        _heap[heapIndex] = null;
                    }

                    return true;
                }
                case AsOpcode.LoadObj:
                {
                    short index = (short)ReadU16();
                    _robj = (int)ReadU32At(_fp - index * 4);
                    return true;
                }
                case AsOpcode.StoreObj:
                {
                    short index = (short)ReadU16();
                    WriteU32(_fp - index * 4, (uint)_robj);
                    return true;
                }
                case AsOpcode.GetObj:
                    _sp -= 4;
                    WriteU32(_sp, (uint)_robj);
                    return true;
                case AsOpcode.ChkRef:
                    return true;
                case AsOpcode.Rd1:
                {
                    int pos = (int)ReadU32At(_sp);
                    WriteU32(_sp, ReadU8At(pos));
                    return true;
                }
                case AsOpcode.Rd2:
                {
                    int pos = (int)ReadU32At(_sp);
                    WriteU32(_sp, ReadU16At(pos));
                    return true;
                }
                case AsOpcode.GetObjRef:
                {
                    short offset = (short)ReadU16();
                    int addr = _sp + offset * 4;
                    int index = (int)ReadU32At(addr);
                    uint objref = ReadU32At(_fp - index * 4);
                    WriteU32(addr, objref);
                    return true;
                }
                case AsOpcode.RefCpy:
                case AsOpcode.GetRef:
                case AsOpcode.Swap48:
                case AsOpcode.Swap84:
                case AsOpcode.ObjType:
                    Fault($"opcode {opcode} is not used by PAL4 modules and is not implemented");
                    return true;
                default:
                    Fault($"unknown opcode 0x{(byte)opcode:x2}");
                    return true;
            }
        }

        private void CallSys(int operand)
        {
            int index = -operand - 1;
            if (index < 0 || index >= Context.Functions.Count)
            {
                Fault($"host function index {index} (operand {operand}) out of range");
                return;
            }

            if (TraceHostCalls)
            {
                Log?.Invoke(
                    $"[as] call {Context.Functions[index].Name}#{index} from {CurrentFunctionName} sp={_sp}");
            }

            AsHostEntry entry = Context.Functions[index];
            int before = _sp;
            AsHostResult result;
            try
            {
                result = Context.Call(index, this);
            }
            catch (Exception error)
            {
                // Host implementations touch files, scene data and native
                // helpers; an exception must not escape into the game tick.
                AbortScript($"host function {entry.Name}#{index} threw: {error.Message}");
                return;
            }
            if (index >= AsGlobalContext.SystemFunctionCount && _module != null && !_faulted)
            {
                int consumed = _sp - before;
                if (consumed != entry.ArgumentBytes || _sp < 0 || _sp > StackSize)
                {
                    Fault($"host function {entry.Name}#{index} consumed {consumed} bytes, expected {entry.ArgumentBytes} (sp={_sp})");
                    return;
                }
            }

            Func<AsVm, float, AsContinuationState>? continuation = result.GetContinuation();
            if (continuation != null)
            {
                _continuations.Add(continuation);
            }
        }

        private bool RunContinuations(float deltaSeconds)
        {
            if (_continuations.Count == 0)
            {
                return false;
            }

            bool wait = false;
            List<Func<AsVm, float, AsContinuationState>> keep =
                new List<Func<AsVm, float, AsContinuationState>>(_continuations.Count);
            foreach (Func<AsVm, float, AsContinuationState> continuation in _continuations)
            {
                AsContinuationState state;
                try
                {
                    state = continuation(this, deltaSeconds);
                }
                catch (Exception ex)
                {
                    Log?.Invoke($"[as] continuation threw: {ex.Message}");
                    state = AsContinuationState.Completed;
                }

                if (_continuations.Count == 0)
                {
                    // A host continuation can reset or abort this VM.
                    return false;
                }

                switch (state)
                {
                    case AsContinuationState.Loop:
                        keep.Add(continuation);
                        wait = true;
                        break;
                    case AsContinuationState.Concurrent:
                        keep.Add(continuation);
                        break;
                }
            }

            _continuations.Clear();
            _continuations.AddRange(keep);
            return wait;
        }

        private void Ret(ushort paramWords)
        {
            if (_callStack.Count > 0)
            {
                _sp = _fp + paramWords * 4;
                AsFrame frame = _callStack[_callStack.Count - 1];
                _callStack.RemoveAt(_callStack.Count - 1);
                _module = frame.Module;
                _functionIndex = frame.FunctionIndex;
                _pc = frame.Pc;
                _fp = frame.Fp;
            }
            else
            {
                _module = null;
                _functionIndex = -1;
                _pc = 0;
            }
        }

        private void RebaseStack(string reason)
        {
            if (_sp != StackSize || _fp != StackSize)
            {
                Log?.Invoke(
                    $"[as] re-basing operand stack at {reason}: sp {_sp} -> {StackSize}, fp {_fp} -> {StackSize}");
            }

            _sp = StackSize;
            _fp = StackSize;
        }

        private void Wrt4()
        {
            int pos = (int)ReadU32At(_sp);
            _sp += 4;
            WriteU32(pos, ReadU32At(_sp));
        }

        private void TransformAtSp(Func<int, int> transform)
        {
            WriteU32(_sp, unchecked((uint)transform(ReadI32At(_sp))));
        }

        private void TransformAtSpBits(Func<int, int> transform)
        {
            WriteU32(_sp, unchecked((uint)transform(ReadI32At(_sp))));
        }

        private void BinaryAtSp(Func<int, int, int> operation)
        {
            int a = ReadI32At(_sp);
            _sp += 4;
            int b = ReadI32At(_sp);
            _sp += 4;
            _sp -= 4;
            WriteU32(_sp, unchecked((uint)operation(a, b)));
        }

        private void DivideInt(bool remainder)
        {
            int divisor = ReadI32At(_sp);
            if (divisor == 0)
            {
                Fault("integer division by zero");
                return;
            }

            _sp += 4;
            int dividend = ReadI32At(_sp);
            int result = dividend == int.MinValue && divisor == -1
                ? (remainder ? 0 : int.MinValue)
                : (remainder ? dividend % divisor : dividend / divisor);
            WriteU32(_sp, unchecked((uint)result));
        }

        private void DivideFloat(bool remainder)
        {
            float divisor = BitConverter.Int32BitsToSingle(ReadI32At(_sp));
            if (divisor == 0f)
            {
                Fault("float division by zero");
                return;
            }

            _sp += 4;
            float dividend = BitConverter.Int32BitsToSingle(ReadI32At(_sp));
            float result = remainder ? dividend % divisor : dividend / divisor;
            WriteU32(_sp, BitConverter.SingleToInt32Bits(result));
        }

        private void TransformDoubleAtSp(Func<double, double> transform)
        {
            WriteF64(_sp, transform(ReadF64At(_sp)));
        }

        private void BinaryDoubleAtSp(Func<double, double, double> operation)
        {
            double a = ReadF64At(_sp);
            _sp += 8;
            double b = ReadF64At(_sp);
            _sp += 8;
            _sp -= 8;
            WriteF64(_sp, operation(a, b));
        }

        private void CompareUnsigned()
        {
            uint a = ReadU32At(_sp);
            _sp += 4;
            uint b = ReadU32At(_sp);
            _sp += 4;
            _sp -= 4;
            WriteU32(_sp, b > a ? 1u : b < a ? 0xFFFFFFFFu : 0u);
        }

        private void DivideDouble(bool remainder)
        {
            double divisor = ReadF64At(_sp);
            if (divisor == 0d)
            {
                Fault("double division by zero");
                return;
            }

            _sp += 8;
            double dividend = ReadF64At(_sp);
            WriteF64(_sp, remainder ? dividend % divisor : dividend / divisor);
        }

        private void ConvertDoubleToInt(bool unsigned, bool toFloat)
        {
            double value = ReadF64At(_sp);
            _sp += 4;
            if (toFloat)
            {
                WriteU32(_sp, BitConverter.SingleToInt32Bits((float)value));
            }
            else
            {
                WriteU32(_sp, unsigned ? (uint)value : unchecked((uint)(int)value));
            }
        }

        private void ConvertToDouble(AsOpcode opcode)
        {
            int bits = ReadI32At(_sp);
            double value = opcode switch
            {
                AsOpcode.I2d => bits,
                AsOpcode.U2d => (uint)bits,
                _ => BitConverter.Int32BitsToSingle(bits),
            };
            _sp += 4;
            WriteF64(_sp, value);
        }

        private uint ReadSharedGlobal(int index, out int slot)
        {
            if (index < 0)
            {
                slot = -index - 1;
                return slot < Context.Vars.Length ? Context.Vars[slot] : 0;
            }

            slot = index;
            List<uint> globals = _module?.Globals ?? _noGlobals;
            return index < globals.Count ? globals[index] : 0;
        }

        private void WriteSharedGlobal(int index, uint value)
        {
            if (index < 0)
            {
                int slot = -index - 1;
                if (slot < Context.Vars.Length)
                {
                    Context.Vars[slot] = value;
                }
                else
                {
                    Log?.Invoke($"[as] shared global slot {slot} out of range");
                }

                return;
            }

            if (_module == null)
            {
                return;
            }

            while (_module.Globals.Count <= index)
            {
                _module.Globals.Add(0);
            }

            _module.Globals[index] = value;
        }

        private static readonly List<uint> _noGlobals = new List<uint>();

        // ---- heap objects -------------------------------------------------

        public int PushObject(string value)
        {
            for (int i = 0; i < _heap.Count; i++)
            {
                if (_heap[i] == null)
                {
                    _heap[i] = value;
                    return i;
                }
            }

            _heap.Add(value);
            return _heap.Count - 1;
        }

        public string? GetObject(int index) =>
            index >= 0 && index < _heap.Count ? _heap[index] : null;

        public void SetObject(int index, string value)
        {
            if (index >= 0 && index < _heap.Count)
            {
                _heap[index] = value;
            }
        }

        public bool IsStackAddress(uint addr)
        {
            int a = (int)addr;
            return a >= Math.Min(_sp, _fp) && a <= StackSize - 4;
        }

        public int? ResolveObjectIndex(uint word)
        {
            if (IsStackAddress(word))
            {
                int index = (int)ReadU32At((int)word);
                if (index >= 0 && index < _heap.Count)
                {
                    return index;
                }
            }

            if ((long)word < _heap.Count)
            {
                return (int)word;
            }

            return null;
        }

        public int ObjectRegisterValue => _robj;

        public void SetObjectRegister(int index) => _robj = index;

        // ---- host-side operand access -------------------------------------

        public uint PopU32()
        {
            uint value = ReadU32At(_sp);
            _sp += 4;
            return value;
        }

        public int PopI32() => unchecked((int)PopU32());

        public float PopF32() => BitConverter.Int32BitsToSingle(unchecked((int)PopU32()));

        public double PopF64()
        {
            double value = ReadF64At(_sp);
            _sp += 8;
            return value;
        }

        public bool PopBool() => PopU32() != 0;

        public uint PeekU32() => ReadU32At(_sp);

        public void PopArguments(AsParamKind[] kinds, string name)
        {
            foreach (AsParamKind kind in kinds)
            {
                switch (kind)
                {
                    case AsParamKind.Float64:
                        PopF64();
                        break;
                    case AsParamKind.Int64:
                    case AsParamKind.Unknown:
                        _sp += 8;
                        break;
                    default:
                        _sp += 4;
                        break;
                }
            }
        }

        public void SetReturnU32(uint value) => _r1 = value;

        internal void ClearReturnRegisters()
        {
            _r1 = 0;
            _r2 = 0;
        }

        public void SetReturnI32(int value) => _r1 = unchecked((uint)value);

        public void SetReturnF32(float value) => _r1 = unchecked((uint)BitConverter.SingleToInt32Bits(value));

        public void SetReturnF64(double value)
        {
            ulong bits = unchecked((ulong)BitConverter.DoubleToInt64Bits(value));
            _r1 = (uint)(bits & 0xFFFFFFFF);
            _r2 = (uint)(bits >> 32);
        }

        public void PushU32(uint value)
        {
            _sp -= 4;
            WriteU32(_sp, value);
        }

        // ---- raw stack access ---------------------------------------------

        /// <summary>Applies a relative jump, faulting when it leaves the function.</summary>
        private void JumpRelative(long offset, AsFunction function)
        {
            long target = (long)_pc + offset;
            // Instruction lengths are 4/6/8/12 bytes, so targets are only
            // required to stay inside the stream; they are not 4-aligned.
            if (target < 0 || target > function.Inst.Length - 4)
            {
                Fault($"jump target 0x{target:x} outside '{function.Name}' ({function.Inst.Length} bytes)");
                return;
            }

            _pc = (int)target;
        }

        private void Fault(string reason)
        {
            if (!_faulted)
            {
                _faulted = true;
                _faultReason = reason;
                FaultCount++;
            }
        }

        private bool InStack(int addr, int size) =>
            addr >= 0 && size >= 0 && addr <= StackSize - size;

        private uint ReadU32At(int addr)
        {
            if (!InStack(addr, 4))
            {
                Fault($"stack read out of bounds at {addr}");
                return 0;
            }

            return BinaryPrimitives.ReadUInt32LittleEndian(_stack.AsSpan(addr, 4));
        }

        private int ReadI32At(int addr) => unchecked((int)ReadU32At(addr));

        private ushort ReadU16At(int addr)
        {
            if (!InStack(addr, 2))
            {
                Fault($"stack read out of bounds at {addr}");
                return 0;
            }

            return BinaryPrimitives.ReadUInt16LittleEndian(_stack.AsSpan(addr, 2));
        }

        private short ReadI16At(int addr) => unchecked((short)ReadU16At(addr));

        private byte ReadU8At(int addr)
        {
            if (!InStack(addr, 1))
            {
                Fault($"stack read out of bounds at {addr}");
                return 0;
            }

            return _stack[addr];
        }

        private ulong ReadU64At(int addr)
        {
            if (!InStack(addr, 8))
            {
                Fault($"stack read out of bounds at {addr}");
                return 0;
            }

            return BinaryPrimitives.ReadUInt64LittleEndian(_stack.AsSpan(addr, 8));
        }

        private double ReadF64At(int addr) =>
            BitConverter.Int64BitsToDouble(unchecked((long)ReadU64At(addr)));

        private void WriteU32(int addr, uint value)
        {
            if (!InStack(addr, 4))
            {
                Fault($"stack write out of bounds at {addr}");
                return;
            }

            BinaryPrimitives.WriteUInt32LittleEndian(_stack.AsSpan(addr, 4), value);
        }

        private void WriteU32(int addr, int value) => WriteU32(addr, unchecked((uint)value));

        private void WriteU16(int addr, ushort value)
        {
            if (!InStack(addr, 2))
            {
                Fault($"stack write out of bounds at {addr}");
                return;
            }

            BinaryPrimitives.WriteUInt16LittleEndian(_stack.AsSpan(addr, 2), value);
        }

        private void WriteU8(int addr, byte value)
        {
            if (!InStack(addr, 1))
            {
                Fault($"stack write out of bounds at {addr}");
                return;
            }

            _stack[addr] = value;
        }

        private void WriteU64(int addr, ulong value)
        {
            if (!InStack(addr, 8))
            {
                Fault($"stack write out of bounds at {addr}");
                return;
            }

            BinaryPrimitives.WriteUInt64LittleEndian(_stack.AsSpan(addr, 8), value);
        }

        private void WriteF64(int addr, double value) =>
            WriteU64(addr, unchecked((ulong)BitConverter.DoubleToInt64Bits(value)));

        // ---- instruction operand readers ----------------------------------

        private ushort ReadU16()
        {
            AsFunction? function = _module!.Functions[_functionIndex];
            if ((long)_pc + 2 > function.Inst.Length)
            {
                Fault("instruction operand out of bounds (u16)");
                return 0;
            }

            ushort value = BinaryPrimitives.ReadUInt16LittleEndian(function.Inst.AsSpan(_pc, 2));
            _pc += 2;
            return value;
        }

        private uint ReadU32()
        {
            AsFunction function = _module!.Functions[_functionIndex];
            if ((long)_pc + 4 > function.Inst.Length)
            {
                Fault("instruction operand out of bounds (u32)");
                return 0;
            }

            uint value = BinaryPrimitives.ReadUInt32LittleEndian(function.Inst.AsSpan(_pc, 4));
            _pc += 4;
            return value;
        }

        private int ReadI32() => unchecked((int)ReadU32());

        private float ReadF32() => BitConverter.Int32BitsToSingle(unchecked((int)ReadU32()));

        private ulong ReadU64()
        {
            AsFunction function = _module!.Functions[_functionIndex];
            if ((long)_pc + 8 > function.Inst.Length)
            {
                Fault("instruction operand out of bounds (u64)");
                return 0;
            }

            ulong value = BinaryPrimitives.ReadUInt64LittleEndian(function.Inst.AsSpan(_pc, 8));
            _pc += 8;
            return value;
        }

        private readonly struct AsFrame
        {
            public AsFrame(AsModule module, int functionIndex, int pc, int fp)
            {
                Module = module;
                FunctionIndex = functionIndex;
                Pc = pc;
                Fp = fp;
            }

            public AsModule Module { get; }
            public int FunctionIndex { get; }
            public int Pc { get; }
            public int Fp { get; }
        }
    }
}
