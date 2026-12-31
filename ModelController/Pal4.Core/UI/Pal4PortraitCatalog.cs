namespace Pal4.Core.UI
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Xml;
    using System.Xml.Linq;
    using Pal4.Core.Archive;

    public readonly record struct Pal4PortraitSlice(string AtlasPath, int X, int Y, int Width, int Height);

    /// <summary>
    /// Shared parser for PAL4 ui.cpk portrait/*.imageset files. Views only
    /// decode/crop the atlas texture and apply their engine UV convention.
    /// </summary>
    public sealed class Pal4PortraitCatalog
    {
        private readonly Dictionary<string, Pal4PortraitSlice> _portraits =
            new(StringComparer.OrdinalIgnoreCase);

        private Pal4PortraitCatalog() { }

        public IReadOnlyDictionary<string, Pal4PortraitSlice> Portraits => _portraits;

        public static Pal4PortraitCatalog Load(Pal4CpkArchive archive)
        {
            var catalog = new Pal4PortraitCatalog();
            foreach (Pal4CpkEntry entry in archive.Entries)
            {
                if (!entry.IsFile || entry.IsDeleted ||
                    !entry.FullPath.StartsWith("portrait/", StringComparison.OrdinalIgnoreCase) ||
                    !entry.FullPath.EndsWith(".imageset", StringComparison.OrdinalIgnoreCase))
                    continue;
                using var stream = new MemoryStream(archive.ReadAllBytes(entry), writable: false);
                using var reader = XmlReader.Create(stream,
                    new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
                XElement? sheet = XDocument.Load(reader).Root;
                string? imageFile = (string?)sheet?.Attribute("Imagefile");
                if (sheet?.Name != "Imageset" || string.IsNullOrEmpty(imageFile)) continue;
                string atlas = "imagesets/" + Path.GetFileName(imageFile.Replace('\\', '/'));
                foreach (XElement image in sheet.Elements("Image"))
                {
                    string? name = (string?)image.Attribute("Name");
                    int x = ParseInt((string?)image.Attribute("XPos"), -1);
                    int y = ParseInt((string?)image.Attribute("YPos"), -1);
                    int width = ParseInt((string?)image.Attribute("Width"), 0);
                    int height = ParseInt((string?)image.Attribute("Height"), 0);
                    if (!string.IsNullOrEmpty(name) && x >= 0 && y >= 0 && width > 0 && height > 0)
                        catalog._portraits[name] = new Pal4PortraitSlice(atlas, x, y, width, height);
                }
            }
            return catalog;
        }

        public bool TryGet(string? name, out Pal4PortraitSlice slice)
        {
            if (string.IsNullOrEmpty(name))
            {
                slice = default;
                return false;
            }
            return _portraits.TryGetValue(name, out slice);
        }

        private static int ParseInt(string? value, int fallback) =>
            int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
                ? parsed : fallback;
    }
}
