namespace Pal4.Core.Archive
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using Pal3.Core.DataReader.Cpk.Lzo;

    /// <summary>One entry of a PAL4 CPK file table.</summary>
    public sealed class Pal4CpkEntry
    {
        public uint Crc { get; init; }
        public uint Flag { get; init; }
        public uint FatherCrc { get; init; }
        public uint StartPos { get; init; }
        public uint PackedSize { get; init; }
        public uint OriginSize { get; init; }
        public uint ExtraInfoSize { get; init; }
        public string Name { get; init; } = string.Empty;

        /// <summary>Path reconstructed from the entry's parent chain.</summary>
        public string FullPath { get; set; } = string.Empty;

        public bool IsFile => (Flag & CpkFlag.IsFile) != 0;
        public bool IsDirectory => (Flag & CpkFlag.IsDir) != 0;
        public bool IsDeleted => (Flag & CpkFlag.IsDeleted) != 0;
        public bool IsCompressed => (Flag & CpkFlag.IsNotCompressed) == 0;

        public override string ToString() =>
            $"{Name} (crc={Crc:x8} flag={Flag:x8} packed={PackedSize} origin={OriginSize})";
    }

    internal static class CpkFlag
    {
        public const uint IsFile = 0x1;
        public const uint IsDir = 0x2;
        public const uint IsDeleted = 0x10;
        public const uint IsNotCompressed = 0x10000;
        public const uint Pal4Flag = 0x20000;
    }

    /// <summary>
    /// Read-only access to a PAL4 CPK archive.
    ///
    /// PAL4 uses the same CPK container as PAL3 with two differences:
    /// 1. the file table has a trailing u32 per entry (32-byte stride), and
    /// 2. the first 0x1000 bytes of the table are XXTEA-encrypted.
    /// </summary>
    public sealed class Pal4CpkArchive : IDisposable
    {
        private const uint HeaderSize = 128;
        private const uint Pal4DataStartSentinel = 0x00100080;
        private const int EncryptedTablePrefix = 0x1000;
        private const int Pal4EntrySize = 32;
        internal static ReadOnlySpan<byte> AssetKey =>
            "Vampire.C.J at Softstar Technology (ShangHai) Co., Ltd"u8;

        private static readonly Encoding Gbk;

        static Pal4CpkArchive()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            Gbk = Encoding.GetEncoding(936);
        }

        private readonly FileStream _stream;
        private readonly List<Pal4CpkEntry> _entries = new List<Pal4CpkEntry>();

        private Pal4CpkArchive(FileStream stream, string path)
        {
            _stream = stream;
            Path = path;
        }

        public string Path { get; }

        public IReadOnlyList<Pal4CpkEntry> Entries => _entries;

        public uint FileCount { get; private set; }

        public static Pal4CpkArchive Open(string path)
        {
            FileStream stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                bufferSize: 1 << 16,
                FileOptions.RandomAccess);

            Pal4CpkArchive archive = new Pal4CpkArchive(stream, path);
            try
            {
                archive.ReadTable();
                return archive;
            }
            catch
            {
                archive.Dispose();
                throw;
            }
        }

        private void ReadTable()
        {
            Span<byte> headerBytes = stackalloc byte[(int)HeaderSize];
            _stream.Position = 0;
            ReadExactly(_stream, headerBytes);

            uint label = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes.Slice(0));
            uint version = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes.Slice(4));
            uint tableStart = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes.Slice(8));
            uint dataStart = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes.Slice(12));
            uint maxFileCount = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes.Slice(16));
            uint numberOfFiles = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes.Slice(20));

            if (label != 0x1A545352)
            {
                throw new InvalidDataException(
                    $"Not a CPK archive (label=0x{label:x8})");
            }

            if (version != 1)
            {
                throw new InvalidDataException($"Unsupported CPK version {version}");
            }

            bool isPal4 = dataStart == Pal4DataStartSentinel;
            if (!isPal4)
            {
                throw new InvalidDataException(
                    $"CPK at {Path} is not a PAL4 archive (dataStart=0x{dataStart:x8}); " +
                    "only the PAL4 layout is supported");
            }

            FileCount = numberOfFiles;
            int tableBytes = (int)numberOfFiles * Pal4EntrySize;

            byte[] table = new byte[tableBytes];
            _stream.Position = tableStart;

            int encryptedBytes = Math.Min(EncryptedTablePrefix, tableBytes);
            byte[] encrypted = new byte[EncryptedTablePrefix];
            ReadExactly(_stream, encrypted);

            byte[] decrypted = XxTea.Decrypt(encrypted, AssetKey);
            Array.Copy(decrypted, table, Math.Min(decrypted.Length, encryptedBytes));

            if (tableBytes > EncryptedTablePrefix)
            {
                // The remainder of the table (beyond the encrypted prefix) is
                // stored in plain form.
                int rest = tableBytes - EncryptedTablePrefix;
                ReadExactly(_stream, table.AsSpan(EncryptedTablePrefix, rest));
            }

            _entries.Capacity = (int)numberOfFiles;
            for (int i = 0; i < numberOfFiles; i++)
            {
                int off = i * Pal4EntrySize;
                uint crc = BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(off + 0));
                uint flag = BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(off + 4));
                uint father = BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(off + 8));
                uint start = BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(off + 12));
                uint packed = BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(off + 16));
                uint origin = BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(off + 20));
                uint extra = BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(off + 24));
                // off + 28: PAL4-specific trailing u32 (unused)

                string name = ReadName(start, packed, extra);
                _entries.Add(new Pal4CpkEntry
                {
                    Crc = crc,
                    Flag = flag,
                    FatherCrc = father,
                    StartPos = start,
                    PackedSize = packed,
                    OriginSize = origin,
                    ExtraInfoSize = extra,
                    Name = name,
                });
            }

            BuildFullPaths();
        }

        private void BuildFullPaths()
        {
            Dictionary<uint, Pal4CpkEntry> byCrc = new Dictionary<uint, Pal4CpkEntry>(_entries.Count);
            foreach (Pal4CpkEntry entry in _entries)
            {
                if (entry.Crc != 0)
                {
                    byCrc[entry.Crc] = entry;
                }
            }

            foreach (Pal4CpkEntry entry in _entries)
            {
                entry.FullPath = ResolvePath(entry, byCrc);
            }
        }

        private static string ResolvePath(
            Pal4CpkEntry entry,
            Dictionary<uint, Pal4CpkEntry> byCrc)
        {
            List<string> parts = new List<string>(8);
            Pal4CpkEntry current = entry;
            for (int depth = 0; depth < 16; depth++)
            {
                if (!string.IsNullOrEmpty(current.Name))
                {
                    parts.Add(current.Name);
                }

                if (current.FatherCrc == 0 ||
                    !byCrc.TryGetValue(current.FatherCrc, out Pal4CpkEntry? parent) ||
                    ReferenceEquals(parent, current))
                {
                    break;
                }

                current = parent;
            }

            parts.Reverse();
            return string.Join("/", parts);
        }

        private string ReadName(uint startPos, uint packedSize, uint extraInfoSize)
        {
            if (extraInfoSize == 0)
            {
                return string.Empty;
            }

            byte[] raw = new byte[extraInfoSize];
            _stream.Position = startPos + packedSize;
            ReadExactly(_stream, raw);

            int length = Array.IndexOf(raw, (byte)0);
            if (length < 0)
            {
                length = raw.Length;
            }

            return Gbk.GetString(raw, 0, length);
        }

        public byte[] ReadAllBytes(Pal4CpkEntry entry)
        {
            if (entry.IsDirectory)
            {
                throw new InvalidOperationException($"'{entry.Name}' is a directory entry");
            }

            byte[] packed = new byte[entry.PackedSize];
            _stream.Position = entry.StartPos;
            ReadExactly(_stream, packed);

            if (!entry.IsCompressed)
            {
                return packed;
            }

            byte[] output = new byte[entry.OriginSize];
            MiniLzo.Decompress(packed.AsSpan(), output);
            return output;
        }

        public byte[] ReadFile(string name)
        {
            Pal4CpkEntry? entry = Find(name);
            if (entry == null)
            {
                throw new FileNotFoundException($"'{name}' not found in {Path}");
            }

            return ReadAllBytes(entry);
        }

        public void CopyFileTo(Pal4CpkEntry entry, Stream destination) =>
            CopyFileTo(entry, destination, null);

        /// <summary>
        /// Copies one entry, optionally reporting (bytesWritten, totalBytes)
        /// so callers can show a real staging progress bar.
        /// </summary>
        public void CopyFileTo(Pal4CpkEntry entry, Stream destination, Action<long, long>? progress)
        {
            if (!entry.IsFile || entry.IsDeleted)
            {
                throw new InvalidOperationException($"'{entry.Name}' is not a readable file entry");
            }

            if (entry.IsCompressed)
            {
                byte[] bytes = ReadAllBytes(entry);
                destination.Write(bytes);
                progress?.Invoke(bytes.Length, bytes.Length);
                return;
            }

            var buffer = new byte[64 * 1024];
            _stream.Position = entry.StartPos;
            uint remaining = entry.PackedSize;
            long total = entry.PackedSize;
            long written = 0;
            while (remaining > 0)
            {
                int count = (int)Math.Min(remaining, (uint)buffer.Length);
                Span<byte> chunk = buffer.AsSpan(0, count);
                ReadExactly(_stream, chunk);
                destination.Write(chunk);
                remaining -= (uint)count;
                written += count;
                progress?.Invoke(written, total);
            }
        }

        public Pal4CpkEntry? FindByPath(string path)
        {
            string normalized = path.Replace('\\', '/').Trim('/');
            foreach (Pal4CpkEntry entry in _entries)
            {
                if (string.Equals(entry.FullPath, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    return entry;
                }
            }

            return null;
        }

        public Pal4CpkEntry? Find(string name)
        {
            string leaf = name.Replace('\\', '/');
            int slash = leaf.LastIndexOf('/');
            if (slash >= 0)
            {
                leaf = leaf.Substring(slash + 1);
            }

            foreach (Pal4CpkEntry entry in _entries)
            {
                string entryLeaf = entry.Name.Replace('\\', '/');
                int entrySlash = entryLeaf.LastIndexOf('/');
                if (entrySlash >= 0)
                {
                    entryLeaf = entryLeaf.Substring(entrySlash + 1);
                }

                if (string.Equals(entryLeaf, leaf, StringComparison.OrdinalIgnoreCase))
                {
                    return entry;
                }
            }

            return null;
        }

        private static void ReadExactly(Stream stream, Span<byte> buffer)
        {
            int read = 0;
            while (read < buffer.Length)
            {
                int n = stream.Read(buffer.Slice(read));
                if (n <= 0)
                {
                    throw new EndOfStreamException(
                        $"Unexpected end of stream (wanted {buffer.Length}, got {read})");
                }

                read += n;
            }
        }

        public void Dispose() => _stream.Dispose();
    }
}
