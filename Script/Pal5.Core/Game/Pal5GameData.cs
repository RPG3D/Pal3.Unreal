namespace Pal5.Core.Game
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using Pal5.Core.Archive;
    using Pal5.Core.Formats;

    public sealed class Pal5MapBlock
    {
        public int Row { get; init; }
        public int Column { get; init; }
        public Pal5TerrainFile Terrain { get; init; } = null!;
        public Pal5AlpFile? Alpha { get; init; }
        internal Lazy<Pal5CtrFile?>? CollisionData { get; init; }
        public Pal5CtrFile? Ctr => CollisionData?.Value;
    }

    /// <summary>
    /// Everything the PAL5 runtime needs to resolve shipped data: the asset
    /// index, script index, map catalog, config tables and the loaders for
    /// map blocks, models, animations and textures.
    /// </summary>
    public sealed class Pal5GameData
    {
        private readonly Lazy<TextureIndex> _textures;

        private Pal5GameData(Pal5Vfs vfs, Pal5Profile profile)
        {
            Vfs = vfs;
            _textures = new Lazy<TextureIndex>(() => new TextureIndex(vfs));
            Profile = profile;
        }

        public Pal5Profile Profile { get; }
        private Pal5Flash? _flash;
        public Pal5Flash Flash => _flash ??= new Pal5Flash(Vfs);
        private Pal5EffectTable? _effectTable;
        public Pal5EffectTable EffectTable => _effectTable ??= Pal5EffectTable.Load(Vfs);
        public Pal5Vfs Vfs { get; }
        public Pal5RoleIndex RoleIndex { get; private set; } = null!;
        public Pal5ScriptIndex Scripts { get; private set; } = null!;
        public Pal5MapCatalog Maps { get; private set; } = null!;
        public Pal5ConfigTables Config { get; private set; } = null!;
        public Pal5UvList UvList { get; private set; } = null!;
        private IReadOnlyList<Pal5StoryPoint>? _storySnapshots;
        public IReadOnlyList<Pal5StoryPoint> StorySnapshots =>
            _storySnapshots ??= Pal5StorySnapshots.Load(this);

        public static Pal5GameData Load(string path) => Load(Pal5Vfs.Locate(path));

        public static Pal5GameData Load(Pal5Vfs vfs)
        {
            var maps = Pal5MapCatalog.Load(vfs);
            var profile = maps.Find("mingzhou") != null ? Pal5Profile.Prequel : Pal5Profile.Original;
            var data = new Pal5GameData(vfs, profile)
            {
                RoleIndex = Pal5RoleIndex.Load(vfs),
                Scripts = Pal5ScriptIndex.Load(vfs),
                Maps = maps,
                Config = Pal5ConfigTables.Load(vfs),
                UvList = Pal5UvList.Load(vfs),
            };
            return data;
        }

        public string? MapName(int mapId) => Maps.Find(mapId)?.Name;

        public IReadOnlyList<(int Row, int Column)> MapBlocks(string mapName)
        {
            const int maxBlocks = 16;
            bool Exists(string ext, int row, int column) =>
                Vfs.Exists($"/Map/{mapName}/{mapName}_{row}_{column}.{ext}");

            var blocks = new List<(int, int)>();
            for (int row = 0; row < maxBlocks; row++)
            {
                if (!Exists("mp", row, 0)) break;
                blocks.Add((row, 0));
                for (int column = 1; column < maxBlocks; column++)
                {
                    if (!Exists("mp", row, column)) break;
                    blocks.Add((row, column));
                }
            }

            if (blocks.Count == 0) blocks.Add((0, 0));
            return blocks;
        }

        public List<Pal5MapBlock> LoadMapBlocks(string mapName)
        {
            var result = new List<Pal5MapBlock>();
            foreach ((int row, int column) in MapBlocks(mapName))
            {
                string mpPath = $"/Map/{mapName}/{mapName}_{row}_{column}.mp";
                Pal5TerrainFile terrain;
                try
                {
                    terrain = Pal5TerrainFile.Read(Vfs.ReadAllBytes(mpPath));
                }
                catch (Exception)
                {
                    continue;
                }

                Pal5AlpFile? alpha = null;
                string alpPath = $"/Map/{mapName}/alphamap_{row}_{column}.alp";
                if (Vfs.Exists(alpPath))
                {
                    try
                    {
                        alpha = Pal5AlpFile.Read(Vfs.ReadAllBytes(alpPath));
                    }
                    catch (Exception)
                    {
                        alpha = null;
                    }
                }

                // Keep compressed collision blocks off the normal render path.
                string ctrPath = $"/Map/{mapName}/{mapName}_{row}_{column}.ctr";
                var collision = new Lazy<Pal5CtrFile?>(() =>
                {
                    try { return Vfs.Exists(ctrPath) ? Pal5CtrFile.Read(Vfs.ReadAllBytes(ctrPath)) : null; }
                    catch (Exception ex) when (ex is InvalidDataException or IOException)
                    {
                        Console.WriteLine($"[PAL5] skipped {ctrPath}: {ex.Message}");
                        return null;
                    }
                });

                result.Add(new Pal5MapBlock
                {
                    Row = row,
                    Column = column,
                    Terrain = terrain,
                    Alpha = alpha,
                    CollisionData = collision,
                });
            }

            return result;
        }

        public Pal5NodFile LoadNod(string mapName)
        {
            var merged = new Pal5NodFile();
            foreach ((int row, int column) in MapBlocks(mapName))
            {
                string path = $"/Map/{mapName}/{mapName}_{row}_{column}.nod";
                if (!Vfs.Exists(path)) continue;
                try
                {
                    Pal5NodFile nod = Pal5NodFile.Read(Vfs.ReadAllBytes(path));
                    merged.Nodes.AddRange(nod.Nodes);
                }
                catch (Exception)
                {
                    // A broken object block must not hide the rest of the map.
                }
            }

            return merged;
        }

        public Pal5EnvFile? LoadEnv(string mapName)
        {
            string path = $"/Map/{mapName}/envinfo.env";
            if (!Vfs.Exists(path)) return null;
            try
            {
                return Pal5EnvFile.Read(Vfs.ReadAllBytes(path));
            }
            catch (Exception)
            {
                return null;
            }
        }

        public Pal5AssetItem? FindAsset(uint assetId) => RoleIndex.Find(assetId);

        public byte[]? LoadModel(uint assetId, out string path)
        {
            Pal5AssetItem? item = RoleIndex.Find(assetId);
            path = item?.NormalizedPath ?? string.Empty;
            if (item == null || !item.FilePath.EndsWith(".dff", StringComparison.OrdinalIgnoreCase)) return null;
            string vfsPath = "/Model/" + item.NormalizedPath;
            return Vfs.Exists(vfsPath) ? Vfs.ReadAllBytes(vfsPath) : null;
        }

        public byte[]? LoadAnimation(uint modelId, int animationId, out string path)
        {
            path = RoleIndex.AnimationPath(modelId, animationId) ?? string.Empty;
            if (path.Length == 0) return null;
            string vfsPath = "/Model/" + path;
            return Vfs.Exists(vfsPath) ? Vfs.ReadAllBytes(vfsPath) : null;
        }

        /// <summary>
        /// Resolve a DFF material texture. The DFF's texture name is a bare
        /// identifier resolved against the model's sibling directory under
        /// <c>Texture/</c>; path-qualified names (foliage atlases) resolve
        /// straight under <c>Texture/</c>.
        /// </summary>
        public string? ResolveTexturePath(string modelPath, string textureName)
        {
            if (textureName.Length == 0) return null;
            return _textures.Value.Resolve(TextureCandidates(modelPath, textureName), textureName);
        }

        // The UE loading screen warms this on a worker. CLI users pay only
        // when they actually request textures. Lazy publishes a complete index.
        public int PrepareTextureIndex() => _textures.Value.Count;

        public byte[]? LoadTexture(string modelPath, string textureName) =>
            ResolveTexturePath(modelPath, textureName) is string path ? Vfs.ReadAllBytes(path) : null;

        // A snapshot of one read-only installation. Do not share it across
        // sessions: the two games have overlapping names and different files.
        private sealed class TextureIndex
        {
            private readonly Dictionary<string, string> _paths = new(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, string> _byName = new(StringComparer.OrdinalIgnoreCase);
            public int Count => _paths.Count;

            public TextureIndex(Pal5Vfs vfs)
            {
                string root = vfs.Resolve("/Texture");
                if (!Directory.Exists(root)) return;
                foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                {
                    if (!file.EndsWith(".dds", StringComparison.OrdinalIgnoreCase)) continue;
                    string path = "/" + Path.GetRelativePath(vfs.Root, file).Replace('\\', '/');
                    string relative = file[(root.Length + 1)..].Replace('\\', '/');
                    _paths.TryAdd(relative, path);
                    // Match the old basename fallback, including the first
                    // enumerated file when a model has no local match. Some
                    // retail folders differ in spelling (morongfuren/murongfuren).
                    _byName.TryAdd(Path.GetFileNameWithoutExtension(file), path);
                }
            }

            public string? Resolve(List<string> candidates, string name)
            {
                // A missing optional normal must not trigger a case-insensitive
                // directory walk for each candidate in every material.
                foreach (string candidate in candidates)
                    if (_paths.TryGetValue(candidate.TrimStart('/'), out string? path)) return path;
                return _byName.GetValueOrDefault(name);
            }
        }

        public string TextureCandidatesFirst(string modelPath, string textureName) =>
            TextureCandidates(modelPath, textureName).FirstOrDefault() ?? string.Empty;

        private static List<string> TextureCandidates(string modelPath, string textureName)
        {
            var candidates = new List<string>();
            if (textureName.Contains('\\') || textureName.Contains('/'))
            {
                candidates.Add(textureName.Replace('\\', '/') + ".dds");
                return candidates;
            }

            string normalized = modelPath.Replace('\\', '/').TrimStart('/');
            if (normalized.StartsWith("Model/", StringComparison.OrdinalIgnoreCase))
            {
                normalized = normalized[6..];
            }

            string? folder = normalized.Contains('/') ? normalized[..normalized.LastIndexOf('/')] : null;
            if (folder != null) candidates.Add($"{folder}/{textureName}.dds");

            string fileName = normalized.Contains('/') ? normalized[(normalized.LastIndexOf('/') + 1)..] : normalized;
            if (string.Equals(fileName, "jiemian.dff", StringComparison.OrdinalIgnoreCase))
            {
                candidates.Insert(0, $"load/xianjianwu/{textureName}.dds");
            }

            if (normalized.Contains("NpcP5/", StringComparison.OrdinalIgnoreCase) && folder != null)
            {
                string character = folder[(folder.LastIndexOf('/') + 1)..];
                candidates.Add($"ArmsP5/{character}/{textureName}.dds");
                if (normalized.Contains("NpcP5/tangyoyo/", StringComparison.OrdinalIgnoreCase))
                {
                    candidates.Add($"ArmsP5/tangyurou/{textureName}.dds");
                }
            }

            if (normalized.Contains("jianzhu", StringComparison.OrdinalIgnoreCase) && folder != null)
            {
                int slash = folder.LastIndexOf('/');
                string parent = slash > 0 ? folder[..slash] : string.Empty;
                candidates.Add($"{parent}/ZhuangShi/{textureName}.dds".TrimStart('/'));
                candidates.Add($"{parent}/jianzhu/ssd/{textureName}.dds".TrimStart('/'));
            }

            return candidates;
        }

        // Both games author their title track on the UI map. PAL5 borrows
        // map 29 for lighting only, so its map theme must not drive the menu.
        public int? TitleMusicId
        {
            get
            {
                if ((Maps.Find("jiemian") ?? Maps.Find(9999))?.MusicId is int id &&
                    Config.MusicPaths.TryGetValue(id, out string? path) && Vfs.Exists("/Music/" + path))
                    return id;

                var fallback = Profile.FallbackTitleMusic;
                return Vfs.Exists("/Music/" + fallback.Path) ? fallback.Id : null;
            }
        }

        public byte[]? LoadMusic(int musicId)
        {
            if (Config.MusicPaths.TryGetValue(musicId, out string? relative) && Vfs.Exists("/Music/" + relative))
                return Vfs.ReadAllBytes("/Music/" + relative);
            var fallback = Profile.FallbackTitleMusic;
            return musicId == fallback.Id && Vfs.Exists("/Music/" + fallback.Path)
                ? Vfs.ReadAllBytes("/Music/" + fallback.Path) : null;
        }

        public byte[]? LoadSound(int soundId)
        {
            if (!Config.SoundPaths.TryGetValue(soundId, out string? relative)) return null;
            string path = "/Sound/" + relative;
            return Vfs.Exists(path) ? Vfs.ReadAllBytes(path) : null;
        }

        public byte[]? LoadMovie(int movieId)
        {
            string path = $"/Movie/{movieId}.bik";
            return Vfs.Exists(path) ? Vfs.ReadAllBytes(path) : null;
        }

        private string UiPath(string filename)
        {
            if (Profile == Pal5Profile.Prequel && Vfs.Exists("/Texture/UI/UIP5W/" + filename))
                return "/Texture/UI/UIP5W/" + filename;
            return "/Texture/UI/UIP5/" + filename;
        }

        public string? OverlayPath(int id) =>
            id > 0 ? FindOverlay([id + "@", id.ToString()]) : null;

        public string? OverlayPath(string name) => FindOverlay([name, name + "@"]);

        private string? FindOverlay(string[] candidates)
        {
            foreach (string candidate in candidates)
            {
                string dds = UiPath(candidate + ".dds");
                if (Vfs.Exists(dds)) return dds;
                string tga = UiPath(candidate + ".tga");
                if (Vfs.Exists(tga)) return tga;
            }
            return null;
        }

        // Retail voices have numeric filenames. Keep misses constant-time:
        // Vfs.Resolve on a missing file would enumerate the entire speech directory.
        public string SpeechPath(int stringId)
        {
            string extension = Profile == Pal5Profile.Prequel ? "mp3" : "wav";
            return Path.Combine(Vfs.Root, "Sound", "speech", $"{stringId}.{extension}");
        }

        public string? UiImagePath(string name)
        {
            // uvlist atlases include their directory below Texture/ (e.g.
            // Effect\LHuiling\EXW_Chapter01_shi@ or Effect\Screen\...).
            string normalized = name.Replace('\\', '/');
            if (normalized.Contains('/'))
            {
                string direct = "/Texture/" + (normalized.EndsWith(".dds", StringComparison.OrdinalIgnoreCase)
                    ? normalized : normalized + ".dds");
                if (Vfs.Exists(direct)) return direct;
            }
            string fileName = Path.GetFileName(normalized);
            string path = UiPath(fileName + ".dds");
            if (Vfs.Exists(path)) return path;
            // Title logo/button effect sheets (EXJ_BTJM_*) live outside UIP5.
            path = $"/Texture/Effect/Screen/{fileName}.dds";
            return Vfs.Exists(path) ? path : null;
        }

        public string? GrassTexturePath(Pal5GrassTexture texture)
        {
            string path = $"/Texture/grass/{texture.Name}.dds";
            return Vfs.Exists(path) ? path : null;
        }

        public string? TerrainTexturePath(int textureId)
        {
            string? name = Config.TerrainTexture(textureId);
            if (name == null) return null;
            string path = $"/Texture/TerrainTexture/{name}.dds";
            return Vfs.Exists(path) ? path : null;
        }

        public Pal5AssetItem? SkyboxAsset(Pal5EnvFile? env)
        {
            uint? id = env?.SkyboxAssetId;
            return id is uint assetId ? RoleIndex.Find(assetId) : null;
        }
    }
}
