namespace Pal5.Core.Archive
{
    using System;
    using System.IO;

    /// <summary>
    /// Read-only view of a PAL5 installation. The Steam release ships the
    /// archive contents unpacked (<c>Config/</c>, <c>Map/</c>, <c>Model/</c>,
    /// <c>script/</c>, ...), so a path lookup is a file read under the install
    /// root. VFS paths use forward slashes; stored asset paths use backslashes
    /// and are normalised on the way in.
    /// </summary>
    public sealed class Pal5Vfs
    {
        public Pal5Vfs(string root)
        {
            if (string.IsNullOrWhiteSpace(root)) throw new ArgumentException("PAL5 root is empty", nameof(root));
            Root = Path.GetFullPath(root);
            if (!Directory.Exists(Root)) throw new DirectoryNotFoundException($"PAL5 data root not found: {Root}");
        }

        public string Root { get; }

        public static Pal5Vfs Locate(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("PAL5 data path is empty", nameof(path));
            string full = Path.GetFullPath(path);
            // Accept either the install root or a parent that contains it.
            if (Directory.Exists(Path.Combine(full, "Config", "Data"))) return new Pal5Vfs(full);
            if (Directory.Exists(Path.Combine(full, "gamedata", "Config", "Data")))
            {
                return new Pal5Vfs(Path.Combine(full, "gamedata"));
            }

            return new Pal5Vfs(full);
        }

        public string Resolve(string vfsPath)
        {
            string relative = vfsPath.Replace('\\', '/').TrimStart('/');
            string direct = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(direct) || Directory.Exists(direct)) return direct;

            // Linux/macOS case-sensitive filesystems: walk each segment.
            string current = Root;
            foreach (string segment in relative.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                string candidate = Path.Combine(current, segment);
                if (File.Exists(candidate) || Directory.Exists(candidate))
                {
                    current = candidate;
                    continue;
                }

                string? match = null;
                if (Directory.Exists(current))
                {
                    foreach (string entry in Directory.EnumerateFileSystemEntries(current))
                    {
                        if (string.Equals(Path.GetFileName(entry), segment, StringComparison.OrdinalIgnoreCase))
                        {
                            match = entry;
                            break;
                        }
                    }
                }

                if (match == null) return direct;
                current = match;
            }

            return current;
        }

        public bool Exists(string vfsPath) => File.Exists(Resolve(vfsPath));

        public byte[] ReadAllBytes(string vfsPath)
        {
            string path = Resolve(vfsPath);
            if (!File.Exists(path)) throw new FileNotFoundException($"PAL5 asset not found: {vfsPath}", path);
            return File.ReadAllBytes(path);
        }

        public Stream OpenRead(string vfsPath)
        {
            string path = Resolve(vfsPath);
            if (!File.Exists(path)) throw new FileNotFoundException($"PAL5 asset not found: {vfsPath}", path);
            return File.OpenRead(path);
        }
    }
}
