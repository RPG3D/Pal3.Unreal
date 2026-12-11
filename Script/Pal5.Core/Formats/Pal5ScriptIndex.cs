namespace Pal5.Core.Formats
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using Pal5.Core.Archive;

    public sealed record Pal5ScriptEntry(uint Id, string Name, string RelativePath);

    /// <summary>
    /// PAL5 <c>Config/Data/scriptlist.ini</c> index. Sections map to folders
    /// under <c>script/</c>; the entry name is the file stem and also the Lua
    /// entry function (<c>7001 -&gt; script/mainline/m001_1.lua -&gt; m001_1()</c>).
    /// </summary>
    public sealed class Pal5ScriptIndex
    {
        private readonly Dictionary<uint, Pal5ScriptEntry> _byId = new();

        public IReadOnlyDictionary<uint, Pal5ScriptEntry> Entries => _byId;

        public static Pal5ScriptIndex Load(Pal5Vfs vfs)
        {
            string text = Pal5Gbk.Decode(vfs.ReadAllBytes("/Config/Data/scriptlist.ini"));
            return Parse(text);
        }

        public static Pal5ScriptIndex Parse(string text)
        {
            var index = new Pal5ScriptIndex();
            string section = ".";
            foreach (string rawLine in text.Split('\n'))
            {
                string line = rawLine.Trim().TrimEnd('\r');
                if (line.Length == 0 || line.StartsWith(';') || line.StartsWith("//")) continue;
                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    section = line[1..^1].Trim();
                    continue;
                }

                int equals = line.IndexOf('=');
                if (equals <= 0) continue;
                if (!uint.TryParse(line[..equals].Trim(), out uint id)) continue;
                string name = line[(equals + 1)..].Split(';')[0].Trim();
                if (name.Length == 0) continue;

                string relative = section == "."
                    ? $"script/{name}.lua"
                    : $"script/{section}/{name}.lua";
                index._byId[id] = new Pal5ScriptEntry(id, name, relative);
            }

            return index;
        }

        public Pal5ScriptEntry? Find(uint id) => _byId.TryGetValue(id, out Pal5ScriptEntry? entry) ? entry : null;

        public byte[] ReadSource(Pal5Vfs vfs, uint id)
        {
            Pal5ScriptEntry entry = Find(id) ?? throw new FileNotFoundException($"PAL5 script id {id} is not in scriptlist.ini");
            return vfs.ReadAllBytes("/" + entry.RelativePath.Replace('\\', '/'));
        }
    }
}
