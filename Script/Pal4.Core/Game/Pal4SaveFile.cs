namespace Pal4.Core.Game
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.IO;
    using System.Numerics;
    using System.Text;

    /// <summary>A readable PAL4 save slot (the original <c>save/N.dat</c>).</summary>
    public sealed record Pal4SaveSlot(
        int Index, string Title, uint Progress, string Scene, string Block, Vector3 Position,
        int PlaySeconds = 0, string? DataBlock = null, float? Angle = null);

    /// <summary>
    /// Reads the original PAL4 save files. Layout (verified against every slot
    /// of the Steam install):
    /// <list type="bullet">
    /// <item><c>u32 nameLength</c> + GBK area title;</item>
    /// <item>story progress (shared global 0) at <c>4 + nameLength + 36</c>;</item>
    /// <item>the ARENA object stores <c>world</c> (scene), <c>area</c>/<c>diff</c>
    /// (the block: "1".."9" for M scenes, "Q03S"/"Q06Q"/... for Q scenes);</item>
    /// <item><c>LeaderPos_X/Y/Z</c> float fields hold the player position.</item>
    /// </list>
    /// Typed fields use <c>[u32 type][u32 nameLength][name][value]</c>, where
    /// type 1 = int32, 2 = float32 and 3 = length-prefixed string.
    /// </summary>
    public static class Pal4SaveFile
    {
        private static readonly Encoding Gbk = CreateGbk();

        /// <summary>Lists <c>save/*.dat</c> beside the given gamedata folder.</summary>
        public static IReadOnlyList<Pal4SaveSlot> Enumerate(string dataRoot)
        {
            string saveDirectory = FindSaveDirectory(dataRoot);
            var slots = new List<Pal4SaveSlot>();
            try
            {
                if (!Directory.Exists(saveDirectory))
                {
                    return Array.Empty<Pal4SaveSlot>();
                }

                foreach (string path in Directory.EnumerateFiles(saveDirectory, "*.dat"))
                {
                    if (!int.TryParse(Path.GetFileNameWithoutExtension(path), out int index))
                    {
                        continue;
                    }

                    try
                    {
                        if (Read(path, index) is { } slot) slots.Add(slot);
                    }
                    catch (Exception error) when (error is IOException or InvalidDataException or
                                                   ArgumentException or UnauthorizedAccessException)
                    {
                        // A damaged, locked or half-written slot must not hide the others.
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                                           System.Security.SecurityException)
            {
                // Android without "All files access", or a revoked folder grant:
                // treat the list as empty instead of failing the title tick.
            }

            slots.Sort((a, b) => a.Index.CompareTo(b.Index));
            return slots;
        }

        /// <summary>
        /// The <c>save</c> directory for the given gamedata folder. The PC
        /// layout puts it beside <c>gamedata</c>; Android copies sometimes put
        /// it inside the data folder, so fall back to <c>gamedata/save</c>.
        /// </summary>
        public static string FindSaveDirectory(string dataRoot)
        {
            string root = Path.TrimEndingDirectorySeparator(dataRoot);
            if (string.Equals(Path.GetFileName(root), "save", StringComparison.OrdinalIgnoreCase))
            {
                return root;
            }

            string sibling = Path.Combine(Path.GetDirectoryName(root) ?? root, "save");
            if (Directory.Exists(sibling)) return sibling;
            string nested = Path.Combine(root, "save");
            return Directory.Exists(nested) ? nested : sibling;
        }

        /// <summary>The original 98x75 screenshot of a slot, or null when absent.</summary>
        public static string? ScreenshotPath(string dataRoot, int index)
        {
            string path = Path.Combine(FindSaveDirectory(dataRoot),
                index.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".png");
            return File.Exists(path) ? path : null;
        }

        public static Pal4SaveSlot? Read(string path, int index)
        {
            byte[] data = File.ReadAllBytes(path);
            if (data.Length < 64) return null;
            int nameLength = BinaryPrimitives.ReadInt32LittleEndian(data);
            if (nameLength is <= 0 or > 64 || 4 + nameLength + 40 > data.Length) return null;
            string title = Gbk.GetString(data, 4, nameLength).Trim();
            int progress = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4 + nameLength + 36));

            int arena = data.AsSpan().IndexOf("ARENA_SERIALIZE_FLAG"u8);
            string scene = string.Empty;
            string block = string.Empty;
            if (arena >= 0)
            {
                int end = Math.Min(data.Length, arena + 400);
                scene = ReadStringField(data, arena, end, "world") ?? string.Empty;
                block = ReadStringField(data, arena, end, "area") ??
                        ReadStringField(data, arena, end, "diff") ?? string.Empty;
            }

            if (scene.Length == 0) return null;
            if (block.Length == 0) block = scene;
            string dataBlock = arena >= 0 ? ReadStringField(data, arena, Math.Min(data.Length, arena + 400), "diff") ?? block : block;

            float x = ReadFloatField(data, "LeaderPos_X") ?? 0f;
            float y = ReadFloatField(data, "LeaderPos_Y") ?? 0f;
            float z = ReadFloatField(data, "LeaderPos_Z") ?? 0f;
            int playSeconds = ReadIntField(data, "ElapsedTime") ?? 0;
            return new Pal4SaveSlot(index, title, (uint)progress, scene, block,
                new Vector3(x, y, z), playSeconds, dataBlock, ReadFloatField(data, "LeaderRot_Y"));
        }

        private static string? ReadStringField(byte[] data, int start, int end, string name)
        {
            if (!TryFindField(data, start, end, name, out int type, out int valueOffset)) return null;
            if (type != 3) return null;
            if (valueOffset + 4 > end) return null;
            int length = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(valueOffset));
            if (length is < 0 or > 32 || valueOffset + 4 + length > end) return null;
            return Gbk.GetString(data, valueOffset + 4, length).Trim();
        }

        private static float? ReadFloatField(byte[] data, string name)
        {
            if (!TryFindField(data, 0, data.Length, name, out int type, out int valueOffset)) return null;
            if (type != 2 || valueOffset + 4 > data.Length) return null;
            float value = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(valueOffset));
            return float.IsFinite(value) ? value : null;
        }

        private static int? ReadIntField(byte[] data, string name)
        {
            if (!TryFindField(data, 0, data.Length, name, out int type, out int valueOffset)) return null;
            if (type != 1 || valueOffset + 4 > data.Length) return null;
            return BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(valueOffset));
        }

        private static bool TryFindField(byte[] data, int start, int end, string name,
            out int type, out int valueOffset)
        {
            type = 0;
            valueOffset = 0;
            byte[] pattern = Gbk.GetBytes(name);
            int offset = start;
            while (offset < end)
            {
                int found = data.AsSpan(offset, Math.Min(end, data.Length) - offset).IndexOf(pattern);
                if (found < 0) return false;
                found += offset;
                // Field layout: [u32 type][u32 nameLength][name][value].
                if (found >= 8 && found + pattern.Length <= data.Length &&
                    BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(found - 4)) == pattern.Length)
                {
                    uint fieldType = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(found - 8));
                    if (fieldType is 1 or 2 or 3)
                    {
                        type = (int)fieldType;
                        valueOffset = found + pattern.Length;
                        if (valueOffset < end) return true;
                    }
                }

                offset = found + 1;
            }

            return false;
        }

        private static Encoding CreateGbk()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(936);
        }
    }
}
