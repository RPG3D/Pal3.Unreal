namespace Pal4.Core.AngelScript
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Host-call table: the 54 AngelScript runtime entries followed by the
    /// game's 264 <c>gi*</c> registrations (generated from the shipped
    /// binary's declaration strings). Index order is the ABI.
    /// </summary>
    public static partial class AsHostTable
    {
        /// <summary>
        /// Engine/runtime registrations (indices 0..53). Only the string and
        /// math families are exercised by PAL4 scripts; the array/GC/struct
        /// generics are never called and carry no known signature.
        /// </summary>
        internal static readonly AsHostEntry[] SystemEntries = BuildSystemEntries();

        private static AsHostEntry[] BuildSystemEntries()
        {
            List<AsHostEntry> entries = new List<AsHostEntry>(54);

            void AddUnknown(string name)
            {
                entries.Add(new AsHostEntry(name, "void", Array.Empty<AsParamKind>())
                {
                    HasKnownSignature = false,
                });
            }

            void Add(string name, string returnType, AsParamKind[] parameters, AsHostFn impl)
            {
                entries.Add(new AsHostEntry(name, returnType, parameters) { Impl = impl });
            }

            // Array/GC/struct generics: registered by AngelScript itself,
            // never referenced by PAL4 scripts.
            AddUnknown("ArrayObjectConstructor_Generic");
            AddUnknown("ArrayObjectConstructor2_Generic");
            AddUnknown("GCObject_AddRef_Generic");
            AddUnknown("GCObject_Release_Generic");
            AddUnknown("ArrayObjectAssignment_Generic");
            AddUnknown("ArrayObjectAt_Generic");
            AddUnknown("ArrayObjectAt_Generic");
            AddUnknown("ArrayObjectLength_Generic");
            AddUnknown("ArrayObjectResize_Generic");
            AddUnknown("ScriptStruct_Construct_Generic");
            AddUnknown("GCObject_AddRef_Generic");
            AddUnknown("GCObject_Release_Generic");
            AddUnknown("ScriptStruct_Assignment_Generic");

            // string object support.
            AddUnknown("string.ConstructString");
            AddUnknown("string.AddRef");
            AddUnknown("string.Release");
            Add("string.operator=", "string", new[] { AsParamKind.StringHandle }, StringAssign);
            Add("string.operator+=", "string", new[] { AsParamKind.StringHandle }, StringAppendAssign);
            Add("string@", "string", new[] { AsParamKind.UInt32, AsParamKind.UInt32 }, StringFactory);
            AddUnknown("string::operator==");
            AddUnknown("string::operator!=");
            AddUnknown("string::operator<=");
            AddUnknown("string::operator>=");
            AddUnknown("string::operator <");
            AddUnknown("string::operator >");
            Add("string::operator +", "string",
                new[] { AsParamKind.StringHandle, AsParamKind.StringHandle }, StringConcat);
            AddUnknown("string.charat");
            AddUnknown("string.chatat_const");
            AddUnknown("string.length");
            AddUnknown("string.AssignDoubleToString");
            AddUnknown("string.AddAssignDoubleToString");
            AddUnknown("string::AddStringDouble");
            AddUnknown("string::AddDoubleString");
            Add("string.AssignIntToString", "string", new[] { AsParamKind.Int32 }, StringAssignInt);
            Add("string.AddAssignIntToString", "string", new[] { AsParamKind.Int32 }, StringAppendInt);
            AddUnknown("string::AddStringInt");
            AddUnknown("string::AddIntString");
            AddUnknown("string.AssignUIntToString");
            AddUnknown("string.AddAssignUIntToString");
            AddUnknown("string::AddStringUInt");
            AddUnknown("string::AddUIntString");
            AddUnknown("string.AssignBitsToString");
            AddUnknown("string.AddAssignBitsToString");
            AddUnknown("string::AddStringBits");
            AddUnknown("string::AddBitsString");

            // math.
            Add("abs", "int", new[] { AsParamKind.Int32 }, Abs);
            Add("fabs", "double", new[] { AsParamKind.Float64 }, Fabs);
            Add("sqrtf", "float", new[] { AsParamKind.Float32 }, SqrtF);
            Add("sinf", "float", new[] { AsParamKind.Float32 }, SinF);
            Add("cosf", "float", new[] { AsParamKind.Float32 }, CosF);
            Add("acosf", "float", new[] { AsParamKind.Float32 }, AcosF);
            Add("asinf", "float", new[] { AsParamKind.Float32 }, AsinF);
            Add("tanf", "float", new[] { AsParamKind.Float32 }, TanF);
            Add("atanf", "float", new[] { AsParamKind.Float32 }, AtanF);

            if (entries.Count != 54)
            {
                throw new InvalidOperationException(
                    $"system host table must have 54 entries, has {entries.Count}");
            }

            return entries.ToArray();
        }

        // ---- string object support ----------------------------------------

        private static AsHostResult StringFactory(AsVm vm, string name)
        {
            vm.PopU32(); // length (unused by the factory)
            uint stringId = vm.PopU32();

            string value = string.Empty;
            AsModule? module = vm.Module;
            if (module != null && stringId < (uint)module.Strings.Count)
            {
                value = module.Strings[(int)stringId];
            }
            else
            {
                vm.Log?.Invoke($"[as] string@: string id {stringId} out of range");
            }

            vm.SetObjectRegister(vm.PushObject(value));
            return AsHostResult.Completed;
        }

        private static AsHostResult StringAssign(AsVm vm, string name)
        {
            return StringBinary(vm, name, (destination, source) => source);
        }

        private static AsHostResult StringAppendAssign(AsVm vm, string name)
        {
            return StringBinary(vm, name, (destination, source) => destination + source);
        }

        private static AsHostResult StringBinary(
            AsVm vm,
            string name,
            Func<string, string, string> operation)
        {
            uint sourceWord = vm.PopU32();
            uint destinationWord = vm.PeekU32();

            int? destination = vm.ResolveObjectIndex(destinationWord);
            int? source = vm.ResolveObjectIndex(sourceWord);
            if (source == null || source == destination)
            {
                // `s = "literal"` leaves the temporary in the object register
                // and the stack slot names the destination again.
                int robj = vm.ObjectRegisterValue;
                source = vm.GetObject(robj) != null ? robj : null;
            }

            if (destination == null || source == null)
            {
                vm.Log?.Invoke(
                    $"[as] {name}: unresolved object operands (dst={destinationWord:x}, src={sourceWord:x})");
                return AsHostResult.Completed;
            }

            string value = vm.GetObject(destination.Value) ?? string.Empty;
            value = operation(value, vm.GetObject(source.Value) ?? string.Empty);
            vm.SetObject(destination.Value, value);
            vm.SetObjectRegister(destination.Value);
            return AsHostResult.Completed;
        }

        private static AsHostResult StringConcat(AsVm vm, string name)
        {
            uint rightWord = vm.PopU32();
            uint leftWord = vm.PopU32();

            int? right = vm.ResolveObjectIndex(rightWord);
            int? left = vm.ResolveObjectIndex(leftWord);
            if (left == null || right == null)
            {
                vm.Log?.Invoke($"[as] {name}: unresolved operands");
                return AsHostResult.Completed;
            }

            string result = (vm.GetObject(left.Value) ?? string.Empty) +
                            (vm.GetObject(right.Value) ?? string.Empty);
            vm.SetObjectRegister(vm.PushObject(result));
            return AsHostResult.Completed;
        }

        private static AsHostResult StringAssignInt(AsVm vm, string name)
        {
            int value = vm.PopI32();
            uint destinationWord = vm.PeekU32();
            int? destination = vm.ResolveObjectIndex(destinationWord);
            if (destination == null)
            {
                vm.Log?.Invoke($"[as] {name}: unresolved destination");
                return AsHostResult.Completed;
            }

            vm.SetObject(destination.Value, value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            vm.SetObjectRegister(destination.Value);
            return AsHostResult.Completed;
        }

        private static AsHostResult StringAppendInt(AsVm vm, string name)
        {
            int value = vm.PopI32();
            uint destinationWord = vm.PeekU32();
            int? destination = vm.ResolveObjectIndex(destinationWord);
            if (destination == null)
            {
                vm.Log?.Invoke($"[as] {name}: unresolved destination");
                return AsHostResult.Completed;
            }

            string current = vm.GetObject(destination.Value) ?? string.Empty;
            vm.SetObject(
                destination.Value,
                current + value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            vm.SetObjectRegister(destination.Value);
            return AsHostResult.Completed;
        }

        // ---- math ---------------------------------------------------------

        private static AsHostResult Abs(AsVm vm, string name)
        {
            int value = vm.PopI32();
            vm.SetReturnI32(value < 0 ? unchecked(-value) : value);
            return AsHostResult.Completed;
        }

        private static AsHostResult Fabs(AsVm vm, string name)
        {
            vm.SetReturnF64(Math.Abs(vm.PopF64()));
            return AsHostResult.Completed;
        }

        private static AsHostResult SqrtF(AsVm vm, string name)
        {
            vm.SetReturnF32(MathF.Sqrt(vm.PopF32()));
            return AsHostResult.Completed;
        }

        private static AsHostResult SinF(AsVm vm, string name)
        {
            vm.SetReturnF32(MathF.Sin(vm.PopF32()));
            return AsHostResult.Completed;
        }

        private static AsHostResult CosF(AsVm vm, string name)
        {
            vm.SetReturnF32(MathF.Cos(vm.PopF32()));
            return AsHostResult.Completed;
        }

        private static AsHostResult AcosF(AsVm vm, string name)
        {
            vm.SetReturnF32(MathF.Acos(vm.PopF32()));
            return AsHostResult.Completed;
        }

        private static AsHostResult AsinF(AsVm vm, string name)
        {
            vm.SetReturnF32(MathF.Asin(vm.PopF32()));
            return AsHostResult.Completed;
        }

        private static AsHostResult TanF(AsVm vm, string name)
        {
            vm.SetReturnF32(MathF.Tan(vm.PopF32()));
            return AsHostResult.Completed;
        }

        private static AsHostResult AtanF(AsVm vm, string name)
        {
            vm.SetReturnF32(MathF.Atan(vm.PopF32()));
            return AsHostResult.Completed;
        }
    }
}
