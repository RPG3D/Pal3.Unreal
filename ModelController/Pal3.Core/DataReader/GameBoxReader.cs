// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Core.DataReader
{
    using System;
    using System.IO;
    using System.Runtime.CompilerServices;
    using System.Text;
    using Primitives;

    // GameBox stores fixed-size character fields as raw bytes, even in multibyte locales.
    public sealed class GameBoxReader(Stream stream) : BinaryReader(stream)
    {
        public GameBoxReader(byte[] data) : this(new MemoryStream(data)) { }

        public long Position => BaseStream.Position;
        public long Length => BaseStream.Length;
        public void Seek(long offset, SeekOrigin origin) => BaseStream.Seek(offset, origin);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float[] ReadSingles(int count)
        {
            var array = new float[count];
            for (var i = 0; i < count; i++)
            {
                array[i] = ReadSingle();
            }
            return array;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public short[] ReadInt16s(int count)
        {
            var array = new short[count];
            for (var i = 0; i < count; i++)
            {
                array[i] = ReadInt16();
            }
            return array;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ushort[] ReadUInt16s(int count)
        {
            var array = new ushort[count];
            for (var i = 0; i < count; i++)
            {
                array[i] = ReadUInt16();
            }
            return array;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int[] ReadInt32s(int count)
        {
            var array = new int[count];
            for (var i = 0; i < count; i++)
            {
                array[i] = ReadInt32();
            }
            return array;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint[] ReadUInt32s(int count)
        {
            var array = new uint[count];
            for (var i = 0; i < count; i++)
            {
                array[i] = ReadUInt32();
            }
            return array;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T[] ReadEnums<T>(int count) where T : Enum
        {
            var array = new T[count];
            for (var i = 0; i < count; i++)
            {
                array[i] = (T)Enum.ToObject(typeof(T), ReadInt32());
            }
            return array;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override char[] ReadChars(int count)
        {
            return Encoding.ASCII.GetChars(ReadBytes(count));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public string ReadString(int count) => new (ReadChars(count));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public string ReadString(int count, int codepage)
        {
            var strBytes = ReadBytes(count);
            int length = Array.IndexOf(strBytes, (byte)0);
            if (length == -1) length = strBytes.Length; // If no null byte is found, use the full length
            return Pal.Compat.TextEncodingCompat.GetEncoding(codepage).GetString(strBytes, 0, length);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public GameBoxVector2 ReadGameBoxVector2() => new (ReadSingle(), ReadSingle());

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public GameBoxVector2[] ReadGameBoxVector2s(int count)
        {
            var array = new GameBoxVector2[count];
            for (var i = 0; i < count; i++)
            {
                array[i] = ReadGameBoxVector2();
            }
            return array;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public GameBoxVector3 ReadGameBoxVector3() => new (ReadSingle(), ReadSingle(), ReadSingle());

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public GameBoxVector3[] ReadGameBoxVector3s(int count)
        {
            var array = new GameBoxVector3[count];
            for (var i = 0; i < count; i++)
            {
                array[i] = ReadGameBoxVector3();
            }
            return array;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Color32 ReadColor32() => new (ReadByte(), ReadByte(), ReadByte(), ReadByte());

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Color ReadColor() => new (ReadSingle(), ReadSingle(), ReadSingle(), ReadSingle());

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public object Read(Type type)
        {
            return type switch
            {
                not null when type == typeof(bool) => ReadBoolean(),
                not null when type == typeof(byte) => ReadByte(),
                not null when type == typeof(short) => ReadInt16(),
                not null when type == typeof(ushort) => ReadUInt16(),
                not null when type == typeof(int) => ReadInt32(),
                not null when type == typeof(uint) => ReadUInt32(),
                not null when type == typeof(long) => ReadInt64(),
                not null when type == typeof(ulong) => ReadUInt64(),
                not null when type == typeof(float) => ReadSingle(),
                not null when type == typeof(double) => ReadDouble(),
                not null when type == typeof(GameBoxVector2) => ReadGameBoxVector2(),
                not null when type == typeof(GameBoxVector3) => ReadGameBoxVector3(),
                not null when type == typeof(Color32) => ReadColor32(),
                not null when type == typeof(Color) => ReadColor(),
                _ => throw new NotSupportedException($"Type {type} is not supported.")
            };
        }
    }

    /// <summary>
    /// File reader interface for reading data from binary file
    /// using <see cref="GameBoxReader"/>.
    /// </summary>
    /// <typeparam name="T">File type</typeparam>
    public interface IFileReader<out T>
    {
        public T Read(GameBoxReader reader, int codepage);

        public T Read(byte[] data, int codepage)
        {
            using var reader = new GameBoxReader(data);

            return Read(reader, codepage);
        }

        public T Read(Stream stream, int codepage)
        {
            using var reader = new GameBoxReader(stream);

            return Read(reader, codepage);
        }
    }
}
