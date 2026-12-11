namespace Pal5.Core.Formats
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using Pal5.Core.Archive;

    public readonly record struct Pal5GrassFrame(float U1, float V1, float U2, float V2, float HalfWidth, float Height);

    public sealed record Pal5GrassTexture(string Name, IReadOnlyList<Pal5GrassFrame> Frames)
    {
        internal static IReadOnlyDictionary<int, Pal5GrassTexture> Load(Pal5Vfs vfs)
        {
            const string path = "/Config/Data/G_textureConfig.ini";
            var textures = new Dictionary<int, Pal5GrassTexture>();
            if (!vfs.Exists(path)) return textures;

            string name = string.Empty;
            var values = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            foreach (string rawLine in Pal5Gbk.Decode(vfs.ReadAllBytes(path)).Split('\n'))
            {
                string line = rawLine.Trim();
                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    AddTexture();
                    name = line[1..^1].Trim();
                    values.Clear();
                    continue;
                }

                int equals = line.IndexOf('=');
                if (equals > 0 && float.TryParse(line[(equals + 1)..], NumberStyles.Float,
                        CultureInfo.InvariantCulture, out float value))
                    values[line[..equals].Trim()] = value;
            }

            AddTexture();
            return textures;

            void AddTexture()
            {
                if (name.Length == 0 || !values.TryGetValue("TextureID", out float textureId) ||
                    !float.IsFinite(textureId) || textureId < 0 ||
                    !values.TryGetValue("UVCount", out float count) || !(count is >= 1 and <= 64))
                    return;

                var frames = new Pal5GrassFrame[(int)count];
                for (int i = 0; i < frames.Length; i++)
                {
                    string frame = $"T{i + 1}";
                    frames[i] = new Pal5GrassFrame(
                        values.GetValueOrDefault(frame + "U1"), values.GetValueOrDefault(frame + "V1"),
                        values.GetValueOrDefault(frame + "U2"), values.GetValueOrDefault(frame + "V2"),
                        values.GetValueOrDefault(frame + "W"), values.GetValueOrDefault(frame + "H"));
                }

                textures[(int)textureId] = new Pal5GrassTexture(name, frames);
            }
        }
    }
}
