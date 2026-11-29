namespace Pal4.Core.Archive
{
    using System;

    /// <summary>
    /// XXTEA (Corrected Block TEA) decryption as used by PAL4's CPK index
    /// table. The table's first 0x1000 bytes are encrypted with a 54-byte
    /// key; the remaining table bytes (if any) are stored in plain form.
    /// </summary>
    /// <remarks>
    /// Variant notes (verified against the shipped script.cpk):
    /// - data and key bytes are grouped into little-endian 32-bit words;
    /// - the key is zero-padded to at least four words, and only the first
    ///   four words are addressed by the mixing function;
    /// - the key bytes beyond the first 16 only affect the word count, which
    ///   this implementation keeps for exact compatibility.
    /// </remarks>
    internal static class XxTea
    {
        private const uint Delta = 0x9E3779B9;

        public static byte[] Decrypt(ReadOnlySpan<byte> data, ReadOnlySpan<byte> key)
        {
            if (data.Length == 0)
            {
                return Array.Empty<byte>();
            }

            int wordCount = (data.Length + 3) / 4;
            uint[] v = new uint[wordCount];
            for (int i = 0; i < data.Length; i++)
            {
                v[i >> 2] |= (uint)data[i] << ((i & 3) * 8);
            }

            int keyWords = Math.Max(4, (key.Length + 3) / 4);
            uint[] k = new uint[keyWords];
            for (int i = 0; i < key.Length; i++)
            {
                k[i >> 2] |= (uint)key[i] << ((i & 3) * 8);
            }

            int n = v.Length - 1;
            uint y = v[0];
            uint sum = unchecked(((uint)(6 + 52 / v.Length)) * Delta);
            while (sum != 0)
            {
                uint e = (sum >> 2) & 3;
                int p = n;
                while (p > 0)
                {
                    uint z = v[p - 1];
                    v[p] = unchecked(v[p] - Mix(sum, y, z, (uint)p, e, k));
                    y = v[p];
                    p--;
                }

                uint zLast = v[n];
                v[0] = unchecked(v[0] - Mix(sum, y, zLast, 0, e, k));
                y = v[0];
                sum = unchecked(sum - Delta);
            }

            // The raw variant emits whole 32-bit words (input is padded to a
            // multiple of four before encryption).
            byte[] result = new byte[v.Length * 4];
            for (int i = 0; i < result.Length; i++)
            {
                result[i] = (byte)(v[i >> 2] >> ((i & 3) * 8));
            }

            return result;
        }

        private static uint Mix(uint sum, uint y, uint z, uint p, uint e, uint[] k)
        {
            unchecked
            {
                return (((z >> 5 ^ y << 2) + (y >> 3 ^ z << 4)) ^
                        ((sum ^ y) + (k[(p & 3) ^ e] ^ z)));
            }
        }
    }
}
