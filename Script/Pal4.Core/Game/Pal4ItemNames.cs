using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Pal4.Core.Archive;

namespace Pal4.Core.Game;

/// <summary>Reads item names from the original PAL4 gameplay database.</summary>
public static class Pal4ItemNames
{
    public sealed record Catalog(IReadOnlyDictionary<int, string> Names, string RewardTemplate);

    public static Catalog Load(string dataRoot)
    {
        using var archive = Pal4CpkArchive.Open(Path.Combine(dataRoot, "database.cpk"));
        Pal4CpkEntry entry = archive.FindByPath("Pal4db.db")
            ?? throw new InvalidDataException("PAL4 gameplay database is missing.");
        using var stream = new MemoryStream(archive.ReadAllBytes(entry), writable: false);
        using var reader = new BinaryReader(stream);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding gbk = Encoding.GetEncoding(936);

        string ReadString()
        {
            uint length = reader.ReadUInt32();
            if (length > stream.Length - stream.Position) throw new InvalidDataException("Truncated PAL4 database string.");
            return gbk.GetString(reader.ReadBytes((int)length));
        }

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

        var names = new Dictionary<int, string>();
        string? rewardTemplate = null;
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
            string nameColumn = tableName == "Property" ? "PA_NAME" : itemTable ? "EA_NAME" : "STRING";
            for (int row = 0; row < rowCount; row++)
            {
                Marker(0x0132183f);
                int id = 0;
                string? name = null;
                foreach (var column in columns)
                {
                    if (column.Type == 2)
                    {
                        string value = ReadString();
                        if ((itemTable || stringTable) && column.Name == nameColumn) name = value;
                    }
                    else if (column.Type is 1 or 3)
                    {
                        int value = reader.ReadInt32();
                        if ((itemTable || stringTable) && column.Name == "ID") id = value;
                    }
                    else throw new InvalidDataException("Unsupported PAL4 database column type.");
                }
                Marker(0x01321840);
                if (itemTable && id > 0 && !string.IsNullOrWhiteSpace(name)) names[id] = name;
                if (stringTable && id == 251 && !string.IsNullOrWhiteSpace(name)) rewardTemplate = name;
            }
            Marker(0x01321842);
        }
        return new Catalog(names, rewardTemplate ?? "获得 %s × %d");
    }
}
