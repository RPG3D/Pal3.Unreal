// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Core.DataReader.Cpk
{
    using System.Runtime.InteropServices;
    using System;
    using System.Collections.Generic;

    public static class CpkConstants
    {
        public const char DirectorySeparatorChar = '\\';

        public const string FileExtension = ".cpk";
    }

    // CPK 文件头结构  32 * 4 bytes
    [StructLayout(LayoutKind.Sequential)]
    internal struct CpkHeader
    {
        // 类型标志
        [MarshalAs(UnmanagedType.U4)]
        public uint Label;

        // 版本
        [MarshalAs(UnmanagedType.U4)]
        public uint Version;

        // 文件表起始字节
        [MarshalAs(UnmanagedType.U4)]
        public uint TableStart;

        // 数据块起始地址
        [MarshalAs(UnmanagedType.U4)]
        public uint DataStart;

        // 最大文件存放个数
        [MarshalAs(UnmanagedType.U4)]
        public uint MaxFileCount;

        // 当前文件个数
        [MarshalAs(UnmanagedType.U4)]
        public uint NumberOfFiles;

        // 文件是否被整理过
        [MarshalAs(UnmanagedType.U4)]
        public uint IsFormatted;

        // 文件头大小
        [MarshalAs(UnmanagedType.U4)]
        public uint SizeOfHeader;

        // 有效Table项个数，包括有效文件和碎片
        [MarshalAs(UnmanagedType.U4)]
        public uint ValidTableNum;

        // 最大Table项个数
        [MarshalAs(UnmanagedType.U4)]
        public uint MaxTableNum;

        // 碎片数目，应该为 ValidTableNum - FileNum
        [MarshalAs(UnmanagedType.U4)]
        public uint FragmentNum;

        // 当前包大小
        [MarshalAs(UnmanagedType.U4)]
        public uint PackageSize;

        // Reserved[20] as a fixed buffer so the struct stays blittable for NativeAOT
        public unsafe fixed uint Reserved[20];
    }

    /// <summary>
    /// CpkEntry model
    /// </summary>
    public sealed class CpkEntry
    {
        /// <summary>
        /// Virtualized file system path within the CPK archive.
        /// Example: music\pi10a.mp3
        /// </summary>
        public string VirtualPath { get; }

        /// <summary>
        /// True if current entry is a directory,
        /// False if current entry is a file.
        /// </summary>
        public bool IsDirectory { get; }

        /// <summary>
        /// Non-empty child nodes if current CpkEntry is a directory.
        /// </summary>
        public IEnumerable<CpkEntry> Children { get; }

        public CpkEntry(string virtualPath, bool isDirectory)
        {
            VirtualPath = virtualPath;
            IsDirectory = isDirectory;
            Children = Array.Empty<CpkEntry>();
        }

        public CpkEntry(string virtualPath, bool isDirectory, IEnumerable<CpkEntry> children)
        {
            VirtualPath = virtualPath;
            IsDirectory = isDirectory;
            Children = children;
        }
    }

    // 0000 0000-0000 0000-0000 0000-0000 0001 (0x0001) 有效
    // 0000 0000-0000 0000-0000 0000-0000 0010 (0x0002) 目录
    // 0000 0000-0000 0000-0000 0000-0000 0100 (0x0004) 大文件
    // 0000 0000-0000 0000-0000 0000-0001 0000 (0x0010) 文件已被删除
    // 0000 0000-0000 0000-1000 0000-0000 0000 (0x8000) CRC有重复
    public enum CpkTableEntityFlag
    {
        None              =   0x0,
        IsValid           =   0x1,           // 是否是合法文件？
        IsDir             =   0x2,           // 是否是目录
        IsLargeFile       =   0x4,           // 大文件
        IsDeleted         =   0x10,          // 是否已删除
        IsNotCompressed   =   0x10000,       // 是否未压缩
    };

    // CPK 文件表结构
    [StructLayout(LayoutKind.Sequential)]
    public struct CpkTableEntity
    {
        // CRC较验
        [MarshalAs(UnmanagedType.U4)]
        public uint CRC;

        // 标志
        [MarshalAs(UnmanagedType.U4)]
        public uint Flag;

        // 父目录CRC
        [MarshalAs(UnmanagedType.U4)]
        public uint FatherCRC;

        // 开始位置
        [MarshalAs(UnmanagedType.U4)]
        public uint StartPos;

        // 压缩后长度
        [MarshalAs(UnmanagedType.U4)]
        public uint PackedSize;

        // 原文件长度
        [MarshalAs(UnmanagedType.U4)]
        public uint OriginSize;

        // 附加信息长度
        [MarshalAs(UnmanagedType.U4)]
        public uint ExtraInfoSize;

        public bool IsEmpty()
        {
            return Flag == (uint) CpkTableEntityFlag.None;
        }

        public bool IsCompressed()
        {
            return (Flag & (uint)CpkTableEntityFlag.IsNotCompressed) == 0;
        }

        public bool IsValid()
        {
            return (Flag & (uint)CpkTableEntityFlag.IsValid) != 0;
        }

        public bool IsDirectory()
        {
            return (Flag & (uint)CpkTableEntityFlag.IsDir) != 0;
        }

        public bool IsDeleted()
        {
            return (Flag & (uint)CpkTableEntityFlag.IsDeleted) != 0;
        }
    }
}
