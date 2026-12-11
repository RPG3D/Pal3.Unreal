namespace Pal5.Core.Formats
{
    using System;
    using System.Text;

    /// <summary>GBK text helpers shared by the PAL5 config and script readers.</summary>
    public static class Pal5Gbk
    {
        private static readonly Encoding Encoding = CreateEncoding();

        private static Encoding CreateEncoding()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(936);
        }

        public static Encoding Instance => Encoding;

        public static string Decode(ReadOnlySpan<byte> bytes) => Encoding.GetString(bytes);

        public static string Decode(byte[] bytes, int index, int count) => Encoding.GetString(bytes, index, count);

        /// <summary>Reads a NUL-terminated GBK string starting at <paramref name="offset"/>.</summary>
        public static string ReadCString(byte[] data, ref int offset)
        {
            int start = offset;
            while (offset < data.Length && data[offset] != 0) offset++;
            string value = Encoding.GetString(data, start, offset - start);
            if (offset < data.Length) offset++; // consume the terminator
            return value;
        }

        public static string ReadFixedString(byte[] data, int offset, int capacity)
        {
            int end = offset;
            int limit = Math.Min(data.Length, offset + capacity);
            while (end < limit && data[end] != 0) end++;
            return Encoding.GetString(data, offset, end - offset);
        }
    }
}
