namespace Pal5.Cli
{
    using System.Diagnostics;
    using System.IO.Compression;
    using System.Text.Json;
    using Pal5.Core.Formats;
    using Pal5.Core.Game;

    internal static class Program
    {
        private const string DefaultData = @"E:\Program Files (x86)\Steam\steamapps\common\Chinese Paladin 5";

        private static int Main(string[] args)
        {
            string? data = Environment.GetEnvironmentVariable("PAL5_DATA");
            var rest = new List<string>();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] is "--data" or "-d" && i + 1 < args.Length)
                {
                    data = args[++i];
                }
                else
                {
                    rest.Add(args[i]);
                }
            }

            data ??= DefaultData;
            string command = rest.Count > 0 ? rest[0] : "info";
            try
            {
                return command switch
                {
                    "info" => Info(data),
                    "map" => Map(data, rest.Skip(1).ToArray()),
                    "check-saves" => CheckSaves(data, rest.Skip(1).ToArray()),
                    "check-snapshots" => CheckSnapshots(data, rest.Skip(1).ToArray()),
                    "check-actors" => CheckActors(data),
                    "check-disposal" => Pal5RuntimeChecks.CheckDisposal(data),
                    "check-combat" => Pal5BattleChecks.Run(Pal5GameData.Load(data)),
                    "check-textures" => CheckTextures(data),
                    "check-spatial" => Pal5SpatialChecks.Run(data),
                    "trace" => Pal5SpatialChecks.Trace(data, rest.Skip(1).ToArray()),
                    "check-prequel" => CheckPrequel(data),
                    "story" => Story(data, rest.Skip(1).ToArray()),
                    "model" => Model(data, rest.Skip(1).ToArray()),
                    "anim" => Anim(data, rest.Skip(1).ToArray()),
                    "actor" => Actor(data, rest.Skip(1).ToArray()),
                    "effect" => Effect(data, rest.Skip(1).ToArray()),
                    "texture" => Texture(data, rest.Skip(1).ToArray()),
                    "scan" => Scan(data, rest.Skip(1).ToArray()),
                    "props" => Props(data, rest.Skip(1).ToArray()),
                    "uv" => Uv(data, rest.Skip(1).ToArray()),
                    "paths" => Paths(data, rest.Skip(1).ToArray()),
                    "findmap" => FindMap(data, rest.Skip(1).ToArray()),
                    "weights" => Weights(data, rest.Skip(1).ToArray()),
                    "clean" => Clean(rest.Skip(1).ToArray()),
                    _ => Usage(),
                };
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 1;
            }
        }

        private static int Usage()
        {
            Console.WriteLine("""
                PAL5 data/runtime probe (SharpDemo)
                  info                          config/table/script counts
                  map <id|name>                 terrain blocks, patches, nod, env
                  story [options]               run the mainline cutscene chain (NewGame -> ending)
                    --single | --once           run only the first script (old behaviour)
                    --from <scriptId>           start at a script instead of NewGame
                    --until <flag>              stop after flag 5001 reaches this value
                    --limit <n>                 maximum segments (default 400, prequel 2000)
                    --report <path>             write the per-segment JSON outline
                    --snapshots <path>          record quest-update snapshots (.gz for embedded resource format)
                    --explain                   explain why the chain stopped
                    --trace-loads               print every nested script chunk load
                    --real-time                 honor Lua waits instead of fast-forward
                    --quiet                     print only the summary
                  check-prequel                 verify Mingzhou through Xiahou chapter 1 and poem 3890
                  check-saves [options]         validate embedded collected story snapshots via FromSave
                    --start <index>             skip the first N story points
                  check-snapshots <file>        restore every recorded quest-update snapshot from JSON
                  check-actors                  opening positions, clips and animation transitions
                  check-disposal                check Lua title, suspended story and restore ownership after GC
                  check-combat                  real-time defence, animation and Lua battle handoff
                  check-textures                verify DDS paths, case and ambiguous fallbacks
                  check-spatial                 validate terrain seams, CTR files and BVH hits
                  trace <mapId> x y z x2 y2 z2  nearest explicit CTR triangle on a segment
                  model <assetId>               DFF clump/geometry stats
                  anim <modelId> <animId>       ANM duration/track count
                  effect <id>                    SETable type-3 effect components
                  texture <modelPath> <name>    resolve a DFF texture
                  scan <namespace>              count script API calls
                """);
            return 0;
        }

        private static int Info(string path)
        {
            var timer = Stopwatch.StartNew();
            Pal5GameData data = Pal5GameData.Load(path);
            Console.WriteLine($"root            {data.Vfs.Root}");
            Console.WriteLine($"role assets     {data.RoleIndex.Items.Count}");
            Console.WriteLine($"animation binds {data.RoleIndex.Animations.Count}");
            Console.WriteLine($"scripts         {data.Scripts.Entries.Count}");
            Console.WriteLine($"maps            {data.Maps.ById.Count}");
            Console.WriteLine($"npcs            {data.Config.NpcModels.Count}");
            Console.WriteLine($"strings         {data.Config.Strings.Count}");
            Console.WriteLine($"music/sound     {data.Config.MusicPaths.Count}/{data.Config.SoundPaths.Count}");
            Console.WriteLine($"uvlist entries  {data.UvList.Entries.Count}");
            Console.WriteLine($"terrain tex     {data.Config.TerrainTextureNames.Count}");
            Pal5MapInfo? map24 = data.Maps.Find(24);
            Console.WriteLine($"map 24          {map24?.Name ?? "<missing>"}");
            Console.WriteLine($"map 14          {data.Maps.Find(14)?.Name ?? "<missing>"}");
            try
            {
                var snapshots = data.StorySnapshots;
                Console.WriteLine($"story snapshots {snapshots.Count} ({snapshots[0].Label} .. {snapshots[^1].Label})");
            }
            catch (Exception error)
            {
                Console.WriteLine($"story snapshots <error: {error.Message}>");
            }
            foreach (uint id in new uint[] { 1, 2, 4, 8, 104, 106, 594, 6506, 2003 })
            {
                Console.WriteLine($"asset {id,-5}     {data.RoleIndex.Find(id)?.NormalizedPath ?? "<missing>"}");
            }

            Console.WriteLine($"loaded in       {timer.ElapsedMilliseconds} ms");
            return 0;
        }

        private static int Map(string path, string[] args)
        {
            if (args.Length == 0) return Usage();
            Pal5GameData data = Pal5GameData.Load(path);
            Pal5MapInfo? info = int.TryParse(args[0], out int id) ? data.Maps.Find(id) : data.Maps.Find(args[0]);
            if (info == null)
            {
                Console.Error.WriteLine($"PAL5 map not found: {args[0]}");
                return 1;
            }

            var timer = Stopwatch.StartNew();
            Pal5Scene scene = Pal5Scene.Load(data, info.MapId);
            Console.WriteLine($"map {info.MapId} {scene.Name}: {scene.Blocks.Count} blocks, {scene.PatchCount} patches, {scene.Nod.Nodes.Count} nodes ({timer.ElapsedMilliseconds} ms)");
            var allPatches = scene.Blocks.SelectMany(block => block.Terrain.Patches).ToList();
            if (allPatches.Count > 0)
            {
                Console.WriteLine($"  terrain bounds x[{allPatches.Min(p => p.MinX):0}..{allPatches.Max(p => p.MinX) + Pal5TerrainFile.PatchWorldSize:0}] " +
                                  $"z[{allPatches.Min(p => p.MinZ):0}..{allPatches.Max(p => p.MinZ) + Pal5TerrainFile.PatchWorldSize:0}]");
            }
            foreach (Pal5MapBlock block in scene.Blocks)
            {
                Console.WriteLine($"  block {block.Row},{block.Column}: {block.Terrain.Patches.Count} patches, textures [{string.Join(",", block.Terrain.TextureIds)}], alphamap {(block.Alpha == null ? "no" : "yes")}, ctr leaves {block.Ctr?.Leaves.Count ?? 0}");
                foreach (Pal5TerrainPatch patch in block.Terrain.Patches.Take(4))
                {
                    float min = patch.Heights.Min();
                    float max = patch.Heights.Max();
                    Console.WriteLine($"    patch {patch.MinX:0},{patch.MinZ:0} h[{min:0.0}..{max:0.0}] palette [{string.Join(",", patch.TextureTable)}] grass {patch.Grass.Length} (sheet {patch.GrassTextureId})");
                }
            }

            if (scene.Env != null)
            {
                string span = scene.FogRange is { } fog ? $"{fog.Start:0.##}..{fog.End:0.##}" : "off";
                Console.WriteLine($"  ambient {scene.Env.Ambient} sun {scene.Env.SunColor} fog {scene.Env.FogColor} [{scene.Env.FogParamA:0.000}..{scene.Env.FogParamB:0.000}] range={span} skybox {scene.Env.SkyboxAssetId}, water planes {scene.Env.WaterPlanes.Length}");
            }

            int indexed = scene.Nod.Nodes.Count(node => data.RoleIndex.Find(node.AssetId) != null);
            Console.WriteLine($"  nod indexed assets: {indexed}/{scene.Nod.Nodes.Count}");
            foreach (Pal5Node node in scene.Nod.Nodes.Take(5))
            {
                Console.WriteLine($"    node '{node.Name}' asset {node.AssetId} at {node.Position} scale {node.Scale} rot {node.RotationDegrees}");
            }

            return 0;
        }

        private static int Weights(string path, string[] args)
        {
            if (args.Length < 3 || !float.TryParse(args[1], out float x) || !float.TryParse(args[2], out float z))
                return Usage();
            Pal5GameData data = Pal5GameData.Load(path);
            Pal5MapInfo? info = int.TryParse(args[0], out int id) ? data.Maps.Find(id) : data.Maps.Find(args[0]);
            if (info == null) return 1;
            Pal5Scene scene = Pal5Scene.Load(data, info.MapId);
            foreach (Pal5MapBlock block in scene.Blocks)
            {
                foreach (Pal5TerrainPatch patch in block.Terrain.Patches)
                {
                    if (x < patch.MinX || x > patch.MinX + Pal5TerrainFile.PatchWorldSize ||
                        z < patch.MinZ || z > patch.MinZ + Pal5TerrainFile.PatchWorldSize) continue;
                    int[] layers = patch.TextureTable.Any(v => v >= 0) ? patch.TextureTable : block.Terrain.TextureIds;
                    Pal5AlpPatch? alpha = block.Alpha?.Patch(patch.BlockColumn, patch.BlockRow);
                    Console.WriteLine($"patch {patch.MinX:0},{patch.MinZ:0} layers [{string.Join(",", layers)}] alpha={(alpha == null ? "no" : "yes")}");
                    if (alpha == null) return 0;
                    for (int plane = 0; plane < 4; plane++)
                    {
                        var values = alpha.Planes[plane];
                        float mean = values.Length == 0 ? 0f : values.Average(v => (float)v);
                        Console.WriteLine($"  plane{plane}: mean {mean:0.0} max {values.Max()} nonzero {values.Count(v => v > 0)}");
                    }

                    return 0;
                }
            }
            Console.WriteLine("no patch at coordinate");
            return 1;
        }

        private static int FindMap(string path, string[] args)
        {
            if (args.Length < 2 || !float.TryParse(args[0], out float x) || !float.TryParse(args[1], out float z))
                return Usage();
            Pal5GameData data = Pal5GameData.Load(path);
            foreach (Pal5MapInfo info in data.Maps.ById.Values.OrderBy(m => m.MapId))
            {
                foreach ((int row, int column) in data.MapBlocks(info.Name))
                {
                    string mpPath = $"/Map/{info.Name}/{info.Name}_{row}_{column}.mp";
                    Pal5TerrainFile terrain;
                    try { terrain = Pal5TerrainFile.Read(data.Vfs.ReadAllBytes(mpPath)); }
                    catch (Exception) { continue; }
                    if (terrain.HeightAt(x, z) is float height)
                    {
                        Console.WriteLine($"map {info.MapId} {info.Name} block {row},{column} height {height:0.0}");
                    }
                }
            }
            return 0;
        }

        private static int CheckActors(string path)
        {
            static void Check(bool ok, string key)
            {
                if (!ok) throw new InvalidDataException("PAL5 actor check failed: " + key);
            }

            var data = Pal5GameData.Load(path);
            Check(Pal5ScriptContext.CleanDialogMarkup(@"甲\1\2cff9900|乙\1\2r|\n丙\n丁\q") ==
                "甲乙\n丙\n丁\\q", "dialogue colour and line breaks");
            Check(data.Config.String(1004) == "离开" && data.Config.String(20005)?.StartsWith("=") == true,
                "PAL5 script string table and embedded equals");
            Check(data.TitleMusicId == 100 && data.LoadMusic(100) is { Length: > 0 }, "PAL5 title music");
            var context = new Pal5ScriptContext(data);
            using var director = new Pal5LuaDirector(context);
            context.MovieRequested += _ => context.EndMovie();
            for (int i = 0; i < 6000 && !context.IsDialogOpen && !director.Finished; i++)
                director.Update(1f / 30f);
            Check(context.IsDialogOpen && context.Scene?.MapId == 24, "first dialog");
            var title = data.Flash.Group(943);
            Check(title.Cues.Any(c => c.Id == 22 && Math.Abs(c.Start - 4.7f) < 0.001f) &&
                title.Cues.Any(c => c.Id == 23 && Math.Abs(c.Start - 9.1f) < 0.001f), "title cues");
            Check(context.NameSeId == 1672 && data.Flash.Group(1672).Cues.Any(c => c.Id == 100) &&
                data.Flash.Group(1684).Cues.Any(c => c.Id == 111), "map name cues");

            var jiang = context.Npcs[51];
            var fang = context.Npcs[1];
            Check(jiang.Position.X == 4760 && jiang.Position.Z == 4661 && fang.Position.X == 4748 &&
                fang.Position.Z == 4671 && Math.Abs(jiang.Facing.X + 0.883f) < 0.001f, "SetAtPos");
            Check(context.Npcs[61].Facing.Y == -1 && Math.Abs(context.Npcs[62].Scale.X - 0.3f) < 0.001f,
                "trap orientation and bird scale");
            Check(jiang.Animation == 230 && fang.Animation == 200, "opening poses");
            foreach (var (model, action, file) in new (uint, int, string)[]
            {
                (1, 230, "guancha.anm"), (104, 200, "zhanli.anm"), (598, 219, "098si.anm"),
                (603, 204, "103xiuxian.anm"), (6506, 201, "tiao.anm"), (6506, 202, "fei.anm")
            })
            {
                byte[]? bytes = data.LoadAnimation(model, action, out var clip);
                var animation = bytes == null ? null : Pal4.Core.Formats.Pal4Animation.Read(bytes);
                byte[] dff = data.LoadModel(model, out _)!;
                var reference = Pal5ActorModel.Read(dff);
                Check(animation != null && Path.GetFileName(clip).Equals(file, StringComparison.OrdinalIgnoreCase)
                    && animation.Tracks.Count == reference.BoneCount, $"{model}/{action}");
                Pal5SkinChecks.Check(data, model, action);

                // Alternate two instances of the same model and a late spawn
                // in bind pose. Position-only sampling must preserve bind normals.
                var shared = Pal5ActorModel.Read(dff);
                var normals = shared.Sections.Select(s => s.Normals.ToArray()).ToArray();
                foreach (float phase in new[] { 0.25f, 0.75f, 0.25f, -1f, 1f, 0f })
                {
                    var sample = phase < 0 ? null : animation;
                    float time = (sample?.Duration ?? 0f) * phase;
                    reference.Sample(sample, time);
                    shared.SamplePositions(sample, time);
                    for (int i = 0; i < shared.Sections.Count; ++i)
                    {
                        Check(shared.Sections[i].Positions.AsSpan().SequenceEqual(reference.Sections[i].Positions)
                            && shared.Sections[i].Normals.AsSpan().SequenceEqual(normals[i]),
                            $"pose {model}/{action} phase={phase} section={i}");
                    }
                }
            }

            float before = jiang.AnimationTime;
            context.Update(0.1f);
            Check(jiang.AnimationDone && jiang.AnimationTime != before, "loop after first cycle");
            context.NpcTurnTo(51, 1, 0);
            context.Update(0.01f);
            Check(!context.NpcTurnDone(51) && jiang.Animation == 201, "turn walk cycle");
            context.Update(1f);
            Check(context.NpcTurnDone(51) && jiang.Facing.X == 1, "turn completed");
            Check(jiang.Animation == jiang.IdleAnimation, "turn restored idle");
            context.NpcTurnTo(51, -1, 0);
            context.NpcSetAnim(51, 230);
            context.Update(1);
            Check(jiang.Animation == 230, "turn did not overwrite subsequent pose");
            context.NpcSetAnim(1, 222);
            context.NpcAddAnimChain(1, 222, 200);
            context.Update(2f);
            Check(fang.Animation == 200 && context.NpcAnimationDone(1, 222), "animation chain");
            context.PlayerSetAnim(1, 230);
            context.Update(0.5f);
            Check(context.Players[1].Animation == 230 &&
                Math.Abs(context.Players[1].AnimationTime - 0.35f) < 0.001f, "player clip speed");
            // The indoor base terrain is flat at zero. Sample the model's
            // floor, bed and two hall levels, including a moving actor.
            var room = new Pal5ScriptContext(data);
            room.MapChange(1, 101);
            var indoor = room.Scene!;
            Check(Math.Abs(indoor.HeightAt(895, 801) - 8.59f) < 0.1f, "bedside floor");
            Check(Math.Abs(indoor.HeightAt(860, 788) - 22.90f) < 0.1f, "bed surface");
            Check(Math.Abs(indoor.HeightAt(2392, 860) - 15.04f) < 0.1f, "hall floor");
            Check(Math.Abs(indoor.HeightAt(2428, 1147) - 33.25f) < 0.1f, "raised hall entrance");
            room.NpcCreate(1, 51, 2428, 1147);
            // The book realm uses SetAppear alone after hiding its stand-ins.
            room.NpcSetVisible(51, 0);
            Check(room.NpcGone(51), "staged actor hidden");
            room.NpcSetAppear(51, 1);
            Check(room.Npcs[51].Visible && !room.NpcGone(51), "appear after SetVisible(0)");
            room.NpcSetAppear(51, 2);
            Check(room.NpcGone(51), "disappearance completes");
            room.NpcSetVisible(51, 1);
            Check(!room.NpcGone(51), "SetVisible overrides previous disappearance");
            room.NpcMoveTo(51, 2428, 900, false);
            room.Update(8f);
            Check(Math.Abs(room.Npcs[51].Position.Y - 15.04f) < 0.1f, "follow hall steps");
            room.NpcCreateFloat(3501, 63, 2423, 48, 775);
            room.NpcFloatTo(63, 2423, 48, 900);
            room.Update(0.5f);
            Check(room.Npcs[63].Position.Y == 48, "explicit float height");
            // Rest point: touch script, npc.Disable/Enable, attached SETable effect.
            room.NpcCreate(4351, 101, 987, 839);
            Check(room.Npcs[101].ModelId == 11753, "rest point invisible model");
            room.NpcDisable(101);
            Check(room.Npcs[101].Disabled, "npc.Disable");
            room.NpcEnable(101);
            Check(!room.Npcs[101].Disabled, "npc.Enable");
            room.NpcCreateSe(101, 2259);
            Check(room.ScriptEffects.Count == 1 && room.ScriptEffects[0].EffectId == 2259 &&
                room.ScriptEffects[0].NpcHandle == 101, "npc.CreateSE");
            room.NpcStopSe(101);
            Check(!room.ScriptEffects[0].Running, "npc.StopSE");
            room.ClearSe();
            Check(room.ScriptEffects.Count == 0, "global.ClearSE");
            Pal5EffectDefinition? restEffect = data.EffectTable.Find(2259);
            Check(restEffect is { Duration: 0f } && restEffect.Components.Count == 10,
                "SETable effect 2259");
            if (restEffect == null) throw new InvalidDataException("missing effect 2259");
            Check(restEffect.Components.Any(c => c.Kind == 1 && c.Id == 11756) &&
                restEffect.Components.Any(c => c.Kind == 1 && c.Id == 11757) &&
                restEffect.Components.Any(c => c.Kind == 1 && c.Id == 11758) &&
                restEffect.Components.Any(c => c.Kind == 1 && c.Id == 11759) &&
                restEffect.Components.Any(c => c.Kind == 3 && c.Id == 2175),
                "rest point pillar components");
            Check(data.EffectTable.Find(2175) is { Duration: > 0f } nested && nested.Components.Count > 0,
                "nested type-3 effect 2175");
            // Scene transition arrow: prop model 10132 only carries animation 0.
            room.NpcCreateFloat(1375, 77, 954, 10, 2304);
            Check(data.RoleIndex.Animation(10132, 200) == null &&
                data.RoleIndex.Animation(10132, 0) != null &&
                room.Npcs[77].IdleAnimation == 0, "arrow idle animation fallback");
            room.SetCurrentNpc(101);
            Check(room.NpcGetCurrentId() == 101, "npc.GetCurrentID handle");
            var road = new Pal5ScriptContext(data) { AutoChoose = true };
            using var run = new Pal5LuaDirector(road, fastForward: true);
            run.RunToCompletion();
            Check(road.Scene?.Info?.DisplayName == "苍木山", "localized trail name");
            Check(road.Trail != null && road.Npcs[61].ModelId == 603 && road.PlayerControlled, "opening handoff");
            Check(road.QuestId == 501 && road.MainQuestHint == data.Config.QuestHint(501) &&
                road.MainQuestHint?.Contains("马成") == true, "retail quest hint after opening");
            context.UiAddQuest(501);
            context.UiAddQuest(16);
            context.UiFinishQuest(16);
            Check(context.MainQuestHint == road.MainQuestHint, "side quest preserves main hint");
            context.UiAddQuest(506);
            context.UiFinishQuest(501);
            Check(context.MainQuestHint != null && context.MainQuestHint == data.Config.QuestHint(506),
                "replacement hint survives finishing previous quest");
            context.UiFinishQuest(506);
            Check(context.MainQuestHint == null, "cleared quest hint");
            var hero = road.Players[1];
            var spawn = hero.Position;
            var facing = hero.Facing;
            for (int i = 0; i < 120; i++)
            {
                run.Update(1f / 30);
                Check(road.MovePlayer(System.Numerics.Vector2.Zero, 1f / 30) == null, "idle gate");
            }
            Check(hero.Position == spawn && hero.Facing == facing && hero.Animation == 200, "idle held pose");
            road.MovePlayer(System.Numerics.Vector2.UnitX, 0.1f);
            Check(hero.Animation == 202, "manual movement");
            road.MovePlayer(-System.Numerics.Vector2.UnitX, 0.1f);
            road.MovePlayer(System.Numerics.Vector2.Zero, 0.1f);
            Check(hero.Animation == hero.IdleAnimation, "manual stop");
            uint? trigger = null;
            for (int i = 0; i < 600 && !trigger.HasValue; i++)
            {
                var previous = hero.Position;
                run.Update(1f / 30);
                trigger = run.MovePlayer(System.Numerics.Vector2.UnitY, 1f / 30);
                Check(Math.Abs(hero.Position.Y - previous.Y) < 20, $"road height {hero.Position}");
                if (hero.Position.X < 3320 && hero.Position.Z > 1600)
                    Check(hero.Position.Y < 2890, "trail stayed below the cliff");
            }
            Check(trigger == 7002, "rescue gate");
            run.Update(1f / 30);
            Check(road.FlagGet(5001) == 3 && !road.PlayerControlled && !hero.Visible, "rescue control");
            run.RunToCompletion();
            Check(road.DialogsShown > 27 && run.Error == null, "rescue finished");
            // Global slow motion is in percent, independent of time since boot.
            context.NpcCreateFloat(1, 99, 0, 0, 0);
            context.NpcMoveTo(99, 1000, 0, false);
            var walker = context.Npcs[99];
            context.SetMotionSpeed(50);
            context.Update(0.2f);
            Check(MathF.Abs(walker.Position.X - 4) < 0.001f, "half speed");
            context.SetMotionSpeed(100);
            for (int i = 0; i < 6; i++) context.Update(1f / 30);
            Check(MathF.Abs(walker.Position.X - 12) < 0.001f, "normal speed restored");
            context.NpcSetSpeed(99, 1.5);
            context.Update(0.2f);
            Check(MathF.Abs(walker.Position.X - 24) < 0.001f, "speed multiplier");

            var parts = Pal5ActorModel.Read(data.LoadModel(1, out _)!).Sections;
            var cloth = parts.First(s => s.Positions.Length == 172).Surface;
            var leather = parts.First(s => s.Positions.Length == 170).Surface;
            Check(cloth.MaterialFloor && cloth.NormalMap == "JYF_N" && leather.NormalMap == cloth.NormalMap &&
                MathF.Abs(cloth.Specular - 0.1f) < 0.001f && cloth.Exponent == 50 &&
                MathF.Abs(leather.Specular - 0.3f) < 0.001f && leather.Exponent == 70 &&
                !cloth.AlphaIsSpecularOnly && !cloth.AlphaSpecular && !cloth.SoftEdge,
                "shared atlas retains distinct cloth and leather gloss");
            Check(parts.Any(s => s.Positions.Length == 957 && s.Surface is { MaterialFloor: true, NormalMap: null }) &&
                parts.Any(s => s.Positions.Length == 1132 && s.Surface is { SoftEdge: true, AlphaIsSpecularOnly: false }) &&
                parts.Any(s => s.Positions.Length == 52 && s.Surface is { AlphaSpecular: true, AlphaIsSpecularOnly: false }),
                "skin, hair and earring variants");
            Pal5SkinChecks.Check(data, 2, 200);
            var chest = Pal5ActorModel.Read(data.LoadModel(3858, out _)!);
            Check(chest.Sections.Any(s => s.Positions.Length == 84 && s.Surface is
                { UseSkinShader: true, MaterialFloor: false, NormalMap: "zs_baoxiangnew_NRM",
                  Specular: 0.5f, Exponent: 70 }), "ENV-lit chest MatFX");

            var fluteLines = new HashSet<int>();
            var yurou = Pal5ActorModel.Read(data.LoadModel(2, out _)!);
            Check(yurou.Sections.Any(s => s.Surface.NormalMap == "yoyo1_n") &&
                yurou.Sections.Any(s => s.Surface.NormalMap == "yoyo2_n") &&
                yurou.Sections.Any(s => s.Positions.Length == 736 && s.Surface.NormalMap == null) &&
                yurou.Sections.Any(s => s.Positions.Length == 307 && s.Surface is { SoftEdge: true, AlphaIsSpecularOnly: false }),
                "Yurou normal maps are per part");
            var playing = Pal4.Core.Formats.Pal4Animation.Read(data.LoadAnimation(2, 237, out _)!);
            Check(yurou.TrySocket(49, playing, 0, out var first) &&
                yurou.TrySocket(49, playing, 1, out var second) && first.Translation.Y is > 30 and < 40 &&
                first.Translation != second.Translation, "animated hand socket");
            var prop = Pal5ActorModel.Read(data.LoadModel(6501, out _)!, asProp: true);
            Check(prop.Sections[0].Positions.Max(p => p.Y) > 9, "flute along socket Y");
            road.VoiceRequested += line =>
            {
                if (line is 51726 or 51737 && !road.NpcGone(51) && !road.NpcGone(52) &&
                    road.Npcs[51].ModelId == 1 && road.Npcs[52].ModelId == 2)
                    fluteLines.Add(line);
            };
            // Only place the player for this test. The map Lua must register
            // each gate and perform the actual transition, including both exits.
            void Enter(int x, int z, uint expected)
            {
                road.CloseDialog();
                Check(road.CanExplore, $"handoff before {expected}");
                road.PlayerSetPos(x, z);
                Check(run.MovePlayer(default, 1f / 30) == expected, $"registered event {expected}");
                if (expected == 7009)
                {
                    bool attached = false, removed = false;
                    for (int step = 0; step < 6000 && !run.Finished && road.Scene?.MapId == 7; step++)
                    {
                        run.Update(1f / 30);
                        if (!road.Npcs.TryGetValue(52, out var actor)) continue;
                        if (actor.RefItems?.GetValueOrDefault(49) == 6501) attached = true;
                        else if (attached) removed = true;
                    }
                    Check(attached && removed, "flute attachment lifetime");
                }
                run.RunToCompletion();
                Check(road.MotionSpeed == 1f && road.PlayerControlled, $"control after {expected}");
            }

            Check(run.ExecutedScripts.Contains(7003) && road.Scene?.MapId == 24 &&
                road.StoryProgress == 6 && road.QuestId == 506 && road.StoryTrigger == null, "wake after rescue");
            Enter(1435, 4572, 30001);
            Check(road.Scene?.MapId == 7 && road.StoryTrigger == 7006, "mountain entrance");
            var mountain = road.Scene!;
            Check(mountain.WalkGrid?.Allows(new(1685, 5415)) == true &&
                !mountain.WalkGrid.Allows(new(1685, 5409)), "retail cliff boundary");
            foreach (int hz in new[] { 30, 60, 90 })
            {
                var foot = new System.Numerics.Vector3(1685, mountain.HeightAt(1685, 5415), 5415);
                for (int i = 0; i < hz; i++) foot = mountain.MoveAndSlide(foot, new(0, -data.Profile.ManualMoveSpeed / hz));
                Check(foot.Z >= 5410 && foot.Z < 5415, $"mountain cliff at {hz} Hz");
            }
            road.MovePlayer(default, 1f / 30);
            var view = road.CameraLook - road.CameraEye;
            Check(view.X < 0 && Math.Abs(view.Z / view.X - 53f / 250) < 0.001f, "fixed entry heading");
            var entryPosition = hero.Position;
            road.MovePlayer(System.Numerics.Vector2.UnitY, 0.1f);
            Check(hero.Position.X < entryPosition.X && road.CameraLook.X < road.CameraEye.X, "walk away from exit");
            var travel = hero.Position - entryPosition;
            Check(Math.Abs(new System.Numerics.Vector2(travel.X, travel.Z).Length() - 12) < 0.01f,
                "full stick speed over 100 ms");
            Enter(3746, 6568, 30002);
            Enter(1435, 4572, 30001);
            road.PlayerSetPos(2763, 2569);
            // Even an inactive registration goes through the original Lua
            // condition. It must neither advance nor repeatedly fire in place.
            Check(run.MovePlayer(default, 0.03f) == null && road.StoryProgress == 6 &&
                !run.ExecutedScripts.Contains(7007) && road.MovePlayer(default, 0.03f) == null, "summit locked before joining");
            Enter(1682, 5992, 7006);
            Check(road.QuestId == 507 && road.Players[2].Visible, "Yurou joins");
            Enter(2763, 2569, 7007);
            Check(run.ExecutedScripts.Contains(7008) && road.PlayerGetItemCount(304) == 1 &&
                road.StoryProgress == 9 && road.QuestId == 509, "collect herb after battle");
            Enter(2557, 2788, 7009);
            Check(road.Scene?.MapId == 24 && road.StoryProgress == 11, "return to village");
            Enter(3652, 4176, 7011);
            Check(road.PlayerGetItemCount(304) == 0 && !road.Players.ContainsKey(2), "deliver herb");
            Check(fluteLines.Count == 2, "both speakers present after attached effects");
            road.CloseDialog();
            road.PlayerSetPos(3694, 3154);
            Check(run.MovePlayer(default, 0.03f) == 7012, "village confrontation");
            run.FastForward = false;
            for (int i = 0; i < 300 && !road.IsDialogOpen && !run.Finished; i++) run.Update(1f / 30);
            Check(road.IsDialogOpen && road.Npcs[61].Facing.Y == -1 && road.Npcs[62].Facing.Y == -1 &&
                road.Npcs[63].Facing.Y == 1 && road.Npcs[64].Facing.Y == 1, "opposing groups face each other");
            Console.WriteLine("PAL5 actor checks passed.");
            return 0;
        }

        private static void CheckPartyRecovery(Pal5GameData data, Pal5Save snapshot)
        {
            // Reproduce the positions from slot 02 at the Kuangfengzhai steps.
            var save = snapshot with
            {
                Players = snapshot.Players.Select(p => p with
                {
                    Position = p.Id == 1 ? new(3624.7732f, 593.3762f, 3554.805f) : new(3995.5806f, 599.98505f, 3542f),
                    Facing = p.Id == 1 ? new(0.9982784f, -0.058653f) : p.Facing
                }).ToArray()
            };
            using var run = Pal5LuaDirector.FromSave(data, save);
            var c = run.Context;
            var leader = c.Players[1];
            var member = c.Players[2];
            var start = leader.Position;
            var stranded = member.Position;
            c.PlayerControl(0);
            run.MovePlayer(default, 1f / 60);
            if (member.Position != stranded) throw new InvalidDataException("Party moved under Lua control");
            c.PlayerControl(1);
            c.PlayerAdd(4, stranded.X, stranded.Z);
            run.MovePlayer(default, 1f / 60);
            foreach (var other in c.Players.Values.Where(p => p != leader))
            {
                var pos = other.Position;
                float gap = System.Numerics.Vector3.Distance(start, pos);
                if (gap is < 20 or > 85 || !c.Scene!.WalkGrid!.Allows(new(pos.X, pos.Z)) ||
                    Math.Abs(c.Scene.ActorHeightAt(pos.X, pos.Z, start.Y) - pos.Y) > 0.1f)
                    throw new InvalidDataException($"Unsafe party landing {pos}");
            }
            if (leader.Position != start || System.Numerics.Vector3.Distance(member.Position, c.Players[4].Position) < 20)
                throw new InvalidDataException("Party regroup overlapped another player");
            var before = member.Position = c.Scene!.MoveAndSlide(start, new(-65, 0));
            float previous = System.Numerics.Vector3.Distance(start, before);
            run.MovePlayer(default, 1f / 60);
            if (previous < 55 || System.Numerics.Vector3.Distance(start, member.Position) >= previous ||
                System.Numerics.Vector3.Distance(before, member.Position) > 4)
                throw new InvalidDataException("Nearby follower should walk to the stationary leader");
        }

        private static int CheckSaves(string path, string[] args)
        {
            var data = Pal5GameData.Load(path);
            var points = data.StorySnapshots;
            int start = Math.Clamp(ArgInt(args, "--start", 0), 0, points.Count);
            CheckSnapshotCoverage(data, points);
            Pal5RuntimeChecks.Run(data);
            var timer = Stopwatch.StartNew();
            for (int i = start; i < points.Count; i++)
            {
                var point = points[i];
                if (point.Snapshot is not { } save)
                    throw new InvalidDataException($"剧情点 {i + 1} 缺少采集快照。");
                ValidateSnapshot(data, i + 1, point.Map, point.Progress, point.Quest, point.Label, save);
                if ((i + 1) % 25 == 0 || i + 1 == points.Count)
                    Console.WriteLine($"restored {i + 1}/{points.Count} snapshots " +
                                      $"({timer.Elapsed.TotalSeconds:0.0}s)");
            }
            if (points.Count > 0 && points[0].Snapshot is { } first)
                CheckContinuationSmoke(data, points[0], first);
            Console.WriteLine($"snapshots restorable: {points.Count - start}/{points.Count} in " +
                              $"{timer.Elapsed.TotalSeconds:0.0}s");
            return 0;
        }

        /// <summary>
        /// Restores every CLI-recorded quest-update snapshot through the same
        /// parse/FromSave path the in-game story menu uses. Nothing is written
        /// to disk; the disposable director only proves the snapshot is usable.
        /// </summary>
        private static int CheckSnapshots(string path, string[] args)
        {
            if (args.Length == 0) return Usage();
            var data = Pal5GameData.Load(path);
            using var document = JsonDocument.Parse(ReadSnapshotJson(args[0]));
            var root = document.RootElement;
            if (root.GetProperty("schema").GetInt32() != 1 ||
                root.GetProperty("game").GetString() != data.Profile.GameId ||
                root.GetProperty("profile").GetString() !=
                    (data.Profile == Pal5Profile.Prequel ? "prequel" : "original"))
                throw new InvalidDataException("快照文件版本、游戏或 profile 不匹配。");
            var points = root.GetProperty("points").EnumerateArray().ToArray();
            if (points.Length == 0)
                throw new InvalidDataException("快照文件为空。");
            var timer = Stopwatch.StartNew();
            for (int i = 0; i < points.Length; i++)
            {
                var element = points[i];
                int index = element.GetProperty("Index").GetInt32();
                int map = element.GetProperty("Map").GetInt32();
                int progress = element.GetProperty("Progress").GetInt32();
                int quest = element.GetProperty("Quest").GetInt32();
                string label = element.GetProperty("Label").GetString() ?? string.Empty;
                var save = Pal5Save.Parse(data, element.GetProperty("Save").GetRawText());
                ValidateSnapshot(data, index, map, progress, quest, label, save, allowPlacementMigration: true);
                if ((i + 1) % 25 == 0 || i + 1 == points.Length)
                    Console.WriteLine($"restored {i + 1}/{points.Length} snapshots ({timer.Elapsed.TotalSeconds:0.0}s)");
            }
            Console.WriteLine($"snapshots restorable: {points.Length}/{points.Length} in " +
                              $"{timer.Elapsed.TotalSeconds:0.0}s");
            return 0;
        }

        private static void CheckSnapshotCoverage(Pal5GameData data, IReadOnlyList<Pal5StoryPoint> points)
        {
            // Only enforce current recording invariants on the embedded catalog.
            // Legacy snapshots predate the Disabled field.
            if (data.Profile == Pal5Profile.Original &&
                !points.Any(p => p.Map == 14 && p.Progress == 2 &&
                    p.Snapshot!.Npcs.Any(n => n.Id == 61 && n.Model == 603 && n.Visible)))
                throw new InvalidDataException("Opening snapshot missing Ma Cheng");
            if (!points.Any(p => p.Snapshot!.Npcs.Any(n => n.Disabled)))
                throw new InvalidDataException("Snapshot catalog lost NPC interaction flags");
            var keys = points.Select(point => (point.Map, point.Progress)).ToHashSet();
            (int Map, int Progress)[] required = data.Profile == Pal5Profile.Prequel
                ? [(1065, 12), (1085, 51), (28, 52), (1068, 82), (1059, 118), (34, 143)]
                : [(24, 11), (11, 17)];
            foreach (var key in required)
                if (!keys.Contains(key))
                    throw new InvalidDataException($"采集快照缺少回归点 {key.Map}/{key.Progress}");
        }

        private static void CheckContinuationSmoke(Pal5GameData data, Pal5StoryPoint point, Pal5Save save)
        {
            using var loaded = Pal5LuaDirector.FromSave(data, save);
            loaded.Context.AutoChoose = true;
            var context = loaded.Context;
            uint? next = context.StoryTrigger ?? context.ExitTrigger;
            if (next == null)
            {
                next = Pal5StoryFlow.Next(data, loaded, context.StoryProgress);
                if (next is uint story)
                {
                    if (context.StoryTrigger != story) Pal5StoryFlow.SatisfyGate(data, context, story);
                    if (context.StoryTrigger != story &&
                        Pal5MapResolver.Resolve(data, story, context.Scene?.MapId ?? 0) is int storyMap &&
                        context.Scene?.MapId != storyMap)
                        context.MapChange(0, storyMap);
                }
            }
            if (next is not uint script)
            {
                Console.WriteLine($"continuation smoke skipped: {point.Label}");
                return;
            }
            if (!loaded.StartScript(script))
                throw new InvalidDataException($"续播冒烟失败：{point.Label} 无法启动脚本 {script}");
            loaded.RunToCompletion(6000);
            if (loaded.Error != null)
                throw new InvalidDataException($"续播冒烟失败：{point.Label} -> {script}", loaded.Error);
            Console.WriteLine($"continuation smoke OK: {point.Label} -> {script}");
        }

        private static string ReadSnapshotJson(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length >= 2 && bytes[0] == 0x1f && bytes[1] == 0x8b)
            {
                using var input = new MemoryStream(bytes);
                using var gzip = new GZipStream(input, CompressionMode.Decompress);
                using var output = new MemoryStream();
                gzip.CopyTo(output);
                return System.Text.Encoding.UTF8.GetString(output.ToArray());
            }
            return System.Text.Encoding.UTF8.GetString(bytes);
        }

        /// <summary>
        /// Verifies one snapshot by restoring it and comparing the re-captured
        /// state. Also keeps the legacy save-format regressions on the matching
        /// collected points (party recovery, v1 map-event conversion).
        /// </summary>
        internal static void ValidateSnapshot(Pal5GameData data, int index, int map, int progress,
            int quest, string label, Pal5Save save, bool allowPlacementMigration = false)
        {
            static string RefItemsKey(Dictionary<int, int>? items) =>
                items == null ? "-" : string.Join(",", items.OrderBy(pair => pair.Key)
                    .Select(pair => $"{pair.Key}={pair.Value}"));
            static bool SameActors(Pal5Save.Actor[] left, Pal5Save.Actor[] right)
            {
                if (left.Length != right.Length) return false;
                var a = left.OrderBy(actor => actor.Id).ToArray();
                var b = right.OrderBy(actor => actor.Id).ToArray();
                for (int i = 0; i < a.Length; i++)
                    if (a[i].Id != b[i].Id || a[i].Model != b[i].Model ||
                        a[i].Position != b[i].Position || a[i].Facing != b[i].Facing ||
                        a[i].Visible != b[i].Visible || a[i].Animation != b[i].Animation ||
                        a[i].Npc != b[i].Npc || a[i].Appear != b[i].Appear || a[i].Disabled != b[i].Disabled ||
                        a[i].Formation != b[i].Formation ||
                        RefItemsKey(a[i].RefItems) != RefItemsKey(b[i].RefItems))
                        return false;
                return true;
            }
            static string EventKey(Pal5MapEvent entry) =>
                $"{entry.Script}|{entry.Center.X:R}|{entry.Center.Y:R}|{entry.Radius:R}|" +
                (entry.Arguments == null ? "-" : string.Join(",",
                    entry.Arguments.Select(value => value.ToString("R",
                        System.Globalization.CultureInfo.InvariantCulture))));

            if (map == 24 && progress == 11) CheckPartyRecovery(data, save);
            if (map == 11 && progress == 17)
            {
                var old = save with { Version = 1, Events = [] };
                using var upgraded = Pal5LuaDirector.FromSave(data, Pal5Save.Parse(data, old.Serialize()));
                upgraded.Context.AutoChoose = true;
                if (upgraded.Context.StoryTrigger != 7017 || !upgraded.Context.Npcs.ContainsKey(101))
                    throw new InvalidDataException("Missing legacy cellar events");
            }
            if (map == 1065 && progress == 12)
            {
                var door = save.Events.Single(e => e.Script == 12037 && e.Arguments is [1]);
                // Legacy v1 doors had geometry but no argument lists.
                var old = save with
                {
                    Version = 1, Events = save.Events.Select(e => e with { Arguments = null }).Reverse().ToArray()
                };
                using var restored = Pal5LuaDirector.FromSave(data, Pal5Save.Parse(data, old.Serialize()));
                restored.Context.AutoChoose = true;
                var migrated = restored.CaptureSave();
                if (migrated.Events.Length != save.Events.Length ||
                    !migrated.Events.Reverse().Zip(save.Events).All(pair =>
                        (pair.First.Arguments ?? []).SequenceEqual(pair.Second.Arguments ?? [])) ||
                    !save.Flags.OrderBy(p => p.Key).SequenceEqual(migrated.Flags.OrderBy(p => p.Key)) ||
                    !save.Items.OrderBy(p => p.Key).SequenceEqual(migrated.Items.OrderBy(p => p.Key)))
                    throw new InvalidDataException("Legacy map event repair changed state or mixed up doors");
                restored.Context.PlayerSetPos(door.Center.X, door.Center.Y);
                if (restored.MovePlayer(default, 0.033f) != door.Script) throw new InvalidDataException("Mingzhou door");
                restored.RunToCompletion(6000);
                if (restored.Context.Scene?.MapId != 112) throw new InvalidDataException("Mingzhou event argument");
            }

            using var loaded = Pal5LuaDirector.FromSave(data, save);
            var context = loaded.Context;
            // External recordings may predate CTR placement. Compare against the
            // migrated input, never the live actors. Embedded fixtures stay strict.
            if (allowPlacementMigration) save = save.NormalizePositions(context.Scene!);
            var roundtrip = Pal5Save.Parse(data, loaded.CaptureSave().Serialize());
            if (!context.CanSave || context.Scene?.MapId != map || context.StoryProgress != progress ||
                context.QuestId != quest ||
                context.MainPlayerId != save.MainPlayer ||
                !context.Players.Keys.OrderBy(key => key).SequenceEqual(
                    save.Players.Select(p => p.Id).OrderBy(key => key)) ||
                !context.Npcs.Values.Where(n => n.Roamer == null).Select(n => n.Handle).OrderBy(key => key).SequenceEqual(
                    save.Npcs.Select(n => n.Id).OrderBy(key => key)) ||
                save.Players.FirstOrDefault(p => p.Id == save.MainPlayer) is not { } savedLeader ||
                !context.Players.TryGetValue(context.MainPlayerId, out var leader) ||
                leader.Position != savedLeader.Position ||
                save.MainPlayer != roundtrip.MainPlayer ||
                save.Map != roundtrip.Map || save.Progress != roundtrip.Progress ||
                save.Quest != roundtrip.Quest || save.MainQuest != roundtrip.MainQuest ||
                save.Music != roundtrip.Music || save.MusicVolume != roundtrip.MusicVolume ||
                save.Filter != roundtrip.Filter || save.Weather != roundtrip.Weather ||
                save.WeatherCount != roundtrip.WeatherCount || save.WeatherSpeed != roundtrip.WeatherSpeed ||
                save.Eye != roundtrip.Eye || save.Look != roundtrip.Look ||
                !SameActors(save.Players, roundtrip.Players) ||
                !SameActors(save.Npcs, roundtrip.Npcs) ||
                !save.Events.Select(EventKey).OrderBy(key => key, StringComparer.Ordinal)
                    .SequenceEqual(roundtrip.Events.Select(EventKey).OrderBy(key => key, StringComparer.Ordinal)) ||
                !save.Flags.OrderBy(pair => pair.Key).SequenceEqual(roundtrip.Flags.OrderBy(pair => pair.Key)) ||
                !save.Items.OrderBy(pair => pair.Key).SequenceEqual(roundtrip.Items.OrderBy(pair => pair.Key)) ||
                !save.Executed.OrderBy(id => id).SequenceEqual(roundtrip.Executed.OrderBy(id => id)) ||
                !save.Includes.OrderBy(id => id).SequenceEqual(roundtrip.Includes.OrderBy(id => id)))
                throw new InvalidDataException($"快照 {index} ({label}) 恢复不一致。");

            if (data.Profile == Pal5Profile.Prequel && (map, progress) is (1085, 51) or (28, 52))
                CheckPrequelFormation(context);
            if (data.Profile == Pal5Profile.Prequel && (map, progress) is (1068, 82) or (1059, 118) or (34, 143))
                CheckPartyTurn(context);
        }

        private static void CheckPartyTurn(Pal5ScriptContext context)
        {
            // A U-turn crosses the followers. No nearby actor should warp
            // just because the leader walked through their personal space.
            const float dt = 1f / 60;
            context.MovePlayer(default, dt);
            var members = context.Players.Where(p => p.Key != context.MainPlayerId && p.Value.Visible)
                .Select(p => p.Value).ToArray();
            if (members.Length == 0) throw new InvalidDataException("No followers in turn fixture");
            var before = new System.Numerics.Vector3[members.Length];
            for (int frame = 0; frame < 360; frame++)
            {
                for (int i = 0; i < members.Length; i++) before[i] = members[i].Position;
                float axis = frame < 120 ? 1 : frame < 300 ? -1 : 0;
                var gate = context.MovePlayer(new(0, axis), dt);
                for (int i = 0; i < members.Length; i++)
                {
                    var delta = members[i].Position - before[i];
                    if (delta.X * delta.X + delta.Z * delta.Z > 4f * 4f)
                        throw new InvalidDataException($"Follower jumped on map {context.Scene?.MapId} frame {frame}");
                }
                if (gate.HasValue && frame >= 240) break;
            }
        }

        private static void CheckPrequelFormation(Pal5ScriptContext context)
        {
            // Script slots 2 and 4 are Xia and Jiang Cheng. Older snapshots
            // assigned both the same offset when Muchang Lan was leading.
            var leader = context.Players[context.MainPlayerId];
            var origin = leader.Position;
            // New recordings already have distinct positions. Reproduce the old save.
            context.Players[4].FormationOffset = context.Players[2].FormationOffset;
            context.Players[4].Position = context.Players[2].Position;
            void CheckSpacing()
            {
                var delta = context.Players[2].Position - context.Players[4].Position;
                if (delta.X * delta.X + delta.Z * delta.Z < 20f * 20f)
                    throw new InvalidDataException("Xia and Jiang Cheng overlap");
            }
            context.MovePlayer(default, 1f / 60);
            CheckSpacing();
            if (leader.Position != origin) throw new InvalidDataException("Formation repair moved the leader");
            context.PlayerRemove(2);
            context.PlayerAdd(2, origin.X, origin.Z);
            context.PlayerSetMainPlayer(1);
            context.PlayerRemove(1);
            context.PlayerAdd(1, origin.X, origin.Z);
            if (context.Players[1].Position.X != origin.X || context.Players[1].Position.Z != origin.Z)
                throw new InvalidDataException("Rejoining leader moved away from the script position");
            context.PlayerSetPos(origin.X, origin.Z);
            var followers = context.Players.Where(p => p.Key != context.MainPlayerId)
                .Select(p => p.Value.FormationOffset).ToArray();
            if (followers.Contains(default) || followers.Distinct().Count() != followers.Length)
                throw new InvalidDataException("Duplicate formation slots after party change");
            CheckSpacing();
            for (int i = 0; i < 180; i++)
            {
                context.MovePlayer(i < 120 ? System.Numerics.Vector2.UnitY : default, 1f / 60);
                CheckSpacing();
            }
        }

        private static int CheckPrequel(string path)
        {
            static void Check(bool ok, string message)
            {
                if (!ok) throw new InvalidDataException("PAL5Q: " + message);
            }
            var data = Pal5GameData.Load(path);
            Check(data.Profile == Pal5Profile.Prequel, "expected prequel data");
            Pal5SkinChecks.Check(data, 13581, 0, 1); // Two ships, different clips.
            Pal5SkinChecks.Check(data, 662, 200);    // Multiple inverse-bind tables.
            Pal5SkinChecks.Check(data, 10132, 0);    // Rigid attachment.
            // Prequel main-character bodies use the 'b' variant: diffuse
            // alpha is a gloss mask, not coverage. Xiahou, Xia, Jiang Cheng
            // and Muchang Lan each have normal-mapped body parts (opaque,
            // alpha-modulated specular) plus separate soft-edge head parts.
            foreach (uint hero in new uint[] { 1, 2, 4, 8 })
            {
                var parts = Pal5ActorModel.Read(data.LoadModel(hero, out _)!).Sections;
                Check(parts.Any(s => s.Surface is
                    { NormalMap: not null, AlphaSpecular: true, AlphaIsSpecularOnly: true, SoftEdge: false }),
                    $"body gloss alpha {hero}");
                Check(parts.Any(s => s.Surface is { SoftEdge: true, AlphaIsSpecularOnly: false }),
                    $"soft fringe {hero}");
            }
            using (var title = Pal5LuaDirector.CreateTitle(data))
            {
                int waves = 0;
                title.Context.SoundRequested += (id, _) => { if (id == 1106) waves++; };
                title.Update(0);
                Check(title.Context.Scene?.Env?.SkyboxAssetId == 28001 && title.Context.MusicId == 299 &&
                    title.ExecutedScripts.Contains(10861), "title map, sunset sky and music");
                Check(title.Context.Npcs[441].Position.Y is > 130 and < 145 &&
                    title.Context.Npcs[527].Animation == 0, "dock and moored ship");
                for (int i = 0; i < 190; i++) title.Update(0.1f);
                Check(title.Error == null && waves > 0 && title.Context.Npcs[527].Animation == 1,
                    "title wave and ship timers");
                Check(data.Flash.Group(943).Cues.Any(c => c.Id == 282) &&
                    data.Flash.Group(944).Cues.Any(c => c.Id == 285), "prequel logo cues");
            }
            var staging = new Pal5ScriptContext(data);
            staging.AutoChoose = false;
            staging.UiPopoChoose([1004, 10205, 17105, 4, 1005, 1006, 2980, 1008]);
            Check(staging.Choice?.Prompt == "您需要点什么？" &&
                  staging.Choice.Options.SequenceEqual(["买", "卖", "算卦", "离开"]), "Mingzhou vendor choices");
            staging.ResolveChoice(3);
            Check(staging.FlagGet(10205) == 4, "fourth choice writes the retail Lua result");
            staging.NpcCreate(1, 51, 0, 0);
            staging.NpcSetAppear(51, 0);
            Check(staging.NpcGone(51), "prequel disappearance");
            staging.NpcSetAppear(51, 1);
            Check(!staging.NpcGone(51), "prequel reappearance");
            var context = new Pal5ScriptContext(data) { AutoChoose = true };
            var visits = new List<int>();
            context.SceneChanged += () =>
            {
                var scene = context.Scene!;
                Check(scene.PatchCount > 0, $"empty terrain in {scene.Name}");
                visits.Add(scene.MapId);
            };
            using var director = new Pal5LuaDirector(context, fastForward: true);
            director.RunToCompletion(6000);
            Check(visits.SequenceEqual([112, 1065]), "opening maps: " + string.Join(",", visits));
            Check(director.ExecutedScripts.Contains(10822) && context.Npcs.ContainsKey(414), "map initialization");
            Check(Math.Abs(context.Npcs[427].Scale.X - 0.2646f) < 0.00001f, "fractional NPC scale");
            Check(context.DialogsShown == 32 && context.FlagGet(6001) == 12 && context.QuestId == 501 &&
                context.StoryTrigger == 7003 && context.Players[1].Visible, "Mingzhou handoff");
            Check(context.MovePlayer(default, 0.033f) == null, "premature story trigger");
            int facingChecks = 0;
            context.VoiceRequested += line =>
            {
                if (line == 75479)
                    Check(context.Dialog?.VisibleText.Contains("不是！\n多少钱") == true, "retail dialogue line break");
                if (line is not (75478 or 75479)) return;
                var xiahou = context.Npcs[1];
                var xia = context.Npcs[2];
                var delta = xia.Position - xiahou.Position;
                var towardXia = System.Numerics.Vector2.Normalize(new(delta.X, delta.Z));
                Check(!xia.IsMoving && context.NpcTurnDone(2) && context.NpcTurnDone(1) &&
                    System.Numerics.Vector2.Dot(xiahou.Facing, towardXia) > 0.95f &&
                    System.Numerics.Vector2.Dot(xia.Facing, -towardXia) > 0.99f,
                    $"face each other after running past Xiahou, line {line}");
                facingChecks++;
            };
            uint? script = null;
            for (int i = 0; i < 120 && script == null; ++i)
                script = director.MovePlayer(System.Numerics.Vector2.UnitY, 1f / 30);
            Check(script == 7003, $"street performance trigger at {context.Players[1].Position}");
            director.RunToCompletion(6000);
            Check(context.FlagGet(6001) == 13 && context.QuestId == 502 && context.DialogsShown > 32,
                $"street performance, quest={context.QuestId} dialogs={context.DialogsShown}");
            Check(facingChecks == 2, "missing Mingzhou confrontation");
            Check(context.StoryTrigger == 12010, "return to the Xiahou residence");
            // Timed speech must release control even without a click.
            for (int i = 0; i < 90; ++i) director.Update(1f / 30);
            Check(context.Dialog == null, "timed dialogue stayed open");
            // The camera faces -X after m001_3. The former shortcut crossed
            // a wall. Climb the two-part stair, then follow the upper streets.
            script = null;
            foreach (var (x, z) in new[]
            {
                (5036, 3692), (4836, 3692), (4816, 3912), (4396, 4292), (4096, 4292),
                (4016, 4072), (4016, 3992), (3916, 3952), (3716, 3952), (3476, 4312),
                (2456, 4392), (2416, 4432), (2296, 4772), (2256, 5032), (2156, 5252)
            })
            {
                for (int i = 0; i < 600 && script == null; ++i)
                {
                    var pos = context.Players[1].Position;
                    var axis = new System.Numerics.Vector2(pos.Z - z, pos.X - x);
                    if (axis.Length() < 0.6f) break; // Below the movement dead zone.
                    script = director.MovePlayer(axis / (data.Profile.ManualMoveSpeed / 30f), 1f / 30);
                    Check(context.Players[1].Position != pos, $"blocked at {pos}");
                }
                var reached = context.Players[1].Position;
                Check(script.HasValue || Math.Abs(reached.X - x) < 0.6f && Math.Abs(reached.Z - z) < 0.6f,
                    $"missed waypoint ({x},{z}) at {reached}");
                if (z == 3912) Check(Math.Abs(reached.Y - 502) < 3, $"stair support {reached}");
                if (script.HasValue) break;
            }
            Check(script == 12010, $"residence gate at {context.Players[1].Position}");
            director.RunToCompletion(6000);
            Check(visits.SequenceEqual([112, 1065, 1066]) && director.ExecutedScripts.Contains(10823) &&
                director.ExecutedScripts.Contains(7004) && context.StoryProgress == 14 && context.QuestId == 503,
                $"residence map={context.Scene?.Name} quest={context.QuestId}");
            Check(context.Scene?.Env?.WaterPlanes is { Length: 4 } planes &&
                planes[0].ModelId == 29002 && Math.Abs(planes[1].Position.X - 3089.885f) < 0.01f &&
                planes.All(plane => data.FindAsset(plane.ModelId) != null), "v21 residence water records");

            // Chapter 1 continuation: m001_5 -> m001_6 -> m001_7/m001_8 -> m001_9.
            // The map initialization script must run after the story script
            // returns, so m001_6's cleanup (npc.Destroy 1/3/11) is followed by
            // a fresh set of map NPCs for m001_7/m001_8.
            Check(director.StartScript(12011, new double[] { 1 }), "start m001_5");
            director.RunToCompletion(6000);
            Check(context.StoryProgress == 15 && context.Scene?.MapId == 1066 && context.QuestId == 504,
                $"m001_5 flag={context.StoryProgress} map={context.Scene?.MapId} quest={context.QuestId}");
            Check(director.StartScript(12011, new double[] { 6 }), "enter night bedroom");
            director.RunToCompletion(6000);
            Check(context.Scene?.MapId == 112 && context.Npcs.ContainsKey(1001),
                $"night bedroom map={context.Scene?.MapId} rest={context.Npcs.ContainsKey(1001)}");
            Check(director.StartScript(8011, new double[] { 1001 }), "sleep m001_6");
            director.RunToCompletion(20000);
            Check(context.FlagGet(6001) == 16 && context.Scene?.MapId == 1090 &&
                director.ExecutedScripts.Contains(7006), "m001_6 night cutscene");
            Check(director.ExecutedScripts.Contains(10842) &&
                context.Events.Any(e => e.Script == 7007), "deferred map script after m001_6");
            Check(context.Npcs.ContainsKey(1) && context.Npcs.ContainsKey(3) &&
                context.Npcs.ContainsKey(11) && context.Npcs.ContainsKey(51) &&
                context.Npcs.ContainsKey(63), "map NPCs restored for m001_7/m001_8");
            Check(data.Config.NpcName(context.Npcs[1].NpcId) == "夏侯瑾轩" &&
                data.Config.NpcName(context.Npcs[3].NpcId) == "姜承" &&
                data.Config.NpcName(context.Npcs[11].NpcId) == "夏侯韬", "restored speaker names");
            int xiahouCombat = 0, jiangCombat = 0;
            context.VoiceRequested += line =>
            {
                if (context.Dialog is not { Speaker: int speaker } || speaker is not (1 or 3 or 11)) return;
                Check(context.Npcs.TryGetValue(speaker, out var speakerNpc),
                    $"missing speaker NPC {speaker} for line {line}");
                Check(!string.IsNullOrWhiteSpace(data.Config.NpcName(speakerNpc!.NpcId)),
                    $"missing speaker name {speaker} for line {line}");
                if (speaker == 1 && line == 75651) xiahouCombat++;
                if (speaker == 3 && line == 75652) jiangCombat++;
            };
            context.PlayerSetPos(2725, 1880);
            Check(director.MovePlayer(default, 1f / 30) == 7007, "m001_7 trigger");
            director.RunToCompletion(20000);
            Check(context.StoryProgress == 17 && context.QuestId == 506 &&
                director.ExecutedScripts.Contains(7008), "m001_7/m001_8 exorcism ending");
            Check(xiahouCombat == 1 && jiangCombat == 1,
                $"m001_8 Xiahou/Jiang speakers xiahou={xiahouCombat} jiang={jiangCombat}");
            Check(director.StartScript(12011, new double[] { 10 }), "return night bedroom");
            director.RunToCompletion(6000);
            Check(context.Scene?.MapId == 112 && context.Npcs.ContainsKey(1001),
                $"second night bedroom map={context.Scene?.MapId} rest={context.Npcs.ContainsKey(1001)}");
            var cameraSes = new List<(int Id, float Duration)>();
            context.CameraSeRequested += (id, duration) => cameraSes.Add((id, duration));
            Check(director.StartScript(8011, new double[] { 1001 }), "sleep m001_9");
            director.RunToCompletion(30000);
            Check(context.FlagGet(6001) == 21 && context.QuestId == 507 && context.Scene?.MapId == 1066,
                $"m001_9 departure flag={context.FlagGet(6001)} quest={context.QuestId} map={context.Scene?.MapId}");
            Check(cameraSes.Any(c => c.Id == 3890 && Math.Abs(c.Duration - 50f) < 0.01f),
                "m001_9 chapter poem 3890");
            var poem = data.Flash.Group(3890);
            Check(Math.Abs(poem.Duration - 50f) < 0.01f && poem.Cues.Count == 11 &&
                poem.Cues[1].Id == 542, "chapter 1 poem cues");
            var poemGlyph = data.Flash.Read(poem.Cues[1]).Single();
            Check(poemGlyph.Sprite == 11166 && poemGlyph.Keys.Count == 2 &&
                poemGlyph.Tint.X < 0.1f && poemGlyph.Tint.Y == 0f, "chapter 1 poem glyph layer");
            var poemPlate = data.Flash.Read(poem.Cues[0]).ToList();
            Check(poemPlate.Count == 2 && poemPlate.All(layer => layer.Tint.X > 0.9f),
                "chapter 1 poem smoke plate");
            int poemAtlases = 0;
            foreach (var cue in poem.Cues)
            foreach (var layer in data.Flash.Read(cue))
            {
                Check(data.UvList.ResolveCard(layer.Sprite) is { } art &&
                    data.UiImagePath(art.Atlas) is not null,
                    $"chapter 1 poem atlas {layer.Sprite}");
                poemAtlases++;
            }
            Check(poemAtlases == 12, $"chapter 1 poem atlas count {poemAtlases}");
            Console.WriteLine($"PAL5Q opening passed: maps={string.Join(",", visits)} dialogs={context.DialogsShown} " +
                              $"quest={context.QuestId} chapter1=flag{context.StoryProgress} poem=3890");
            return 0;
        }

        private static int Story(string path, string[] args)
        {
            bool realTime = args.Contains("--real-time");
            bool single = args.Contains("--single") || args.Contains("--once");
            bool quiet = args.Contains("--quiet");
            int until = ArgInt(args, "--until", int.MaxValue);
            uint from = (uint)Math.Max(1, ArgInt(args, "--from", 1));
            string? reportPath = ArgValue(args, "--report");
            string? snapshotPath = ArgValue(args, "--snapshots");
            Pal5LuaDirector.TraceLoads = args.Contains("--trace-loads");

            Pal5GameData data = Pal5GameData.Load(path);
            int limit = Math.Max(1, ArgInt(args, "--limit", data.Profile == Pal5Profile.Prequel ? 2000 : 400));
            var context = new Pal5ScriptContext(data) { AutoAdvanceDialogs = !realTime, AutoChoose = true };
            using var director = new Pal5LuaDirector(context, fastForward: !realTime);
            var segments = new List<StorySegment>();
            var snapshots = new List<StorySnapshotPoint>();
            int lastQuestUpdate = 0;
            var started = new HashSet<uint>();
            var skipped = new List<uint>();
            var timer = Stopwatch.StartNew();

            uint script = from;
            string kind = from == 1 ? "new-game" : "start";
            double[]? pendingArgs = null;
            var triedDoors = new HashSet<(int Map, int Progress, uint Script, string Args)>();
            var triedRest = new HashSet<(int Map, int Progress, int Handle)>();
            var triedEvents = new HashSet<(int Map, int Progress, uint Script, string Args, int Rev)>();
            var triedTalks = new HashSet<(int Map, int Progress, int Handle, uint Script)>();
            Pal5StoryFlow.Pal5GateOverride? pendingGate = null;
            bool pendingMapSwitch = false;
            string? stopReason = null;
            var notices = new List<string>();
            for (int index = 0; index < limit; ++index)
            {
                Pal5ScriptEntry? entry = data.Scripts.Find(script);
                string name = entry?.Name ?? $"<missing:{script}>";
                (int Chapter, int Part, string Variant)? order = Pal5StoryFlow.Describe(data, script);
                int flagBefore = context.StoryProgress;
                int dialogsBefore = context.DialogsShown;
                int choicesBefore = context.ChoicesMade.Count;
                int resumesBefore = director.ResumeCount;
                int yieldsBefore = director.YieldCount;
                long startedAt = Stopwatch.GetTimestamp();

                bool readable = entry != null && data.Vfs.Exists("/" + entry.RelativePath.Replace('\\', '/'));
                // The constructor already prepared NewGame just like the frontend.
                bool launched = readable && ((index == 0 && script == 1) || director.StartScript(script, pendingArgs));
                pendingArgs = null;
                if (!launched)
                {
                    skipped.Add(script);
                    notices.Add(readable
                        ? $"cannot start script {script} ({name})"
                        : $"script {script} ({name}) is missing from disk");
                    if (!quiet)
                    {
                        Console.WriteLine($"[skip] {script,5} {name,-18} " +
                            (readable ? "not startable (encrypted?)" : "missing from disk"));
                    }
                    if (single) break;
                    uint? retry = Pal5StoryFlow.Next(data, director, context.StoryProgress,
                        new HashSet<uint>(skipped));
                    if (retry == null || retry == script || skipped.Contains(retry.Value))
                    {
                        if (data.Profile == Pal5Profile.Prequel &&
                            FindDirectMainline(data, context, started) is { } directAfterSkip)
                        {
                            script = directAfterSkip.Script;
                            kind = "direct";
                            pendingArgs = null;
                            notices.Add($"direct mainline {directAfterSkip.Script} -> flag {directAfterSkip.Target}");
                            continue;
                        }
                        stopReason ??= $"no next script after skipping {script} (flag {context.StoryProgress})";
                        break;
                    }
                    var skipPrepared = PrepareNext(data, context, retry.Value, notices);
                    pendingGate = skipPrepared.Gate;
                    pendingMapSwitch = skipPrepared.MapSwitched;
                    script = retry.Value;
                    kind = "after-skip";
                    continue;
                }

                started.Add(script);
                try
                {
                    Run(director, realTime);
                }
                catch (Exception error)
                {
                    stopReason = $"script {script} ({name}) failed: {error.GetBaseException().Message}";
                    Console.Error.WriteLine($"[PAL5] {stopReason}");
                    break;
                }

                context.CloseDialog();
                context.CompleteCameraLerp();
                if (snapshotPath != null && director.Error == null &&
                    context.QuestUpdateCount != lastQuestUpdate && context.CanSave)
                {
                    if (context.QuestId > 0)
                    {
                        lastQuestUpdate = context.QuestUpdateCount;
                        int snapMap = context.Scene!.MapId;
                        var snapSave = director.CaptureSave().NormalizePositions(context.Scene) with { SavedUtc = DateTime.UnixEpoch };
                        string snapQuest = data.Config.QuestName(context.QuestId) ?? string.Empty;
                        string snapMapName = data.Config.MapName(snapMap) ?? context.Scene.Info?.DisplayName ?? context.Scene.Name;
                        snapshots.Add(new StorySnapshotPoint(snapshots.Count + 1, snapMap, snapMapName,
                            context.StoryProgress, context.QuestId, snapQuest,
                            $"{snapQuest} · {snapMapName}", snapSave));
                    }
                    else lastQuestUpdate = context.QuestUpdateCount;
                }
                int flagAfter = context.StoryProgress;
                var segment = new StorySegment(
                    index + 1, kind, script, name,
                    order?.Chapter ?? 0, order?.Part ?? 0, order?.Variant ?? string.Empty,
                    context.Scene?.MapId ?? 0, context.Scene?.Name ?? string.Empty,
                    flagBefore, flagAfter, context.QuestId,
                    context.DialogsShown - dialogsBefore, context.Npcs.Count, context.Players.Count,
                    director.ResumeCount - resumesBefore, director.YieldCount - yieldsBefore,
                    Stopwatch.GetElapsedTime(startedAt).TotalSeconds,
                    context.StoryTrigger, context.ExitTrigger,
                    pendingGate?.Flag, pendingGate?.Value, pendingMapSwitch,
                    context.CanSave, context.EventCount, data.Config.QuestName(context.QuestId) ?? string.Empty,
                    context.ChoicesMade.Count - choicesBefore);
                segments.Add(segment);
                pendingGate = null;
                pendingMapSwitch = false;
                if (!quiet)
                {
                    string chapter = order is { } o ? $"m{o.Chapter:000}_{o.Part}" : "-";
                    Console.WriteLine(
                        $"[{index + 1,3}] {kind,-9} {script,5} {name,-18} {chapter,-10} " +
                        $"map {segment.MapId,4} {segment.MapName,-20} flag {flagBefore,3}->{flagAfter,-3} " +
                        $"quest {segment.Quest,3} dialogs {segment.Dialogs,4} npcs {segment.Npcs,3} " +
                        $"{segment.Seconds,6:0.00}s{(segment.GateFlag is int gf ? $" gate {gf}={segment.GateValue}" : string.Empty)}");
                }

                if (single) break;
                if (flagAfter >= until)
                {
                    stopReason = $"reached flag {data.Profile.StoryFlag}={flagAfter}";
                    break;
                }

                // A finished cutscene can hand control back next to a map
                // exit. Follow that exit once before guessing the next
                // chapter, mirroring the in-game automatic progression.
                if (context.CanExplore && context.StoryTrigger == null &&
                    context.ExitTrigger is uint exit && started.Add(exit))
                {
                    script = exit;
                    kind = "exit";
                    continue;
                }

                uint? next = Pal5StoryFlow.Next(data, director, context.StoryProgress,
                    new HashSet<uint>(skipped));
                bool door = false;
                bool rest = false;
                bool trigger = false;
                bool talk = false;
                if (next == null && data.Profile == Pal5Profile.Prequel &&
                    TryMapEvent(data, context, triedEvents) is { } mapEvent)
                {
                    // Prequel story beats can be walk-in event points (e.g.
                    // m001_7 at flag 16) rather than doors. Enter the radius
                    // through the same movement path the player uses.
                    pendingArgs = mapEvent.Arguments;
                    next = mapEvent.Script;
                    kind = "trigger";
                    trigger = true;
                    notices.Add($"event {mapEvent.Script} in {context.Scene?.Name}");
                }
                if (!trigger && next == null && data.Profile == Pal5Profile.Prequel &&
                    TryNpcTalk(data, context, triedTalks) is { } talkInfo)
                {
                    // Party/story NPC interactions invoke the NPC config's
                    // touch script with the map NPC handle (e.g. Jiang Cheng
                    // at Qingbipo night calls m002_3).
                    pendingArgs = talkInfo.Args;
                    next = talkInfo.Script;
                    kind = "talk";
                    talk = true;
                    notices.Add($"talk {talkInfo.Handle}/{talkInfo.Script} in {talkInfo.Map}");
                }
                if (!trigger && !talk && next == null && data.Profile == Pal5Profile.Prequel && TryRest(context, triedRest) is { } restInfo)
                {
                    // In the original the player uses the rest-point NPC, which
                    // calls sleep_touch(handle). Walk there and dispatch it so
                    // the sleep choice and following cutscene run headlessly.
                    pendingArgs = restInfo.Args;
                    next = RestScript;
                    kind = "rest";
                    rest = true;
                    notices.Add($"rest {restInfo.Handle} in {restInfo.Map}");
                }
                if (!trigger && !talk && !rest && next == null && data.Profile == Pal5Profile.Prequel && context.Scene is { } doorScene)
                {
                    // The prequel hands off through walk-in map events (doors),
                    // not ordered chapters. Try each registered Map_* event once
                    // per map; the scripts guard by flag and return early.
                    Pal5MapEvent? bestDoor = null;
                    int bestScore = int.MinValue;
                    string bestKey = string.Empty;
                    foreach (var candidate in context.Events)
                    {
                        string doorName = data.Scripts.Find(candidate.Script)?.Name ?? string.Empty;
                        if (!doorName.StartsWith("Map_", StringComparison.OrdinalIgnoreCase)) continue;
                        string key = candidate.Arguments == null
                            ? string.Empty
                            : string.Join(",", candidate.Arguments.Select(a => a.ToString("R")));
                        if (triedDoors.Contains((doorScene.MapId, context.StoryProgress, candidate.Script, key))) continue;
                        int score = DoorScore(data, candidate.Script, candidate.Arguments, context.StoryProgress);
                        if (score <= bestScore) continue;
                        bestDoor = candidate;
                        bestScore = score;
                        bestKey = key;
                    }
                    if (bestDoor is { } pickedDoor)
                    {
                        triedDoors.Add((doorScene.MapId, context.StoryProgress, pickedDoor.Script, bestKey));
                        pendingArgs = pickedDoor.Arguments;
                        next = pickedDoor.Script;
                        kind = "event";
                        door = true;
                        notices.Add($"door {pickedDoor.Script}[{bestKey}] in {doorScene.Name}");
                    }
                    else if (TryChoiceEvent(data, context, triedEvents) is { } choiceEvent)
                    {
                        pendingArgs = choiceEvent.Arguments;
                        next = choiceEvent.Script;
                        kind = "trigger";
                        trigger = true;
                        notices.Add($"choice-event {choiceEvent.Script} in {doorScene.Name}");
                    }
                }

                if (door || rest || trigger || talk)
                {
                    script = next!.Value;
                    continue;
                }

                if (next == null && data.Profile == Pal5Profile.Prequel &&
                    FindDirectMainline(data, context, started) is { } direct)
                {
                    // A prequel beat may sit behind a minigame/pit/battle-side
                    // sequence that the headless harness does not simulate.
                    // Advance to the next guarded mainline script directly and
                    // record the bypass in the report.
                    script = direct.Script;
                    kind = "direct";
                    pendingArgs = null;
                    notices.Add($"direct mainline {direct.Script} -> flag {direct.Target}");
                    continue;
                }
                if (next == null)
                {
                    stopReason ??= $"no mainline script after {script} (flag {flagAfter})";
                    if (args.Contains("--explain"))
                    {
                        Console.WriteLine($"[explain] explore={context.CanExplore} controlled={context.PlayerControlled} " +
                            $"finished={context.Finished} dialog={context.Dialog != null} choice={context.Choice != null} " +
                            $"movie={context.MoviePlaying} events={context.Events.Count} npcs={context.Npcs.Count} " +
                            $"players={context.Players.Count} main={context.MainPlayerId}");
                        ExplainStop(data, director, script);
                    }
                    break;
                }

                if (next.Value == script)
                {
                    stopReason = $"script {script} selected itself; chain stopped";
                    break;
                }

                var prepared = PrepareNext(data, context, next.Value, notices);
                pendingGate = prepared.Gate;
                pendingMapSwitch = prepared.MapSwitched;
                script = next.Value;
                kind = "story";
            }

            int finalFlag = context.StoryProgress;
            if (stopReason == null && !single && segments.Count >= limit)
                stopReason = $"limit {limit} reached";
            if (stopReason != null && stopReason.StartsWith("no mainline script", StringComparison.Ordinal) &&
                finalFlag >= data.Profile.EndingFlag)
                stopReason = $"mainline completed (flag {finalFlag})";
            Console.WriteLine();
            Console.WriteLine(
                $"chain: segments={segments.Count} story={segments.Count(s => s.Kind is "new-game" or "start" or "story" or "after-skip" or "event" or "rest" or "trigger" or "talk" or "direct")} " +
                $"exit={segments.Count(s => s.Kind == "exit")} skipped={skipped.Count} " +
                $"nested={director.NestedScripts.Count} " +
                $"final flag {data.Profile.StoryFlag}={finalFlag} dialogs={context.DialogsShown} " +
                $"choices={context.ChoicesMade.Count} time={timer.Elapsed.TotalSeconds:0.0}s");
            if (stopReason != null) Console.WriteLine($"stop: {stopReason}");
            if (notices.Count != 0)
            {
                Console.WriteLine($"notices: {notices.Count} (first 5: {string.Join("; ", notices.Take(5))})");
            }

            var checkpoints = segments
                .Where(segment => segment.CanSave && segment.Events > 0 && segment.MapId != 0)
                .Select(segment => new
                {
                    Map = segment.MapId,
                    Progress = segment.FlagAfter,
                    Quest = segment.Quest,
                    QuestName = segment.QuestName,
                    Label = $"{segment.QuestName} · {segment.MapName}",
                    Script = segment.Script,
                })
                .GroupBy(point => (point.Map, point.Progress))
                .Select(group => group.First())
                .OrderBy(point => point.Progress).ThenBy(point => point.Map)
                .ToList();
            var points = data.StorySnapshots;
            var reachedPoints = points.Select(point => new
            {
                point.Map, point.Progress, point.Label,
                Reached = segments.Any(segment =>
                    segment.MapId == point.Map && segment.FlagBefore <= point.Progress &&
                    point.Progress <= segment.FlagAfter),
            }).ToList();
            Console.WriteLine($"story points: {reachedPoints.Count(p => p.Reached)}/{reachedPoints.Count} " +
                $"({string.Join(", ", reachedPoints.Where(p => !p.Reached).Select(p => $"{p.Map}/{p.Progress}"))})");
            Console.WriteLine($"checkpoint candidates: {checkpoints.Count} (saveable segment ends)");

            if (reportPath != null)
            {
                var chapters = segments
                    .Where(segment => segment.Chapter > 0)
                    .GroupBy(segment => segment.Chapter)
                    .OrderBy(group => group.Key)
                    .Select(group => new
                    {
                        Chapter = group.Key,
                        Segments = group.Count(),
                        FirstScript = group.First().Script,
                        LastScript = group.Last().Script,
                        Maps = group.Select(segment => segment.MapId).Distinct().OrderBy(id => id).ToArray(),
                        FlagFrom = group.Min(segment => Math.Min(segment.FlagBefore, segment.FlagAfter)),
                        FlagTo = group.Max(segment => Math.Max(segment.FlagBefore, segment.FlagAfter)),
                        Dialogs = group.Sum(segment => segment.Dialogs),
                    }).ToList();
                var report = new
                {
                    generatedUtc = DateTime.UtcNow,
                    dataRoot = data.Vfs.Root,
                    game = data.Profile.GameId,
                    profile = data.Profile == Pal5Profile.Prequel ? "prequel" : "original",
                    finalFlag,
                    finalMap = context.Scene?.MapId ?? 0,
                    finalQuest = context.QuestId,
                    totalDialogs = context.DialogsShown,
                    elapsedSeconds = Math.Round(timer.Elapsed.TotalSeconds, 1),
                    stopReason,
                    notices,
                    segments,
                    chapters,
                    skipped,
                    nested = director.NestedScripts.OrderBy(id => id).Select(id =>
                    {
                        var order = Pal5StoryFlow.Describe(data, id);
                        return new
                        {
                            Id = id,
                            Name = data.Scripts.Find(id)?.Name ?? string.Empty,
                            Chapter = order?.Chapter ?? 0,
                            Part = order?.Part ?? 0,
                        };
                    }).ToArray(),
                    storyPoints = reachedPoints,
                    checkpoints,
                    choices = context.ChoicesMade.Select(choice => new
                    {
                        choice.FlagId,
                        choice.Prompt,
                        choice.Options,
                        choice.Picked,
                        choice.Value,
                        choice.MapId,
                        choice.Progress,
                    }).ToArray(),
                };
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
                File.WriteAllText(reportPath, JsonSerializer.Serialize(report,
                    new JsonSerializerOptions { WriteIndented = true }));
                Console.WriteLine($"report: {Path.GetFullPath(reportPath)}");
            }

            if (snapshotPath != null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(snapshotPath))!);
                var snapshotReport = new
                {
                    schema = 1,
                    game = data.Profile.GameId,
                    profile = data.Profile == Pal5Profile.Prequel ? "prequel" : "original",
                    generatedUtc = DateTime.UtcNow,
                    count = snapshots.Count,
                    points = snapshots,
                };
                byte[] payload = JsonSerializer.SerializeToUtf8Bytes(snapshotReport,
                    new JsonSerializerOptions { IncludeFields = true });
                string fullPath = Path.GetFullPath(snapshotPath);
                if (snapshotPath.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
                {
                    using var file = File.Create(fullPath);
                    using var gzip = new GZipStream(file, CompressionLevel.SmallestSize);
                    gzip.Write(payload);
                }
                else File.WriteAllBytes(fullPath, payload);
                Console.WriteLine($"snapshots: {snapshots.Count} -> {fullPath}" +
                                  (snapshotPath.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ? " (gzip)" : ""));
            }

            return director.Error == null && segments.Count > 0 ? 0 : 2;
        }

        private sealed record StorySnapshotPoint(int Index, int Map, string MapName, int Progress,
            int Quest, string QuestName, string Label, Pal5Save Save);

        private sealed record StorySegment(
            int Index, string Kind, uint Script, string Name, int Chapter, int Part, string Variant,
            int MapId, string MapName, int FlagBefore, int FlagAfter, int Quest,
            int Dialogs, int Npcs, int Players, int Resumes, int Yields, double Seconds,
            uint? StoryTrigger, uint? ExitTrigger, int? GateFlag, int? GateValue, bool MapSwitched,
            bool CanSave, int Events, string QuestName, int Choices);

        /// <summary>Runs one script, fast-forwarding unless real time was requested.</summary>
        private static void Run(Pal5LuaDirector director, bool realTime)
        {
            if (!realTime)
            {
                director.RunToCompletion();
                return;
            }

            var clock = Stopwatch.StartNew();
            while (!director.Finished && clock.Elapsed < TimeSpan.FromMinutes(20))
            {
                director.Update(1f / 30f);
                Thread.Sleep(33);
            }

            if (!director.Finished) throw new TimeoutException("PAL5 script did not finish in 20 minutes");
        }

        private const uint RestScript = 8011;
        private static readonly int[] RestHandles = [1001, 1002, 1003, 1004, 1005, 1006, 1007];

        /// <summary>Finds an untried rest-point NPC, moves the player to it and
        /// returns the sleep_touch(handle) arguments for script 8011.</summary>
        private static (double[] Args, int Handle, string Map)? TryRest(
            Pal5ScriptContext context, HashSet<(int Map, int Progress, int Handle)> tried)
        {
            if (context.Scene is not { } scene) return null;
            foreach (int handle in RestHandles)
            {
                if (!context.Npcs.TryGetValue(handle, out Pal5NpcState? npc) || !npc.Visible || npc.Appear == 2)
                    continue;
                if (!tried.Add((scene.MapId, context.StoryProgress, handle))) continue;
                context.PlayerSetPos(npc.Position.X, npc.Position.Z);
                return (new double[] { handle }, handle, scene.Name);
            }
            return null;
        }

        /// <summary>Finds a visible NPC whose config touch script matches the
        /// current story flag and calls a mainline script; moves the player
        /// next to it and invokes the touch script with the NPC handle.</summary>
        private static (uint Script, double[] Args, int Handle, string Map)? TryNpcTalk(
            Pal5GameData data, Pal5ScriptContext context,
            HashSet<(int Map, int Progress, int Handle, uint Script)> tried)
        {
            if (context.Scene is not { } scene) return null;
            foreach (Pal5NpcState npc in context.Npcs.Values)
            {
                if (!npc.Visible || npc.Appear == 2) continue;
                if (data.Config.NpcScript(npc.NpcId) is not uint script) continue;
                if (!tried.Add((scene.MapId, context.StoryProgress, npc.Handle, script))) continue;
                if (!EventMatchesProgress(data, script, context.StoryProgress)) continue;
                string source = ReadScriptText(data, script);
                if (source.Length == 0) continue;
                if (!System.Text.RegularExpressions.Regex.IsMatch(source, @"CallScript\(\s*7\d{3}\s*\)")) continue;
                context.PlayerSetPos(npc.Position.X, npc.Position.Z);
                return (script, new double[] { npc.Handle }, npc.Handle, scene.Name);
            }
            return null;
        }

        /// <summary>Ranks a Map_* door registration for the current story flag.
        /// Doors whose matched id branch contains a choice or the current flag
        /// advance the mainline; plain interior transitions score 0.</summary>
        private static int DoorScore(Pal5GameData data, uint scriptId, double[]? args, int progress)
        {
            string source = ReadScriptText(data, scriptId);
            if (source.Length == 0) return 0;
            string scope = source;
            if (args is { Length: > 0 })
            {
                int id = (int)args[0];
                var match = System.Text.RegularExpressions.Regex.Match(source, $@"\bid\s*==\s*{id}\b");
                if (match.Success)
                {
                    int start = match.Index;
                    int end = source.Length;
                    foreach (System.Text.RegularExpressions.Match next in
                             System.Text.RegularExpressions.Regex.Matches(source.Substring(start + match.Length),
                                 @"\belseif\s+id\s*==|\belse\b"))
                    {
                        end = start + match.Length + next.Index;
                        break;
                    }
                    scope = source[start..Math.Min(end, source.Length)];
                }
            }
            int score = 0;
            if (scope.Contains("DialogChoose", StringComparison.Ordinal) ||
                scope.Contains("PopoChoose", StringComparison.Ordinal)) score += 4;
            if (System.Text.RegularExpressions.Regex.IsMatch(scope, $@"==\s*{progress}\b") ||
                System.Text.RegularExpressions.Regex.IsMatch(scope, $@"\bx\s*==\s*{progress}\b")) score += 2;
            if (scope.Contains("GetValue(6001)", StringComparison.Ordinal)) score += 1;
            return score;
        }

        /// <summary>Finds an untried mainline walk-in event, moves the player
        /// into its radius and returns the event registration.</summary>
        /// <summary>Last-resort walk-in choice event (e.g. the raft at Qingbipo)
        /// tried only after doors, rests and NPC touches exhausted.</summary>
        private static Pal5MapEvent? TryChoiceEvent(Pal5GameData data, Pal5ScriptContext context,
            HashSet<(int Map, int Progress, uint Script, string Args, int Rev)> tried)
        {
            if (!context.CanExplore || context.Scene is not { } scene) return null;
            foreach (var gate in context.Events)
            {
                string name = data.Scripts.Find(gate.Script)?.Name ?? string.Empty;
                if (name.StartsWith("Map_", StringComparison.OrdinalIgnoreCase)) continue;
                string args = gate.Arguments == null
                    ? string.Empty
                    : string.Join(",", gate.Arguments.Select(a => a.ToString("R")));
                if (tried.Contains((scene.MapId, context.StoryProgress, gate.Script, args, context.FlagRevision))) continue;
                string source = ReadScriptText(data, gate.Script);
                if (!source.Contains("DialogChoose", StringComparison.Ordinal) &&
                    !source.Contains("PopoChoose", StringComparison.Ordinal)) continue;
                tried.Add((scene.MapId, context.StoryProgress, gate.Script, args, context.FlagRevision));
                context.PlayerSetPos(gate.Center.X, gate.Center.Y);
                context.MovePlayer(System.Numerics.Vector2.Zero, 1f / 30f);
                return gate;
            }
            return null;
        }

        private static Pal5MapEvent? TryMapEvent(Pal5GameData data, Pal5ScriptContext context,
            HashSet<(int Map, int Progress, uint Script, string Args, int Rev)> tried)
        {
            if (!context.CanExplore || context.Scene is not { } scene) return null;
            Pal5MapEvent? best = null;
            int bestScore = 0;
            string bestArgs = string.Empty;
            foreach (var gate in context.Events)
            {
                string name = data.Scripts.Find(gate.Script)?.Name ?? string.Empty;
                if (name.StartsWith("Map_", StringComparison.OrdinalIgnoreCase)) continue;
                string args = gate.Arguments == null
                    ? string.Empty
                    : string.Join(",", gate.Arguments.Select(a => a.ToString("R")));
                if (tried.Contains((scene.MapId, context.StoryProgress, gate.Script, args, context.FlagRevision))) continue;
                var order = Pal5StoryFlow.Describe(data, gate.Script);
                bool mainline = order is { Chapter: > 0, Part: > 0 and < 1000 };
                bool guard = EventMatchesProgress(data, gate.Script, context.StoryProgress);
                string source = ReadScriptText(data, gate.Script);
                bool choice = source.Contains("DialogChoose", StringComparison.Ordinal) ||
                              source.Contains("PopoChoose", StringComparison.Ordinal);
                bool callsMainline = System.Text.RegularExpressions.Regex.IsMatch(source, @"CallScript\(\s*7\d{3}\s*\)");
                if (mainline) { if (!guard) continue; }
                else if (!(guard && callsMainline)) continue;
                int score = (mainline ? 4 : 0) + (guard ? 2 : 0) + (callsMainline ? 1 : 0) + (choice ? 1 : 0);
                if (score <= bestScore) continue;
                best = gate;
                bestScore = score;
                bestArgs = args;
            }
            if (best is not { } picked) return null;
            tried.Add((scene.MapId, context.StoryProgress, picked.Script, bestArgs, context.FlagRevision));
            context.PlayerSetPos(picked.Center.X, picked.Center.Y);
            context.MovePlayer(System.Numerics.Vector2.Zero, 1f / 30f);
            // Overlapping trigger circles (e.g. m010_1 inside the Gobi exit)
            // must not steal the intended registration.
            return picked;
        }

        /// <summary>The event's source guard must match the current story flag;
        /// this skips future-chapter registrations that share the same map.</summary>
        private static bool EventMatchesProgress(Pal5GameData data, uint scriptId, int progress)
        {
            string source = ReadScriptText(data, scriptId);
            if (source.Length == 0) return false;
            bool hasEqualityGuard = false;
            foreach (System.Text.RegularExpressions.Match match in
                     System.Text.RegularExpressions.Regex.Matches(source,
                         @"flag\.GetValue\(\s*6001\s*\)\s*==\s*(\d+)"))
            {
                if (!int.TryParse(match.Groups[1].Value, out int value)) continue;
                hasEqualityGuard = true;
                if (value == progress) return true;
            }
            // Scripts often alias the flag first: local xz=flag.GetValue(6001).
            foreach (System.Text.RegularExpressions.Match alias in
                     System.Text.RegularExpressions.Regex.Matches(source,
                         @"(\w+)\s*=\s*flag\.GetValue\(\s*6001\s*\)"))
            {
                string name = System.Text.RegularExpressions.Regex.Escape(alias.Groups[1].Value);
                foreach (System.Text.RegularExpressions.Match comparison in
                         System.Text.RegularExpressions.Regex.Matches(source,
                             $@"\b{name}\s*==\s*(\d+)"))
                {
                    if (!int.TryParse(comparison.Groups[1].Value, out int value)) continue;
                    hasEqualityGuard = true;
                    if (value == progress) return true;
                }
            }
            // A live equality guard that did not match current progress must
            // not fall through to the linear heuristic: scripts such as
            // m005_6 set a later flag (61) while guarded at 56.
            if (hasEqualityGuard) return false;
            // Linear beats (e.g. m007_12 after leaving the cell) carry no
            // guard and set the next story flag directly.
            foreach (System.Text.RegularExpressions.Match set in
                     System.Text.RegularExpressions.Regex.Matches(source,
                         @"flag\.SetValue\(\s*6001\s*,\s*(\d+)\s*\)"))
            {
                if (int.TryParse(set.Groups[1].Value, out int value) && value == progress + 1) return true;
            }
            return false;
        }

        /// <summary>Finds the next guarded prequel mainline script that raises
        /// the story flag, used only after all event/door/NPC candidates fail.</summary>
        private static (uint Script, int Target)? FindDirectMainline(
            Pal5GameData data, Pal5ScriptContext context, HashSet<uint> started)
        {
            int progress = context.StoryProgress;
            uint best = 0;
            int bestTarget = int.MaxValue;
            int bestStoredFlag = 0;
            foreach (Pal5ScriptEntry entry in data.Scripts.Entries.Values)
            {
                if (!entry.Name.StartsWith("m", StringComparison.Ordinal)) continue;
                if (started.Contains(entry.Id)) continue;
                if (Pal5StoryFlow.Describe(data, entry.Id) is not { Chapter: > 0, Part: > 0 and < 1000 }) continue;
                string source = ReadScriptText(data, entry.Id);
                if (source.Length == 0) continue;
                int target = int.MaxValue;
                foreach (System.Text.RegularExpressions.Match match in
                         System.Text.RegularExpressions.Regex.Matches(source,
                             @"flag\.SetValue\(\s*6001\s*,\s*(\d+)\s*\)"))
                {
                    if (int.TryParse(match.Groups[1].Value, out int value) && value > progress && value < target)
                        target = value;
                }
                if (target == int.MaxValue || target >= bestTarget) continue;
                if (!EventMatchesProgress(data, entry.Id, progress)) continue;
                best = entry.Id;
                bestTarget = target;
            }
            if (best != 0) return (best, bestTarget);
            // A map-entry or map-change script can call the next mainline
            // script directly while guarded by the current flag (e.g. m032_1
            // is called from Map_zhejianshanzhuang at flag 321 even though the
            // script itself stores a mistyped 32200 flag).
            foreach (Pal5ScriptEntry caller in data.Scripts.Entries.Values)
            {
                string callerSource = ReadScriptText(data, caller.Id);
                if (callerSource.Length == 0 || !callerSource.Contains("CallScript", StringComparison.Ordinal))
                    continue;
                if (!callerSource.Contains("6001", StringComparison.Ordinal)) continue;
                if (!EventMatchesProgress(data, caller.Id, progress)) continue;
                foreach (System.Text.RegularExpressions.Match call in
                         System.Text.RegularExpressions.Regex.Matches(callerSource,
                             @"CallScript\(\s*(\d+)\s*\)"))
                {
                    if (!uint.TryParse(call.Groups[1].Value, out uint targetId) || started.Contains(targetId))
                        continue;
                    double? order = null;
                    if (Pal5StoryFlow.Describe(data, targetId) is { Chapter: > 0, Part: > 0 and < 1000 } described)
                    {
                        order = described.Chapter * 1000.0 + described.Part;
                    }
                    if (order == null) continue;
                    // The called mainline script must itself be current: either
                    // its guard matches or it stores a forward story flag.
                    string targetSource = ReadScriptText(data, targetId);
                    int stored = 0;
                    foreach (System.Text.RegularExpressions.Match set in
                             System.Text.RegularExpressions.Regex.Matches(targetSource,
                                 @"flag\.SetValue\(\s*6001\s*,\s*(\d+)\s*\)"))
                    {
                        if (int.TryParse(set.Groups[1].Value, out int value) && value > stored) stored = value;
                    }
                    if (System.Text.RegularExpressions.Regex.IsMatch(targetSource,
                            @"flag\.GetValue\(\s*6001\s*\)"))
                    {
                        // The target has its own story guard; a stored flag
                        // alone must not select a future-chapter script.
                        if (!EventMatchesProgress(data, targetId, progress)) continue;
                    }
                    else if (stored <= progress && !EventMatchesProgress(data, targetId, progress)) continue;
                    if (order.Value < bestTarget)
                    {
                        best = targetId;
                        bestTarget = (int)order.Value;
                        bestStoredFlag = stored;
                    }
                }
            }
            return best == 0 ? null : (best, bestStoredFlag);
        }

        private static string ReadScriptText(Pal5GameData data, uint scriptId)
        {
            try
            {
                if (data.Scripts.Find(scriptId) == null) return string.Empty;
                return StripScriptComments(Pal5Gbk.Decode(data.Scripts.ReadSource(data.Vfs, scriptId)));
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        private static string StripScriptComments(string source)
        {
            // Drop Lua block comments and line comments before matching guards
            // or CallScript/choice calls. Commented-out branches in retail
            // scripts otherwise look like live triggers.
            source = System.Text.RegularExpressions.Regex.Replace(source,
                @"--\[(=*)\[.*?\]\1\]", string.Empty,
                System.Text.RegularExpressions.RegexOptions.Singleline);
            string[] lines = source.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                int comment = lines[i].IndexOf("--", StringComparison.Ordinal);
                if (comment >= 0) lines[i] = lines[i][..comment];
            }
            return string.Join('\n', lines);
        }

        /// <summary>Applies the gate and map switch the next cutscene needs
        /// and reports whether a map switch happened (for the outline report).</summary>
        private static (Pal5StoryFlow.Pal5GateOverride? Gate, bool MapSwitched) PrepareNext(
            Pal5GameData data, Pal5ScriptContext context, uint next, List<string> notices)
        {
            Pal5StoryFlow.Pal5GateOverride? gate = null;
            bool mapSwitched = false;
            if (context.StoryTrigger != next) gate = Pal5StoryFlow.SatisfyGate(data, context, next);
            if (gate is { } applied) notices.Add($"gate flag {applied.Flag}={applied.Value} for {next}");
            if (context.StoryTrigger != next &&
                Pal5MapResolver.Resolve(data, next, context.Scene?.MapId ?? 0) is int storyMap &&
                context.Scene?.MapId != storyMap)
            {
                context.MapChange(0, storyMap);
                mapSwitched = true;
                notices.Add($"map {storyMap} selected for {next}");
                Console.WriteLine($"[PAL5] map {storyMap} selected for story {next}");
            }

            return (gate, mapSwitched);
        }

        /// <summary>Explains why the chain found no next script: the ordered tail
        /// and which of those scripts were already loaded (includes or events).</summary>
        private static void ExplainStop(Pal5GameData data, Pal5LuaDirector director, uint last)
        {
            var mainline = Pal5StoryFlow.Mainline(data);
            IReadOnlySet<uint> executed = director.ExecutedScripts;
            Console.WriteLine($"[explain] mainline={mainline.Count} executed=" +
                $"{mainline.Count(item => executed.Contains(item.Id))}");
            var order = Pal5StoryFlow.Describe(data, last);
            if (order is { } current)
            {
                foreach (var item in mainline
                             .Where(item => item.Chapter > current.Chapter ||
                                 item.Chapter == current.Chapter && item.Part >= current.Part)
                             .Take(12))
                {
                    Console.WriteLine($"[explain]   {item.Id,5} {item.Name,-18} ch{item.Chapter}.{item.Part} " +
                        $"executed={executed.Contains(item.Id)}");
                }
            }

            var reached = mainline.Where(item => executed.Contains(item.Id))
                .OrderBy(item => item.Chapter).ThenBy(item => item.Part).LastOrDefault();
            Console.WriteLine(reached.Id == 0
                ? "[explain] no mainline script executed"
                : $"[explain] highest executed mainline: {reached.Id} {reached.Name} ch{reached.Chapter}.{reached.Part}");
        }

        private static string? ArgValue(string[] args, string name)
        {
            int index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length && !args[index + 1].StartsWith("--", StringComparison.Ordinal)
                ? args[index + 1]
                : null;
        }

        private static int ArgInt(string[] args, string name, int fallback) =>
            int.TryParse(ArgValue(args, name), out int value) ? value : fallback;

        private static int Model(string path, string[] args)
        {
            if (args.Length == 0 || !uint.TryParse(args[0], out uint id)) return Usage();
            Pal5GameData data = Pal5GameData.Load(path);
            byte[]? bytes = data.LoadModel(id, out string modelPath);
            if (bytes == null)
            {
                Console.Error.WriteLine($"model {id} not found");
                return 1;
            }

            IReadOnlyList<Pal4.Core.Formats.DffClump> clumps = Pal4.Core.Formats.DffReader.Read(bytes);
            Console.WriteLine($"model {id} {modelPath}: {bytes.Length} bytes, {clumps.Count} clumps");
            foreach (Pal4.Core.Formats.DffClump clump in clumps)
            {
                Console.WriteLine($"  frames={clump.Frames.Count} geometries={clump.Geometries.Count} atomics={clump.Atomics.Count} hanim={clump.BoneFrames?.Count ?? 0}");
                foreach (var frame in clump.Frames)
                    Console.WriteLine($"    frame right={frame.Right} up={frame.Up} at={frame.At} pos={frame.Position} parent={frame.Parent}");
                if (clump.BoneFrames != null) Console.WriteLine($"    boneframes=[{string.Join(",", clump.BoneFrames)}]");
                foreach (var atomic in clump.Atomics.Take(4))
                    Console.WriteLine($"    atomic frame={atomic.Frame} geom={atomic.Geometry} flags=0x{atomic.Flags:x8} ext=[{string.Join(",", atomic.Extensions.Select(e => $"0x{e.Type:x}"))}]");
                foreach (Pal4.Core.Formats.DffGeometry geometry in clump.Geometries.Take(3))
                {
                    float gminX=float.MaxValue,gmaxX=float.MinValue,gminY=float.MaxValue,gmaxY=float.MinValue,gminZ=float.MaxValue,gmaxZ=float.MinValue;
                    foreach (var pv in geometry.Vertices) { gminX=Math.Min(gminX,pv.X); gmaxX=Math.Max(gmaxX,pv.X); gminY=Math.Min(gminY,pv.Y); gmaxY=Math.Max(gmaxY,pv.Y); gminZ=Math.Min(gminZ,pv.Z); gmaxZ=Math.Max(gmaxZ,pv.Z); }
                    float cmin = 255, cmax = 0, cavg = 0; int cnonzero = 0;
                    foreach (uint c in geometry.VertexColors)
                    {
                        float lum = (((c >> 16) & 0xff) + ((c >> 8) & 0xff) + (c & 0xff)) / 3f;
                        cmin = Math.Min(cmin, lum); cmax = Math.Max(cmax, lum); cavg += lum;
                        if (lum > 4) cnonzero++;
                    }
                    if (geometry.VertexColors.Count > 0) cavg /= geometry.VertexColors.Count;
                    Console.WriteLine($"    geom flags=0x{geometry.Flags:x8} v={geometry.VertexCount} tri={geometry.TriangleCount} uv={geometry.TexCoords.Count} colors={geometry.VertexColors.Count} cmin={cmin:0} cmax={cmax:0} cavg={cavg:0} cnz={cnonzero} firstColor=0x{(geometry.VertexColors.Count > 0 ? geometry.VertexColors[0] : 0):x8} mats={geometry.Materials.Count} skin={(geometry.Extensions.Any(e => e.Type == 0x116) ? "yes" : "no")} bounds x[{gminX:0},{gmaxX:0}] y[{gminY:0},{gmaxY:0}] z[{gminZ:0},{gmaxZ:0}]");
                    if (geometry.TexCoords.Count == 0)
                    {
                        Console.WriteLine($"      verts=[{string.Join(";", geometry.Vertices.Select(v => $"{v.X:0},{v.Y:0},{v.Z:0}"))}]");
                        Console.WriteLine($"      tris=[{string.Join(";", geometry.Triangles.Select(t => $"{t.A},{t.B},{t.C}"))}]");
                    }
                    foreach (var ud in geometry.UserData)
                        if (ud.Strings.Count > 0) Console.WriteLine($"      userdata fmt={ud.Format} strings=[{string.Join("|", ud.Strings.Take(4))}]");
                    foreach (Pal4.Core.Formats.DffMaterial material in geometry.Materials.Take(4))
                    {
                        Console.WriteLine($"      mat tex='{material.TextureName}' mask='{material.AlphaTextureName}' color=0x{material.Color:x8}");
                    }
                }
            }

            return 0;
        }

        private static int Actor(string path, string[] args)
        {
            if (args.Length == 0 || !uint.TryParse(args[0], out uint id)) return Usage();
            Pal5GameData data = Pal5GameData.Load(path);
            byte[]? bytes = data.LoadModel(id, out string modelPath);
            if (bytes == null) return 1;
            var model = Pal5ActorModel.Read(bytes);
            Console.WriteLine($"actor {id} {modelPath}: frames={model.FrameCount} bones={model.BoneCount} sections={model.Sections.Count}");
            foreach (Pal5ActorSection section in model.Sections.Take(8))
            {
                Console.WriteLine($"  section tri={section.Triangles.Length / 3} verts={section.Positions.Length} tex='{section.Material.TextureName}' mask='{section.Material.AlphaTextureName}'");
            }

            if (args.Length >= 2 && int.TryParse(args[1], out int animId))
            {
                byte[]? animBytes = data.LoadAnimation(id, animId, out string animPath);
                if (animBytes != null)
                {
                    Pal4.Core.Formats.Pal4Animation animation = Pal4.Core.Formats.Pal4Animation.Read(animBytes);
                    Console.WriteLine($"anim {animId} {animPath}: duration={animation.Duration:0.000} tracks={animation.Tracks.Count}");
                    foreach (float t in new[] { 0f, animation.Duration * 0.5f, animation.Duration })
                    {
                        model.Sample(animation, t);
                        float minY = float.MaxValue, maxY = float.MinValue;
                        float minX = float.MaxValue, maxX = float.MinValue;
                        float minZ = float.MaxValue, maxZ = float.MinValue;
                        foreach (Pal5ActorSection section in model.Sections)
                        {
                            foreach (System.Numerics.Vector3 p in section.Positions)
                            {
                                minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X);
                                minY = Math.Min(minY, p.Y); maxY = Math.Max(maxY, p.Y);
                                minZ = Math.Min(minZ, p.Z); maxZ = Math.Max(maxZ, p.Z);
                            }
                        }
                        Console.WriteLine($"  t={t:0.00} bounds x[{minX:0},{maxX:0}] y[{minY:0},{maxY:0}] z[{minZ:0},{maxZ:0}]");
                    }
                }
            }
            return 0;
        }

        private static int Effect(string path, string[] args)
        {
            if (args.Length == 0 || !int.TryParse(args[0], out int id)) return Usage();
            Pal5GameData data = Pal5GameData.Load(path);
            Pal5EffectDefinition? effect = data.EffectTable.Find(id);
            if (effect == null)
            {
                Console.Error.WriteLine($"effect {id} not found (or not a type-3 record)");
                return 1;
            }
            Console.WriteLine($"effect {id}: duration={effect.Duration:0.###} components={effect.Components.Count}");
            for (int i = 0; i < effect.Components.Count; i++)
            {
                Pal5EffectComponent c = effect.Components[i];
                string extra = c.Kind switch
                {
                    1 => data.RoleIndex.Find((uint)c.Id)?.NormalizedPath ?? "<missing model>",
                    3 => data.EffectTable.Find(c.Id) != null ? $"type3 duration={data.EffectTable.Find(c.Id)!.Duration:0.###}" : "nested",
                    _ => string.Empty,
                };
                Console.WriteLine($"  [{i}] kind={c.Kind} id={c.Id} delay={c.Delay:0.###} offset={c.Offset} life={c.Life:0.###} " +
                                  $"scale={c.InitialScale} rot={c.InitialRotation} color={c.InitialColor} keys={c.Keyframes.Count} {extra}");
            }
            return 0;
        }

        private static int Anim(string path, string[] args)
        {
            if (args.Length < 2 || !uint.TryParse(args[0], out uint modelId) || !int.TryParse(args[1], out int animId)) return Usage();
            Pal5GameData data = Pal5GameData.Load(path);
            byte[]? bytes = data.LoadAnimation(modelId, animId, out string animPath);
            if (bytes == null)
            {
                Console.Error.WriteLine($"animation {animId} for model {modelId} not found");
                return 1;
            }

            Pal4.Core.Formats.Pal4Animation animation = Pal4.Core.Formats.Pal4Animation.Read(bytes);
            Console.WriteLine($"anim {animId} {animPath}: duration={animation.Duration:0.000}s tracks={animation.Tracks.Count}");
            return 0;
        }

        private static int CheckTextures(string root)
        {
            var data = Pal5GameData.Load(root);
            string folder = data.Vfs.Resolve("/Texture");
            var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                .Where(f => f.EndsWith(".dds", StringComparison.OrdinalIgnoreCase))
                .Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).ToArray();
            int count = data.PrepareTextureIndex();
            if (count == 0) throw new InvalidDataException("Empty DDS index");
            var byName = files.GroupBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase);
            int ambiguous = 0;
            foreach (var group in byName)
            {
                foreach (string file in group)
                {
                    int slash = file.LastIndexOf('/');
                    if (slash < 0) continue;
                    string model = "Model/" + file[..slash] + "/test.dff";
                    string? actual = data.ResolveTexturePath(model, group.Key.ToUpperInvariant());
                    if (!string.Equals(actual, "/Texture/" + file, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"Wrong local texture for {file}: {actual}");
                }

                string? fallback = data.ResolveTexturePath("Model/__missing__/test.dff", group.Key);
                bool unique = group.Count() == 1;
                if (!unique) ambiguous++;
                if (fallback != "/Texture/" + group.First())
                    throw new InvalidDataException($"Invalid global fallback for {group.Key}: {fallback}");
            }
            if (data.ResolveTexturePath("BuildingP5W/jianzhu/test.dff", "__missing_normal_NRM") != null)
                throw new InvalidDataException("Missing normal returned a texture");
            Console.WriteLine($"Texture checks passed: files={files.Length} paths={count} ambiguous={ambiguous}");
            return 0;
        }

        private static int Texture(string path, string[] args)
        {
            if (args.Length < 2) return Usage();
            Pal5GameData data = Pal5GameData.Load(path);
            byte[]? bytes = data.LoadTexture(args[0], args[1]);
            Console.WriteLine(bytes == null
                ? $"texture '{args[1]}' for '{args[0]}' not found"
                : $"texture '{args[1]}': {bytes.Length} bytes (first candidate {data.TextureCandidatesFirst(args[0], args[1])})");
            return bytes == null ? 1 : 0;
        }

        private static int Clean(string[] args)
        {
            Console.WriteLine(Pal5ScriptContext.CleanDialogMarkup(args.Length > 0 ? args[0] : string.Empty));
            return 0;
        }

        private static int Paths(string path, string[] args)
        {
            if (args.Length == 0) return Usage();
            Pal5GameData data = Pal5GameData.Load(path);
            Pal5MapInfo? info = int.TryParse(args[0], out int id) ? data.Maps.Find(id) : data.Maps.Find(args[0]);
            if (info == null) return 1;
            Pal5Scene scene = Pal5Scene.Load(data, info.MapId);
            Console.WriteLine($"paths {scene.Name}: {scene.Paths?.Tracks.Count ?? 0}");
            if (scene.Paths != null)
                foreach (Pal5PathTrack track in scene.Paths.Tracks.Values)
                    Console.WriteLine($"  {track.Name} points={track.Points.Length} type={track.Type} tail=[{string.Join(",", track.Tail)}] first={track.Points.FirstOrDefault()}");
            return 0;
        }

        private static int Uv(string path, string[] args)
        {
            if (args.Length == 0 || !uint.TryParse(args[0], out uint tag)) return Usage();
            Pal5GameData data = Pal5GameData.Load(path);
            var card = data.UvList.ResolveCard(tag);
            Console.WriteLine(card == null
                ? $"uv tag {tag} unresolved (entries {data.UvList.Entries.Count})"
                : $"uv tag {tag}: atlas='{card.Atlas}' uv=({card.U0},{card.U1},{card.V0},{card.V1}) entries={data.UvList.Entries.Count}");
            return card == null ? 1 : 0;
        }

        private static int Props(string path, string[] args)
        {
            if (args.Length == 0) return Usage();
            Pal5GameData data = Pal5GameData.Load(path);
            Pal5MapInfo? info = int.TryParse(args[0], out int id) ? data.Maps.Find(id) : data.Maps.Find(args[0]);
            if (info == null) return 1;
            Pal5Scene scene = Pal5Scene.Load(data, info.MapId);
            var seen = new HashSet<uint>();
            foreach (Pal5Node node in scene.Nod.Nodes)
            {
                if (!seen.Add(node.AssetId)) continue;
                Pal5AssetItem? item = data.FindAsset(node.AssetId);
                if (item == null) { Console.WriteLine($"{node.AssetId,7} <missing>"); continue; }
                byte[]? bytes = data.LoadModel(node.AssetId, out _);
                if (bytes == null) { Console.WriteLine($"{node.AssetId,7} <no dff> {item.NormalizedPath}"); continue; }
                try
                {
                    var clumps = Pal4.Core.Formats.DffReader.Read(bytes);
                    int geoms = 0, uvs = 0, skins = 0, textured = 0;
                    var names = new List<string>();
                    foreach (var clump in clumps)
                    foreach (var geometry in clump.Geometries)
                    {
                        geoms++;
                        if (geometry.TexCoords.Count > 0) uvs++;
                        if (geometry.Extensions.Any(e => e.Type == 0x116)) skins++;
                        foreach (var mat in geometry.Materials)
                            if (mat.TextureName.Length > 0) { textured++; if (names.Count < 3) names.Add(mat.TextureName); }
                    }
                    Console.WriteLine($"{node.AssetId,7} geoms={geoms} uv={uvs} skin={skins} tex={textured} {item.NormalizedPath} [{string.Join(",", names)}]");
                }
                catch (Exception error) { Console.WriteLine($"{node.AssetId,7} ERROR {error.Message} {item.NormalizedPath}"); }
            }
            return 0;
        }

        private static int Scan(string path, string[] args)
        {
            if (args.Length == 0) return Usage();
            Pal5GameData data = Pal5GameData.Load(path);
            string ns = args[0];
            var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (Pal5ScriptEntry entry in data.Scripts.Entries.Values)
            {
                string text;
                try
                {
                    byte[] bytes = data.Scripts.ReadSource(data.Vfs, entry.Id);
                    if (bytes.Length >= 4 && bytes[0] == 'S' && bytes[1] == 'D' && bytes[2] == 'F' && bytes[3] == 'A') continue;
                    text = Pal5Gbk.Decode(bytes);
                }
                catch (Exception)
                {
                    continue;
                }

                foreach (System.Text.RegularExpressions.Match match in
                         System.Text.RegularExpressions.Regex.Matches(text, $@"\b{System.Text.RegularExpressions.Regex.Escape(ns)}\.([A-Za-z_][A-Za-z0-9_]*)\s*\("))
                {
                    string name = match.Groups[1].Value;
                    counts[name] = counts.GetValueOrDefault(name) + 1;
                }
            }

            foreach ((string name, int count) in counts.OrderByDescending(pair => pair.Value))
            {
                Console.WriteLine($"{count,6} {ns}.{name}");
            }

            return 0;
        }
    }
}
