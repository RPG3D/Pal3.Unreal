namespace Pal4.Core.AngelScript
{
    /// <summary>
    /// PAL4 AngelScript bytecode opcodes (0..122) as serialized by the
    /// engine build shipped with the game. Numbering and instruction
    /// lengths were recovered from the shipped modules and cross-checked
    /// against the whole 37-module corpus.
    /// </summary>
    public enum AsOpcode : byte
    {
        Pop = 0,
        Push = 1,
        Set4 = 2,
        Rd4 = 3,
        Rdsf4 = 4,
        Wrt4 = 5,
        Mov4 = 6,
        Psf = 7,
        Movsf4 = 8,
        Swap4 = 9,
        Store4 = 10,
        Recall4 = 11,
        Call = 12,
        Ret = 13,
        Jmp = 14,
        Jz = 15,
        Jnz = 16,
        Tz = 17,
        Tnz = 18,
        Ts = 19,
        Tns = 20,
        Tp = 21,
        Tnp = 22,
        Addi = 23,
        Subi = 24,
        Muli = 25,
        Divi = 26,
        Modi = 27,
        Negi = 28,
        Cmpi = 29,
        Inci = 30,
        Deci = 31,
        I2f = 32,
        Addf = 33,
        Subf = 34,
        Mulf = 35,
        Divf = 36,
        Modf = 37,
        Negf = 38,
        Cmpf = 39,
        Incf = 40,
        Decf = 41,
        F2i = 42,
        Bnot = 43,
        Band = 44,
        Bor = 45,
        Bxor = 46,
        Bsll = 47,
        Bsrl = 48,
        Bsra = 49,
        Ui2f = 50,
        F2ui = 51,
        Cmpu = 52,
        Sb = 53,
        Sw = 54,
        Ub = 55,
        Uw = 56,
        Wrt1 = 57,
        Wrt2 = 58,
        Inci16 = 59,
        Inci8 = 60,
        Deci16 = 61,
        Deci8 = 62,
        PushZero = 63,
        Copy = 64,
        Pga = 65,
        Set8 = 66,
        Wrt8 = 67,
        Rd8 = 68,
        Negd = 69,
        Incd = 70,
        Decd = 71,
        Addd = 72,
        Subd = 73,
        Muld = 74,
        Divd = 75,
        Modd = 76,
        Swapd = 77,
        Cmpd = 78,
        D2i = 79,
        D2ui = 80,
        D2f = 81,
        I2d = 82,
        U2d = 83,
        F2d = 84,
        Jmpp = 85,
        Sret4 = 86,
        Sret8 = 87,
        Rret4 = 88,
        Rret8 = 89,
        Str = 90,
        Js = 91,
        Jns = 92,
        Jp = 93,
        Jnp = 94,
        Cmpii = 95,
        Cmpiui = 96,
        CallSys = 97,
        CallBnd = 98,
        Rdga4 = 99,
        Movga4 = 100,
        Addii = 101,
        Subii = 102,
        Cmpif = 103,
        Addif = 104,
        Subif = 105,
        Mulii = 106,
        Mulif = 107,
        Suspend = 108,
        Alloc = 109,
        Free = 110,
        LoadObj = 111,
        StoreObj = 112,
        GetObj = 113,
        RefCpy = 114,
        ChkRef = 115,
        Rd1 = 116,
        Rd2 = 117,
        GetObjRef = 118,
        GetRef = 119,
        Swap48 = 120,
        Swap84 = 121,
        ObjType = 122,
    }

    /// <summary>Instruction geometry helpers.</summary>
    public static class AsInstructionInfo
    {
        /// <summary>
        /// Total encoded instruction length in the module's instruction
        /// stream (opcode word + operands), indexed by opcode byte.
        /// Zero means "not a valid opcode in PAL4's bytecode".
        /// </summary>
        private static readonly byte[] Lengths = BuildLengths();

        private static byte[] BuildLengths()
        {
            byte[] t = new byte[256];
            // 0..63
            byte[][] head =
            {
                new byte[] { 0x06, 0x06, 0x08, 0x04, 0x06, 0x04, 0x04, 0x06, 0x06, 0x04, 0x04, 0x04, 0x08, 0x06, 0x08, 0x08 },
                new byte[] { 0x08, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04 },
                new byte[] { 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04 },
                new byte[] { 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04 },
                new byte[] { 0x06, 0x08, 0x0C, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04 },
                new byte[] { 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x06, 0x08, 0x08, 0x08, 0x08, 0x08 },
                new byte[] { 0x08, 0x08, 0x08, 0x08, 0x08, 0x08, 0x08, 0x08, 0x08, 0x08, 0x08, 0x08, 0x04, 0x0C, 0x08, 0x06 },
                new byte[] { 0x06, 0x06, 0x08, 0x04, 0x04, 0x04, 0x06, 0x06, 0x04, 0x04, 0x08, 0x00, 0x00, 0x00, 0x00, 0x00 },
            };
            int index = 0;
            foreach (byte[] row in head)
            {
                foreach (byte value in row)
                {
                    t[index++] = value;
                }
            }

            // 128..255 are unused by PAL4's build.
            return t;
        }

        public static int GetLength(byte opcode) => Lengths[opcode];

        public static bool IsValid(byte opcode) => Lengths[opcode] >= 4;
    }
}
