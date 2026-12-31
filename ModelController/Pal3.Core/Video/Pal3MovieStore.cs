using System;
using System.Collections.Generic;
using System.IO;
using Pal3.Core.Contract.Constants;
using Pal3.Core.DataReader.Cpk;
using Pal3.Core.FileSystem;

namespace Pal3.Core.Video
{
    /// <summary>
    /// Resolves PAL3/PAL3A movies from loose movie folders or the original
    /// movie.cpk / movie_end.cpk archives. Godot decodes the Bink bytes directly
    /// in memory; Unity/Unreal can also use the ready-video lookup.
    /// </summary>
    public sealed class Pal3MovieStore : IDisposable
    {
        private readonly string _root;
        private readonly int _codepage;
        private CpkFileSystem? _movies;
        private bool _moviesInitialized;
        private string[] _looseFolders = Array.Empty<string>();

        public Pal3MovieStore(string root, int codepage)
        {
            _root = root ?? throw new ArgumentNullException(nameof(root));
            _codepage = codepage;
        }

        public string Root => _root;

        public void Invalidate()
        {
            _looseFolders = Array.Empty<string>();
            _movies?.DisposeAllInMemoryArchives();
            _movies = null;
            _moviesInitialized = false;
        }

        public static string[] FindMovieFolders(string root)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                return Array.Empty<string>();
            var folders = new List<string>();
            try
            {
                foreach (string directory in Directory.EnumerateDirectories(root))
                {
                    if (Path.GetFileName(directory)
                        .Equals(FileConstants.MovieFolderName, StringComparison.OrdinalIgnoreCase))
                        folders.Add(directory);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            folders.Sort((a, b) =>
            {
                bool aCanonical = Path.GetFileName(a).Equals(FileConstants.MovieFolderName, StringComparison.Ordinal);
                bool bCanonical = Path.GetFileName(b).Equals(FileConstants.MovieFolderName, StringComparison.Ordinal);
                int order = bCanonical.CompareTo(aCanonical);
                return order != 0 ? order : StringComparer.Ordinal.Compare(a, b);
            });
            return folders.ToArray();
        }

        /// <summary>Loose videos with the requested base name, in stable path order.</summary>
        public List<string> FindLooseFiles(string videoName, params string[] extensions)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(videoName)) return result;
            var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string extension in extensions)
                if (!string.IsNullOrEmpty(extension))
                    allowed.Add(extension.StartsWith('.') ? extension : "." + extension);
            if (allowed.Count == 0) return result;

            EnsureFolders();
            foreach (string folder in _looseFolders)
            {
                try
                {
                    var files = new List<string>();
                    foreach (string path in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                    {
                        if (!Path.GetFileNameWithoutExtension(path)
                                .Equals(videoName, StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (!allowed.Contains(Path.GetExtension(path))) continue;
                        files.Add(path);
                    }
                    files.Sort(StringComparer.Ordinal);
                    result.AddRange(files);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return result;
        }

        public string[] FindReadyVideos(string videoName)
        {
            List<string> files = FindLooseFiles(videoName, ".webm", ".mp4", ".mov");
            // Preserve the reference preference: webm, then mp4, then other supported files.
            files.Sort((a, b) =>
            {
                int Rank(string p) => Path.GetExtension(p).ToLowerInvariant() switch
                {
                    ".webm" => 0,
                    ".mp4" => 1,
                    ".mov" => 2,
                    _ => 3,
                };
                int order = Rank(a).CompareTo(Rank(b));
                return order != 0 ? order : StringComparer.Ordinal.Compare(a, b);
            });
            return files.ToArray();
        }

        public bool TryOpenBink(string videoName, out Stream stream, out string sourcePath)
        {
            stream = null!;
            sourcePath = string.Empty;
            List<string> loose = FindLooseFiles(videoName, ".bik");
            foreach (string path in loose)
            {
                try
                {
                    stream = File.OpenRead(path);
                    sourcePath = path;
                    return true;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            EnsureMovies();
            if (_movies == null) return false;
            foreach (string virtualPath in FindArchivedBinkMovies(videoName))
            {
                try
                {
                    byte[] bytes = _movies.ReadAllBytes(virtualPath);
                    stream = new MemoryStream(bytes, writable: false);
                    sourcePath = virtualPath;
                    return true;
                }
                catch (IOException) { }
                catch (InvalidDataException) { }
                catch (OverflowException) { }
            }
            return false;
        }

        public IEnumerable<string> FindArchivedBinkMovies(string videoName)
        {
            if (string.IsNullOrWhiteSpace(videoName)) yield break;
            EnsureMovies();
            if (_movies == null) yield break;

            string fileName = videoName + ".bik";
            var candidates = new List<string>();
            foreach (string virtualPath in _movies.Search(".bik"))
            {
                if (!virtualPath.EndsWith(".bik", StringComparison.OrdinalIgnoreCase)) continue;
                string entryName = virtualPath[(virtualPath.LastIndexOf(CpkConstants.DirectorySeparatorChar) + 1)..];
                if (!entryName.Equals(fileName, StringComparison.OrdinalIgnoreCase)) continue;
                // Prefer movie/subfolder entries, then 2DEFFECT, then archive root.
                int rank = virtualPath.Contains("\\2deffect\\", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                if (virtualPath.IndexOf(CpkConstants.DirectorySeparatorChar) ==
                    virtualPath.LastIndexOf(CpkConstants.DirectorySeparatorChar))
                    rank = 2;
                candidates.Add(rank + "|" + virtualPath);
            }
            candidates.Sort(StringComparer.OrdinalIgnoreCase);
            foreach (string candidate in candidates)
                yield return candidate[(candidate.IndexOf('|') + 1)..];
        }

        private void EnsureFolders()
        {
            if (_looseFolders.Length == 0)
                _looseFolders = FindMovieFolders(_root);
        }

        private void EnsureMovies()
        {
            if (_moviesInitialized) return;
            _moviesInitialized = true;
            try
            {
                var crc = new Crc32Hash();
                crc.Init();
                var movies = new CpkFileSystem(_root, crc, _codepage);
                bool any = false;
                foreach (string cpkName in FileConstants.MovieCpkFileNames)
                {
                    string? relative = ResolveArchivePath(_root, cpkName);
                    if (relative == null) continue;
                    try
                    {
                        movies.Mount(relative, _codepage);
                        any = true;
                    }
                    catch (IOException) { }
                    catch (InvalidDataException) { }
                }
                _movies = any ? movies : null;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static string? ResolveArchivePath(string root, string cpkName)
        {
            string folder = Path.Combine(root, FileConstants.MovieFolderName);
            if (!Directory.Exists(folder))
            {
                foreach (string directory in FindMovieFolders(root))
                {
                    folder = directory;
                    break;
                }
            }
            if (!Directory.Exists(folder)) return null;
            string candidate = Path.Combine(folder, cpkName);
            if (File.Exists(candidate))
                return Path.Combine(Path.GetFileName(folder), cpkName);
            foreach (string entry in Directory.EnumerateFiles(folder))
            {
                if (Path.GetFileName(entry).Equals(cpkName, StringComparison.OrdinalIgnoreCase))
                    return Path.Combine(Path.GetFileName(folder), Path.GetFileName(entry));
            }
            return null;
        }

        public void Dispose()
        {
            _movies?.DisposeAllInMemoryArchives();
            _movies = null;
            _moviesInitialized = false;
        }
    }
}
