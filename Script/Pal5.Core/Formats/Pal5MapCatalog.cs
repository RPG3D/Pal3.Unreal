namespace Pal5.Core.Formats
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using Pal5.Core.Archive;

    public sealed record Pal5MapInfo(int MapId, string Name, float[]? SunDirection, string Section)
    {
        public float? PreLit { get; init; }
        public float? DLit { get; init; }
        public float? Ambient { get; init; }
        public float? HDRExp { get; init; }
        public float? ScatterExposure { get; init; }
        public float? HDRBright { get; init; }
        public int? UseFog { get; init; }
        public float[]? VolumeFog { get; init; }
        public int? SkyRot { get; init; }
        public float? VisLenScale { get; init; }
        // Retail map theme; the title screen also plays the shushan entry (15).
        public string? DisplayName { get; init; }
        public int? MusicId { get; init; }
        public uint ScriptId { get; init; }
    }

    /// <summary>
    /// PAL5 <c>Config/Data/MapInfo.ini</c>: map id -&gt; scene name plus the
    /// per-map sun position (world-space, normalised against the map centre).
    /// </summary>
    public sealed class Pal5MapCatalog
    {
        private readonly Dictionary<int, Pal5MapInfo> _byId = new();
        private readonly Dictionary<string, Pal5MapInfo> _byName = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyDictionary<int, Pal5MapInfo> ById => _byId;

        public static Pal5MapCatalog Load(Pal5Vfs vfs)
        {
            string text = Pal5Gbk.Decode(vfs.ReadAllBytes("/Config/Data/MapInfo.ini"));
            var catalog = new Pal5MapCatalog();
            catalog.Parse(text);
            return catalog;
        }

        public Pal5MapInfo? Find(int mapId) => _byId.TryGetValue(mapId, out Pal5MapInfo? info) ? info : null;

        public Pal5MapInfo? Find(string name) => _byName.TryGetValue(name, out Pal5MapInfo? info) ? info : null;

        private void Parse(string text)
        {
            string section = string.Empty;
            int? id = null;
            string? name = null, displayName = null;
            float? sunX = null, sunY = null, sunZ = null;
            float? preLit = null, dLit = null, ambient = null, hdrExp = null, hdrBright = null, visLenScale = null;
            float? scatterExposure = null;
            int? useFog = null, skyRot = null;
            int? musicId = null;
            uint scriptId = 0;
            float[]? volumeFog = null;
            var center = (X: 2560f, Z: 2560f);

            void Flush()
            {
                if (id is int mapId && !string.IsNullOrWhiteSpace(name))
                {
                    float[]? sun = null;
                    if (sunX is float x && sunY is float y && sunZ is float z)
                    {
                        float dx = x - center.X, dy = y, dz = z - center.Z;
                        float length = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
                        if (length > 1e-3f) sun = [dx / length, dy / length, dz / length];
                    }

                    var info = new Pal5MapInfo(mapId, name!, sun, section)
                    {
                        PreLit = preLit,
                        DLit = dLit,
                        Ambient = ambient,
                        HDRExp = hdrExp,
                        HDRBright = hdrBright,
                        ScatterExposure = scatterExposure,
                        UseFog = useFog,
                        VolumeFog = volumeFog,
                        SkyRot = skyRot,
                        VisLenScale = visLenScale,
                        DisplayName = displayName,
                        MusicId = musicId,
                        ScriptId = scriptId,
                    };
                    _byId[mapId] = info;
                    _byName[name!] = info;
                }

                id = null;
                name = displayName = null;
                sunX = sunY = sunZ = null;
                preLit = dLit = ambient = hdrExp = hdrBright = visLenScale = null;
                scatterExposure = null;
                useFog = skyRot = null;
                musicId = null;
                scriptId = 0;
                volumeFog = null;
                center = (2560f, 2560f);
            }

            foreach (string rawLine in text.Split('\n'))
            {
                string line = rawLine.Trim().TrimEnd('\r');
                if (line.Length == 0) continue;
                if (line.StartsWith('['))
                {
                    Flush();
                    section = line.Trim('[', ']').Trim();
                    continue;
                }

                int equals = line.IndexOf('=');
                if (equals <= 0) continue;
                string key = line[..equals].Trim();
                string value = line[(equals + 1)..].Trim();
                switch (key)
                {
                    case "ID":
                        if (int.TryParse(value, out int parsed)) id = parsed;
                        break;
                    case "DesTxt":
                        displayName = string.IsNullOrWhiteSpace(value) ? null : value;
                        break;
                    case "Name":
                        name = value;
                        break;
                    case "sunX":
                        if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float sx)) sunX = sx;
                        break;
                    case "sunY":
                        if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float sy)) sunY = sy;
                        break;
                    case "sunZ":
                        if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float sz)) sunZ = sz;
                        break;
                    case "PreLit":
                        if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float pl)) preLit = pl;
                        break;
                    case "DLit":
                        if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float dl)) dLit = dl;
                        break;
                    case "Ambient":
                        if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float am)) ambient = am;
                        break;
                    case "HDRExp":
                        if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float he)) hdrExp = he;
                        break;
                    case "scatterExp":
                        if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float se) &&
                            float.IsFinite(se)) scatterExposure = Math.Max(0f, se * 0.01f);
                        break;
                    case "HDRBright":
                        if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float hb)) hdrBright = hb;
                        break;
                    case "UseFog":
                        if (int.TryParse(value, out int uf)) useFog = uf;
                        break;
                    case "SkyRot":
                        if (int.TryParse(value, out int sr)) skyRot = sr;
                        break;
                    case "VisLenScale":
                        if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float vl)) visLenScale = vl;
                        break;
                    case "scriptID":
                        uint.TryParse(value, out scriptId);
                        break;
                    case "MusicId":
                        if (int.TryParse(value, out int mid)) musicId = mid;
                        break;
                    case "VolumeFog":
                    {
                        string[] fog = value.Split(',');
                        if (fog.Length >= 4)
                        {
                            var values = new float[4];
                            bool ok = true;
                            for (int i = 0; i < 4; i++)
                                ok &= float.TryParse(fog[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]);
                            if (ok) volumeFog = values;
                        }

                        break;
                    }
                    case "MidMapArray":
                        string[] parts = value.Split(',');
                        if (parts.Length >= 5 &&
                            float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float sizeX) &&
                            float.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float sizeZ))
                        {
                            center = (sizeX * 0.5f, sizeZ * 0.5f);
                        }
                        break;
                }
            }

            Flush();
        }
    }
}
