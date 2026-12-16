using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Pal4.Core.Archive;

namespace Pal4.Core.Game;

/// <summary>HUD strings read together in a single pass over the original Pal4db.db.</summary>
public sealed class Pal4GameText
{
    private readonly Dictionary<int, string> _names = new();
    private readonly SortedList<uint, string> _mainQuests = new();
    public IReadOnlyDictionary<int, string> Names => _names;
    public string RewardTemplate { get; private set; } = "获得 %s × %d";

    // Mission.TRUNK 0 uses global 0. QUEST_ID is a lower bound, not an exact key.
    // Keep empty rows: the last threshold clears the objective after the ending.
    public string MainQuestHint(uint progress)
    {
        int lo = 0, hi = _mainQuests.Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (_mainQuests.Keys[mid] <= progress) lo = mid + 1;
            else hi = mid;
        }
        return lo == 0 ? string.Empty : _mainQuests.Values[lo - 1];
    }

    public static Pal4GameText Load(string dataRoot)
    {
        using var archive = Pal4CpkArchive.Open(Path.Combine(dataRoot, "database.cpk"));
        Pal4CpkEntry entry = archive.FindByPath("Pal4db.db")
            ?? throw new InvalidDataException("PAL4 gameplay database is missing.");
        using var stream = new MemoryStream(archive.ReadAllBytes(entry), writable: false);
        using var reader = new BinaryReader(stream);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding gbk = Encoding.GetEncoding(936);

        int StringLength()
        {
            uint length = reader.ReadUInt32();
            if (length > stream.Length - stream.Position) throw new InvalidDataException("Truncated PAL4 database string.");
            return (int)length;
        }

        string ReadString() => gbk.GetString(reader.ReadBytes(StringLength()));

        int ReadCount()
        {
            uint count = reader.ReadUInt32();
            if (count > (stream.Length - stream.Position) / 4) throw new InvalidDataException("Invalid PAL4 database count.");
            return (int)count;
        }

        void Marker(uint expected)
        {
            if (reader.ReadUInt32() != expected) throw new InvalidDataException("Invalid PAL4 database marker.");
        }

        if (ReadString() != "GAME_DB_FLAG") throw new InvalidDataException("Invalid PAL4 database.");
        Marker(0x01321844);
        int enumCount = ReadCount();
        for (int i = 0; i < enumCount; i++)
        {
            ReadString();
            Marker(0x0132188f);
            ReadString();
            int values = ReadCount();
            for (int j = 0; j < values; j++)
            {
                reader.ReadInt32();
                ReadString();
            }
            Marker(0x01321890);
        }

        var catalog = new Pal4GameText();
        int tableCount = ReadCount();
        for (int i = 0; i < tableCount; i++)
        {
            string tableName = ReadString();
            Marker(0x01321841);
            ReadString();
            ReadString();
            reader.ReadUInt32();
            int columnCount = ReadCount();
            int rowCount = ReadCount();
            var columns = new (string Name, uint Type)[columnCount];
            for (int j = 0; j < columnCount; j++)
            {
                columns[j] = (ReadString(), reader.ReadUInt32());
                ReadString();
                ReadString();
            }

            bool itemTable = tableName is "Property" or "Equip";
            bool stringTable = tableName == "GameString";
            bool mission = tableName == "Mission";
            string nameColumn = tableName == "Property" ? "PA_NAME" : itemTable ? "EA_NAME" : "STRING";
            for (int row = 0; row < rowCount; row++)
            {
                Marker(0x0132183f);
                int id = 0, trunk = -1, threshold = -1;
                string? description = null;
                string? name = null;
                foreach (var column in columns)
                {
                    if (column.Type == 2)
                    {
                        if ((itemTable || stringTable) && column.Name == nameColumn) name = ReadString();
                        else if (mission && column.Name == "DESCRIPTION") description = ReadString();
                        else stream.Seek(StringLength(), SeekOrigin.Current);
                    }
                    else if (column.Type is 1 or 3)
                    {
                        int value = reader.ReadInt32();
                        if ((itemTable || stringTable) && column.Name == "ID") id = value;
                        else if (mission && column.Name == "TRUNK") trunk = value;
                        else if (mission && column.Name == "QUEST_ID") threshold = value;
                    }
                    else throw new InvalidDataException("Unsupported PAL4 database column type.");
                }
                Marker(0x01321840);
                if (itemTable && id > 0 && !string.IsNullOrWhiteSpace(name)) catalog._names[id] = name;
                if (stringTable && id == 251 && !string.IsNullOrWhiteSpace(name)) catalog.RewardTemplate = name;
                if (mission && trunk == 0 && threshold >= 0 && description != null)
                    catalog._mainQuests[(uint)threshold] = description.Trim();
            }
            Marker(0x01321842);
        }
        return catalog;
    }
}
