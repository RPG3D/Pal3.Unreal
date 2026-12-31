namespace Pal4.Core.Game
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Numerics;
    using Pal4.Core.Archive;
    using Pal4.Core.Formats;

    /// <summary>
    /// Resolves per-block assets from scenedata.cpk and PALWorld archives.
    /// </summary>
    public sealed class Pal4SceneData : IDisposable
    {
        private readonly Pal4CpkArchive _archive;
        private readonly string _worldDirectory;
        internal string DataRoot { get; }
        private readonly Dictionary<string, List<EvfEvent>?> _triggerCache =
            new Dictionary<string, List<EvfEvent>?>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Pal4BlockCollision?> _collisionCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Pal4ScenePopulation> _populationCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, IReadOnlyDictionary<string, Pal4CameraShot>> _cameraCache = new(StringComparer.OrdinalIgnoreCase);

        public Pal4SceneData(string sceneDataCpkPath)
        {
            DataRoot = Path.GetDirectoryName(Path.GetFullPath(sceneDataCpkPath))!;
            _worldDirectory = Path.Combine(DataRoot, "PALWorld");
            _archive = Pal4CpkArchive.Open(sceneDataCpkPath);
        }

        public Pal4WorldAssets? OpenWorld(string scene, string block)
        {
            string archivePath = Path.Combine(_worldDirectory, scene.ToLowerInvariant() + ".cpk");
            return File.Exists(archivePath) ? Pal4WorldAssets.Open(archivePath, $"{block}/{block}.bsp") : null;
        }

        public Pal4ScenePopulation GetPopulation(string scene, string block, string dataBlock)
        {
            string key = $"{scene}/{block}/{dataBlock}";
            if (!_populationCache.TryGetValue(key, out Pal4ScenePopulation? population))
            {
                Pal4CpkEntry? gob = FindPlacement("GameObjs.gob");
                Pal4CpkEntry? npc = FindPlacement("npcInfo.npc");
                population = new Pal4ScenePopulation(
                    gob == null ? Array.Empty<GobPlacement>() : GobReader.Read(_archive.ReadAllBytes(gob)),
                    npc == null ? Array.Empty<NpcPlacement>() : NpcPlacementReader.Read(_archive.ReadAllBytes(npc)));
                _populationCache[key] = population;
            }

            return population;

            Pal4CpkEntry? FindPlacement(string name) => _archive.FindByPath($"{scene}/{dataBlock}/{name}")
                ?? (dataBlock == block ? null : _archive.FindByPath($"{scene}/{block}/{name}"));
        }

        public IReadOnlyList<EvfEvent>? GetTriggers(string scene, string block)
        {
            string key = scene + "/" + block;
            if (_triggerCache.TryGetValue(key, out List<EvfEvent>? cached))
            {
                return cached;
            }

            string path = $"{scene}/{block}/{block}.evf";
            Pal4CpkEntry? entry = _archive.FindByPath(path);
            List<EvfEvent>? events = null;
            if (entry != null)
            {
                events = EvfReader.Read(_archive.ReadAllBytes(entry));
            }

            _triggerCache[key] = events;
            return events;
        }

        internal IReadOnlyDictionary<string, Pal4CameraShot>? GetCamera(string scene, string block, string dataBlock, string name)
        {
            var entry = _archive.FindByPath($"{scene}/{dataBlock}/{name}.cam")
                ?? _archive.FindByPath($"{scene}/{block}/{name}.cam");
            if (entry == null) return null;
            if (!_cameraCache.TryGetValue(entry.FullPath, out var camera))
            {
                camera = Pal4CameraReader.Read(_archive.ReadAllBytes(entry));
                _cameraCache[entry.FullPath] = camera;
            }
            return camera;
        }

        public EvfEvent? FindTrigger(string scene, string block, string name)
        {
            IReadOnlyList<EvfEvent>? events = GetTriggers(scene, block);
            if (events == null)
            {
                return null;
            }

            foreach (EvfEvent ev in events)
            {
                if (string.Equals(ev.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return ev;
                }
            }

            return null;
        }

        /// <summary>Read-only geometry candidates for checkpoint validation; does not change the live session.</summary>
        public IReadOnlyList<Pal4FloorCandidate> FindFloorCandidates(string scene, Vector3 position)
        {
            var blocks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Pal4CpkEntry entry in _archive.Entries)
            {
                string path=entry.FullPath.Replace('\\','/'), prefix=scene+"/";
                if(!path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))continue;
                int slash=path.IndexOf('/',prefix.Length);if(slash<0)continue;
                string block=path.Substring(prefix.Length,slash-prefix.Length);
                if(path.EndsWith("/"+block+"_floor.dff",StringComparison.OrdinalIgnoreCase))blocks.Add(block);
            }
            var result=new List<Pal4FloorCandidate>();
            foreach(string block in blocks)
                if(GetCollision(scene,block) is{} collision && collision.DebugSampleFloor(position,600,out float floor))
                    result.Add(new(scene,block,floor,Math.Abs(floor-position.Y)));
            result.Sort((a,b)=>a.Error.CompareTo(b.Error));return result;
        }

        internal Pal4BlockCollision? GetCollision(string scene, string block)
        {
            string key = $"{scene}/{block}";
            if (!_collisionCache.TryGetValue(key, out Pal4BlockCollision? collision))
            {
                Pal4CpkEntry? floor = _archive.FindByPath($"{key}/{block}_floor.dff");
                Pal4CpkEntry? walls = _archive.FindByPath($"{key}/{block}_wall.dff");
                if (floor != null)
                {
                    collision = new Pal4BlockCollision(DffReader.Read(_archive.ReadAllBytes(floor)),
                        walls == null ? Array.Empty<DffClump>() : DffReader.Read(_archive.ReadAllBytes(walls)));
                }

                _collisionCache[key] = collision;
            }

            return collision;
        }

        public Vector3 ConstrainCamera(string scene, string block, Vector3 focus, Vector3 desiredEye) =>
            GetCollision(scene, block)?.ConstrainCamera(focus, desiredEye) ?? desiredEye;

        public void Dispose() => _archive.Dispose();
    }

    public sealed record Pal4FloorCandidate(string Scene,string Block,float FloorY,float Error);
}
