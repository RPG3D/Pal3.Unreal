namespace Pal4.Core.AngelScript
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Argument slot kinds for host functions. PAL4's AngelScript build
    /// passes every argument in 4-byte slots except <c>double</c>/<c>int64</c>,
    /// which use two slots.
    /// </summary>
    public enum AsParamKind : byte
    {
        Int32,
        UInt32,
        Float32,
        Float64,
        Bool,
        StringHandle,
        Int64,
        Unknown,
    }

    public enum AsContinuationState
    {
        /// <summary>Keep waiting; the script stays suspended this frame.</summary>
        Loop,

        /// <summary>Keep the continuation alive but let the script continue.</summary>
        Concurrent,

        /// <summary>Continuation is done; the script resumes.</summary>
        Completed,
    }

    /// <summary>Result of a host function call.</summary>
    public abstract class AsHostResult
    {
        public static readonly AsHostResult Completed = new CompletedResult();

        public static AsHostResult Yield(Func<AsVm, float, AsContinuationState> continuation) =>
            new YieldResult(continuation);

        private sealed class CompletedResult : AsHostResult
        {
            public override string ToString() => "Completed";
        }

        private sealed class YieldResult : AsHostResult
        {
            public YieldResult(Func<AsVm, float, AsContinuationState> continuation)
            {
                Continuation = continuation;
            }

            public Func<AsVm, float, AsContinuationState> Continuation { get; }

            public override string ToString() => "Yield";
        }

        public Func<AsVm, float, AsContinuationState>? GetContinuation() =>
            this is YieldResult y ? y.Continuation : null;
    }

    public delegate AsHostResult AsHostFn(AsVm vm, string name);

    /// <summary>
    /// One entry of the host-call table. The index of the entry in
    /// <see cref="AsGlobalContext.Functions"/> is the ABI ordinal: bytecode
    /// <c>CallSys</c> operands encode it as <c>-(index) - 1</c>.
    /// </summary>
    public sealed class AsHostEntry
    {
        public AsHostEntry(string name, string returnType, AsParamKind[] parameters)
        {
            Name = name;
            ReturnType = returnType;
            Parameters = parameters;
        }

        public string Name { get; }
        public string ReturnType { get; }
        public AsParamKind[] Parameters { get; }

        /// <summary>Custom implementation; null means "generic stub".</summary>
        public AsHostFn? Impl { get; set; }

        public int ArgumentBytes
        {
            get
            {
                int total = 0;
                foreach (AsParamKind kind in Parameters)
                {
                    total += AsParamKindSizes.Get(kind);
                }

                return total;
            }
        }

        public AsHostResult Invoke(AsVm vm)
        {
            if (Impl != null)
            {
                return Impl(vm, Name);
            }

            if (Parameters.Length == 0 && !HasKnownSignature)
            {
                // No declaration was recovered for this slot: consuming the
                // wrong number of arguments would corrupt the operand stack,
                // so abort the script instead of guessing.
                vm.AbortScript($"host function '{Name}' has no known signature");
                return AsHostResult.Completed;
            }

            // Generic stub: consume the declared arguments and report.
            vm.PopArguments(Parameters, Name);
            if (ReturnType == "string")
            {
                vm.SetObjectRegister(vm.PushObject(string.Empty));
            }
            else if (ReturnType != "void")
            {
                vm.ClearReturnRegisters();
            }

            vm.LogHostStub(Name);
            return AsHostResult.Completed;
        }

        /// <summary>
        /// False only for the one host slot whose declaration could not be
        /// recovered from the shipped binary (rendered as <c>giUnknown</c>).
        /// </summary>
        public bool HasKnownSignature { get; set; } = true;

        public override string ToString() => Name;
    }

    public static class AsParamKindSizes
    {
        public static int Get(AsParamKind kind)
        {
            return kind switch
            {
                AsParamKind.Float64 => 8,
                AsParamKind.Int64 or AsParamKind.Unknown => 8,
                AsParamKind.Int32 => 4,
                AsParamKind.UInt32 => 4,
                AsParamKind.Float32 => 4,
                AsParamKind.Bool => 4,
                AsParamKind.StringHandle => 4,
                _ => 4,
            };
        }
    }

    /// <summary>
    /// Host-call table + AngelScript shared globals (<c>vars</c>). The
    /// first 54 entries are the engine's standard runtime registrations and
    /// the remaining 264 are PAL4's <c>gi*</c> API, in registration order.
    /// </summary>
    public sealed class AsGlobalContext
    {
        public const int SharedGlobalCount = 48;
        internal const int SystemFunctionCount = 54;

        public AsGlobalContext()
        {
            Functions = new List<AsHostEntry>(318);
            foreach (AsHostEntry entry in AsHostTable.SystemEntries)
            {
                Functions.Add(new AsHostEntry(entry.Name, entry.ReturnType, entry.Parameters) { Impl = entry.Impl });
            }

            foreach (AsHostEntry entry in AsHostTable.GameEntries)
            {
                Functions.Add(new AsHostEntry(entry.Name, entry.ReturnType, entry.Parameters)
                {
                    HasKnownSignature = entry.Name != "giUnknown",
                });
            }

            Vars = new uint[SharedGlobalCount];
        }

        public List<AsHostEntry> Functions { get; }

        public uint[] Vars { get; }

        public AsHostEntry GetEntry(int index) => Functions[index];

        public AsHostResult Call(int index, AsVm vm)
        {
            if (index < 0 || index >= Functions.Count)
            {
                vm.AbortScript($"host function index {index} is out of range");
                return AsHostResult.Completed;
            }

            return Functions[index].Invoke(vm);
        }
    }
}
