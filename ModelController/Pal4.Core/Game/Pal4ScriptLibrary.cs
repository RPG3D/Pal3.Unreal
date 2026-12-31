namespace Pal4.Core.Game
{
    using System;
    using System.Collections.Generic;
    using Pal4.Core.Archive;
    using Pal4.Core.AngelScript;

    /// <summary>
    /// Loads and caches PAL4 script modules from the shipped
    /// <c>gamedata/script.cpk</c> archive.
    /// </summary>
    public sealed class Pal4ScriptLibrary : IDisposable
    {
        private readonly Pal4CpkArchive _archive;
        private readonly Dictionary<string, AsModule?> _cache =
            new Dictionary<string, AsModule?>(StringComparer.OrdinalIgnoreCase);

        public Pal4ScriptLibrary(string scriptCpkPath)
        {
            _archive = Pal4CpkArchive.Open(scriptCpkPath);
        }

        public IReadOnlyList<Pal4CpkEntry> Entries => _archive.Entries;

        public AsModule? GetModule(string sceneName)
        {
            if (_cache.TryGetValue(sceneName, out AsModule? cached))
            {
                return cached;
            }

            string entryName = sceneName.EndsWith(".csb", StringComparison.OrdinalIgnoreCase)
                ? sceneName
                : sceneName + ".csb";

            Pal4CpkEntry? entry = _archive.Find(entryName);
            AsModule? module = entry == null ? null : AsModuleReader.Read(_archive.ReadAllBytes(entry));
            _cache[sceneName] = module;
            return module;
        }

        public void Dispose() => _archive.Dispose();
    }
}
