// Shared compatibility helpers so ModelController can build for both net10.0
// (Godot/Unreal/CLI) and netstandard2.1 (Unity 6.7 Editor/Player, C# 9).
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Reflection;
using System.Text;

#if NETSTANDARD2_1
using System.Runtime.CompilerServices;

namespace System.Runtime.CompilerServices
{
    internal static class IsExternalInit
    {
    }

    [AttributeUsage(AttributeTargets.All, Inherited = false)]
    internal sealed class RequiredMemberAttribute : Attribute
    {
    }

    [AttributeUsage(AttributeTargets.All, Inherited = false)]
    internal sealed class CompilerFeatureRequiredAttribute : Attribute
    {
        public CompilerFeatureRequiredAttribute(string featureName) => FeatureName = featureName;
        public string FeatureName { get; }
        public bool IsOptional { get; init; }
    }

    [AttributeUsage(AttributeTargets.Constructor, Inherited = false)]
    internal sealed class SetsRequiredMembersAttribute : Attribute
    {
    }
}

namespace System.Numerics
{
    internal static class BitOperations
    {
        public static int TrailingZeroCount(uint value)
        {
            if (value == 0) return 32;
            int count = 0;
            while ((value & 1) == 0)
            {
                value >>= 1;
                count++;
            }
            return count;
        }

        public static bool IsPow2(int value) => value > 0 && (value & (value - 1)) == 0;
        public static bool IsPow2(uint value) => value != 0 && (value & (value - 1)) == 0;
        public static bool IsPow2(long value) => value > 0 && (value & (value - 1)) == 0;
        public static bool IsPow2(ulong value) => value != 0 && (value & (value - 1)) == 0;

        public static int Log2(uint value)
        {
            int result = 0;
            while (value > 1)
            {
                value >>= 1;
                result++;
            }
            return result;
        }
    }
}

namespace System.IO
{
    internal static class StreamCompatExtensions
    {
        public static void ReadExactly(this Stream stream, Span<byte> buffer)
        {
            while (buffer.Length > 0)
            {
                int read = stream.Read(buffer);
                if (read <= 0) throw new EndOfStreamException();
                buffer = buffer.Slice(read);
            }
        }

        public static void ReadExactly(this Stream stream, byte[] buffer)
        {
            stream.ReadExactly(buffer.AsSpan());
        }
    }
}

namespace System.Collections.Generic
{
    /// <summary>Small min-heap compatible with the net10 PriorityQueue API used by PAL5 title timers.</summary>
    internal sealed class PriorityQueue<TElement, TPriority>
    {
        private readonly List<(TElement Element, TPriority Priority, long Sequence)> _items = new();
        private long _sequence;

        public int Count => _items.Count;
        public void Clear() { _items.Clear(); _sequence = 0; }

        public void Enqueue(TElement element, TPriority priority)
        {
            _items.Add((element, priority, _sequence++));
            int i = _items.Count - 1;
            while (i > 0)
            {
                int parent = (i - 1) / 2;
                if (!Less(_items[i], _items[parent])) break;
                (_items[i], _items[parent]) = (_items[parent], _items[i]);
                i = parent;
            }
        }

        public bool TryPeek(out TElement element, out TPriority priority)
        {
            if (_items.Count == 0) { element = default!; priority = default!; return false; }
            (element, priority, _) = _items[0];
            return true;
        }

        public TElement Dequeue()
        {
            if (_items.Count == 0) throw new InvalidOperationException("Priority queue is empty");
            TElement result = _items[0].Element;
            int last = _items.Count - 1;
            _items[0] = _items[last];
            _items.RemoveAt(last);
            int i = 0;
            while (true)
            {
                int left = i * 2 + 1;
                if (left >= _items.Count) break;
                int right = left + 1;
                int smallest = right < _items.Count && Less(_items[right], _items[left]) ? right : left;
                if (!Less(_items[smallest], _items[i])) break;
                (_items[i], _items[smallest]) = (_items[smallest], _items[i]);
                i = smallest;
            }
            return result;
        }

        public bool TryDequeue(out TElement element, out TPriority priority)
        {
            if (_items.Count == 0) { element = default!; priority = default!; return false; }
            (element, priority, _) = _items[0];
            Dequeue();
            return true;
        }

        private static bool Less((TElement Element, TPriority Priority, long Sequence) a,
            (TElement Element, TPriority Priority, long Sequence) b)
        {
            int cmp = Comparer<TPriority>.Default.Compare(a.Priority, b.Priority);
            return cmp < 0 || (cmp == 0 && a.Sequence < b.Sequence);
        }
    }
}

namespace System
{
    internal static class RandomCompatExtensions
    {
        public static float NextSingle(this Random random) => (float)random.NextDouble();
    }
}

namespace System.Linq
{
    internal static class EnumerableCompatExtensions
    {
        public static TSource MinBy<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector)
        {
            using IEnumerator<TSource> e = source.GetEnumerator();
            if (!e.MoveNext()) throw new InvalidOperationException("Sequence contains no elements");
            TSource best = e.Current;
            TKey bestKey = keySelector(best);
            while (e.MoveNext())
            {
                TSource item = e.Current;
                TKey key = keySelector(item);
                if (Comparer<TKey>.Default.Compare(key, bestKey) < 0) { best = item; bestKey = key; }
            }
            return best;
        }

        public static TSource MaxBy<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector)
        {
            using IEnumerator<TSource> e = source.GetEnumerator();
            if (!e.MoveNext()) throw new InvalidOperationException("Sequence contains no elements");
            TSource best = e.Current;
            TKey bestKey = keySelector(best);
            while (e.MoveNext())
            {
                TSource item = e.Current;
                TKey key = keySelector(item);
                if (Comparer<TKey>.Default.Compare(key, bestKey) > 0) { best = item; bestKey = key; }
            }
            return best;
        }
    }
}

namespace System.IO.Compression
{
    /// <summary>Zlib decoder over DeflateStream for netstandard2.1 (header and Adler-32 checked).</summary>
    internal sealed class ZLibStream : Stream
    {
        private readonly Stream _stream;
        private readonly Stream? _buffered;
        private readonly Stream _input;
        private readonly DeflateStream _deflate;
        private readonly bool _leaveOpen;
        private readonly long _trailerPosition;
        private uint _adlerA = 1;
        private uint _adlerB;
        private bool _trailerChecked;
        private bool _disposed;

        public ZLibStream(Stream stream, CompressionMode mode, bool leaveOpen = false)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            if (mode != CompressionMode.Decompress)
                throw new NotSupportedException("ZLibStream compatibility helper supports decompression only.");
            _stream = stream;
            _leaveOpen = leaveOpen;

            int cmf = stream.ReadByte();
            int flg = stream.ReadByte();
            if (cmf < 0 || flg < 0 || (cmf & 0x0f) != 8 || (cmf >> 4) > 7 ||
                (cmf * 256 + flg) % 31 != 0)
                throw new InvalidDataException("Invalid zlib header");
            if ((flg & 32) != 0)
            {
                for (int i = 0; i < 4; i++)
                    if (stream.ReadByte() < 0) throw new EndOfStreamException();
            }

            Stream source;
            Stream? buffered = null;
            if (stream.CanSeek)
            {
                source = stream;
            }
            else
            {
                var copy = new MemoryStream();
                stream.CopyTo(copy);
                copy.Position = 0;
                source = buffered = copy;
            }

            _buffered = buffered;
            _trailerPosition = source.Length - 4;
            if (_trailerPosition < source.Position)
                throw new InvalidDataException("Truncated zlib stream");
            _input = new BoundedReadStream(source, _trailerPosition);
            _deflate = new DeflateStream(_input, CompressionMode.Decompress, leaveOpen: true);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => _deflate.Flush();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ZLibStream));
            int read = _deflate.Read(buffer, offset, count);
            if (read == 0) CheckFinished();
            else UpdateAdler(buffer, offset, read);
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ZLibStream));
            int read = _deflate.Read(buffer);
            if (read == 0) CheckFinished();
            else UpdateAdler(buffer.Slice(0, read));
            return read;
        }

        public override int ReadByte()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ZLibStream));
            int value = _deflate.ReadByte();
            if (value < 0) CheckFinished();
            else UpdateAdler((byte)value);
            return value;
        }

        public override void CopyTo(Stream destination, int bufferSize)
        {
            if (destination == null) throw new ArgumentNullException(nameof(destination));
            if (bufferSize <= 0) throw new ArgumentOutOfRangeException(nameof(bufferSize));
            var buffer = new byte[bufferSize];
            int read;
            while ((read = Read(buffer, 0, buffer.Length)) > 0)
                destination.Write(buffer, 0, read);
        }

        private void UpdateAdler(byte[] buffer, int offset, int count)
        {
            uint a = _adlerA, b = _adlerB;
            int end = offset + count;
            for (int i = offset; i < end; i++)
            {
                a += buffer[i];
                if (a >= 65521) a -= 65521;
                b += a;
                if (b >= 65521) b -= 65521;
            }
            _adlerA = a;
            _adlerB = b;
        }

        private void UpdateAdler(ReadOnlySpan<byte> bytes)
        {
            uint a = _adlerA, b = _adlerB;
            foreach (byte value in bytes)
            {
                a += value;
                if (a >= 65521) a -= 65521;
                b += a;
                if (b >= 65521) b -= 65521;
            }
            _adlerA = a;
            _adlerB = b;
        }

        private void UpdateAdler(byte value)
        {
            uint a = _adlerA + value;
            if (a >= 65521) a -= 65521;
            uint b = _adlerB + a;
            if (b >= 65521) b -= 65521;
            _adlerA = a;
            _adlerB = b;
        }

        private void CheckFinished()
        {
            if (_trailerChecked) return;
            _trailerChecked = true;
            Stream source = _buffered ?? _stream;
            if (source.CanSeek) source.Position = _trailerPosition;
            var trailer = new byte[4];
            int total = 0;
            while (total < 4)
            {
                int read = source.Read(trailer, total, 4 - total);
                if (read <= 0) throw new InvalidDataException("Truncated zlib checksum");
                total += read;
            }
            uint expected = ((uint)trailer[0] << 24) | ((uint)trailer[1] << 16) |
                            ((uint)trailer[2] << 8) | trailer[3];
            uint actual = (_adlerB << 16) | _adlerA;
            if (expected != actual) throw new InvalidDataException("Invalid zlib checksum");
        }

        protected override void Dispose(bool disposing)
        {
            if (_disposed)
            {
                base.Dispose(disposing);
                return;
            }
            _disposed = true;
            if (disposing)
            {
                _deflate.Dispose();
                if (_buffered != null) _buffered.Dispose();
                if (!_leaveOpen) _stream.Dispose();
            }
            base.Dispose(disposing);
        }

        private sealed class BoundedReadStream : Stream
        {
            private readonly Stream _inner;
            private readonly long _limit;

            public BoundedReadStream(Stream inner, long limit)
            {
                _inner = inner;
                _limit = limit;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override int Read(byte[] buffer, int offset, int count)
            {
                long remaining = _limit - _inner.Position;
                if (remaining <= 0) return 0;
                if (count > remaining) count = (int)remaining;
                return _inner.Read(buffer, offset, count);
            }

            public override int Read(Span<byte> buffer)
            {
                long remaining = _limit - _inner.Position;
                if (remaining <= 0) return 0;
                if (buffer.Length > remaining) buffer = buffer.Slice(0, (int)remaining);
                return _inner.Read(buffer);
            }

            public override int ReadByte()
            {
                if (_inner.Position >= _limit) return -1;
                return _inner.ReadByte();
            }

            protected override void Dispose(bool disposing) { }
        }
    }
}
#endif

namespace Pal.Compat
{
    /// <summary>
    /// Unity netstandard2.1 builds use Mono's I18N code-page assemblies
    /// (Unity's System.Text.Encoding.CodePages is only a stub on IL2CPP). Modern
    /// Unity 7/IL2CPP runtimes no longer auto-register I18N encodings, so register
    /// an explicit EncodingProvider backed by the bundled I18N assemblies. .NET 10
    /// SDK targets use the built-in CodePages provider.
    /// </summary>
    internal static class TextEncodingCompat
    {
#if NETSTANDARD2_1
        private static readonly object ProviderLock = new object();
        private static bool _providerRegistered;
        private static readonly string[] MonoI18NAssemblies =
        {
            "I18N.CJK", "I18N.West", "I18N.Other", "I18N.Rare", "I18N.MidEast",
        };

        public static void RegisterCodePages()
        {
            if (_providerRegistered) return;
            lock (ProviderLock)
            {
                if (_providerRegistered) return;
                Encoding.RegisterProvider(MonoI18NEncodingProvider.Instance);
                _providerRegistered = true;
            }
        }
#else
        public static void RegisterCodePages()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }
#endif

        public static Encoding GetEncoding(int codepage)
        {
            RegisterCodePages();
#if NETSTANDARD2_1
            try
            {
                return Encoding.GetEncoding(codepage);
            }
            catch (NotSupportedException)
            {
                Encoding? encoding = MonoI18NEncodingProvider.Instance.Resolve(codepage);
                if (encoding != null) return encoding;
                throw;
            }
#else
            return Encoding.GetEncoding(codepage);
#endif
        }

#if NETSTANDARD2_1
        private sealed class MonoI18NEncodingProvider : EncodingProvider
        {
            public static readonly MonoI18NEncodingProvider Instance = new MonoI18NEncodingProvider();
            private readonly object _cacheLock = new object();
            private readonly Dictionary<int, Encoding> _cache = new Dictionary<int, Encoding>();

            public override Encoding? GetEncoding(int codepage)
            {
                lock (_cacheLock)
                {
                    if (_cache.TryGetValue(codepage, out Encoding? cached)) return cached;
                }
                Encoding? encoding = Resolve(codepage);
                if (encoding != null)
                {
                    lock (_cacheLock) _cache[codepage] = encoding;
                }
                return encoding;
            }

            public override Encoding? GetEncoding(string name)
            {
                int codepage = CodepageForName(name);
                return codepage > 0 ? GetEncoding(codepage) : null;
            }

            public Encoding? Resolve(int codepage)
            {
                if (codepage <= 0) return null;
                string typeName = "CP" + codepage.ToString(System.Globalization.CultureInfo.InvariantCulture);
                foreach (string assemblyName in MonoI18NAssemblies)
                {
                    Assembly? assembly = FindAssembly(assemblyName);
                    if (assembly == null) continue;
                    string ns = assemblyName.Substring("I18N.".Length);
                    Type? type = assembly.GetType("I18N." + ns + "." + typeName, false);
                    if (type == null || !typeof(Encoding).IsAssignableFrom(type)) continue;
                    try
                    {
                        if (Activator.CreateInstance(type, true) is Encoding encoding) return encoding;
                    }
                    catch (Exception)
                    {
                        // Try the next I18N assembly / fall back to the default provider.
                    }
                }
                return null;
            }

            private static Assembly? FindAssembly(string name)
            {
                try
                {
                    foreach (Assembly loaded in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        if (string.Equals(loaded.GetName().Name, name, StringComparison.Ordinal))
                            return loaded;
                    }
                    return Assembly.Load(new AssemblyName(name));
                }
                catch (Exception)
                {
                    return null;
                }
            }

            private static int CodepageForName(string name)
            {
                if (string.IsNullOrWhiteSpace(name)) return 0;
                switch (name.Trim().ToLowerInvariant())
                {
                    case "gbk":
                    case "gb2312":
                    case "gb_2312-80":
                    case "csgb2312":
                    case "x-gbk":
                        return 936;
                    case "gb18030":
                        return 54936;
                    case "big5":
                    case "big-5":
                    case "csbig5":
                    case "x-x-big5":
                        return 950;
                    case "shift_jis":
                    case "shift-jis":
                    case "sjis":
                    case "x-sjis":
                    case "ms_kanji":
                    case "csshiftjis":
                        return 932;
                    case "euc-kr":
                    case "euckr":
                    case "ks_c_5601-1987":
                    case "korean":
                        return 949;
                    case "iso-2022-jp":
                        return 50220;
                    default:
                        return 0;
                }
            }
        }
#endif
    }

    internal static class MathUtil
    {
        public static float CopySign(float x, float y) =>
            BitConverter.SingleToInt32Bits(y) < 0 ? -MathF.Abs(x) : MathF.Abs(x);

        public static float ReadSingleLittleEndian(ReadOnlySpan<byte> value) =>
            BitConverter.Int32BitsToSingle(System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(value));

        public static bool IsAsciiDigit(char c) => c >= '0' && c <= '9';

        public static float Lerp(float a, float b, float t) => a + (b - a) * t;
        public static void ThrowIfNull<T>(T value, string? paramName = null)
        {
            if (value is null) throw new ArgumentNullException(paramName);
        }

        public static void ThrowIfDisposed(bool disposed, object instance)
        {
            if (disposed) throw new ObjectDisposedException(instance.GetType().FullName);
        }

        public static bool ContainsAnyExcept(ReadOnlySpan<byte> value, byte expected)
        {
            foreach (byte b in value) if (b != expected) return true;
            return false;
        }

        public static void WriteSingleLittleEndian(Span<byte> destination, float value) =>
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(destination, BitConverter.SingleToInt32Bits(value));

        public static float V4(Vector4 value, int index) =>
            index == 0 ? value.X : index == 1 ? value.Y : index == 2 ? value.Z : value.W;

        public static float V3(Vector3 value, int index) =>
            index == 0 ? value.X : index == 1 ? value.Y : value.Z;

        public static void MoveFile(string source, string destination, bool overwrite)
        {
            if (!overwrite || !File.Exists(destination))
            {
                File.Move(source, destination);
                return;
            }

            try
            {
                File.Replace(source, destination, null);
                return;
            }
            catch (NotSupportedException)
            {
            }
            catch (NotImplementedException)
            {
            }

            // Fallback for runtimes without File.Replace: keep the old file
            // recoverable until the replacement has been moved into place.
            string backup = destination + ".bak";
            if (File.Exists(backup)) File.Delete(backup);
            File.Move(destination, backup);
            try
            {
                File.Move(source, destination);
            }
            catch
            {
                if (!File.Exists(destination) && File.Exists(backup))
                {
                    try { File.Move(backup, destination); } catch { }
                }
                throw;
            }
            try { File.Delete(backup); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        [ThreadStatic]
        private static Random? _sharedRandom;

        public static Random SharedRandom => _sharedRandom ??= new Random();

        public static bool IsAsciiLetterOrDigit(char c) =>
            (c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');

        public static bool IsAsciiAlphaNumeric(string text)
        {
            foreach (char c in text) if (!IsAsciiLetterOrDigit(c)) return false;
            return true;
        }

        public static string TrimEndingDirectorySeparator(string path)
        {
            if (string.IsNullOrEmpty(path)) return path;
            char end = path[^1];
            if ((end == Path.DirectorySeparatorChar || end == Path.AltDirectorySeparatorChar) &&
                path.Length > Path.GetPathRoot(path)?.Length)
            {
                return path[..^1];
            }
            return path;
        }
    }
}
