namespace Pal5.Cli
{
    using System.Diagnostics;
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
                    "check-saves" => CheckSaves(data),
                    "check-actors" => CheckActors(data),
                    "check-textures" => CheckTextures(data),
                    "check-spatial" => Pal5SpatialChecks.Run(data),
                    "trace" => Pal5SpatialChecks.Trace(data, rest.Skip(1).ToArray()),
                    "check-prequel" => CheckPrequel(data),
                    "story" => Story(data, rest.Skip(1).ToArray()),
                    "model" => Model(data, rest.Skip(1).ToArray()),
                    "anim" => Anim(data, rest.Skip(1).ToArray()),
                    "actor" => Actor(data, rest.Skip(1).ToArray()),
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
                  story [--real-time]           run NewGame -> first cutscene
                  check-prequel                 verify Mingzhou and walk into the street performance
                  check-saves                   round-trip playable story points and resume their next Lua event
                  check-actors                  opening positions, clips and animation transitions
                  check-textures                verify DDS paths, case and ambiguous fallbacks
                  check-spatial                 validate terrain seams, CTR files and BVH hits
                  trace <mapId> x y z x2 y2 z2  nearest explicit CTR triangle on a segment
                  model <assetId>               DFF clump/geometry stats
                  anim <modelId> <animId>       ANM duration/track count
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
            room.NpcMoveTo(51, 2428, 900, false);
            room.Update(1.5f);
            Check(Math.Abs(room.Npcs[51].Position.Y - 15.04f) < 0.1f, "follow hall steps");
            room.NpcCreateFloat(3501, 63, 2423, 48, 775);
            room.NpcFloatTo(63, 2423, 48, 900);
            room.Update(0.5f);
            Check(room.Npcs[63].Position.Y == 48, "explicit float height");
            var road = new Pal5ScriptContext(data);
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
            Check(MathF.Abs(walker.Position.X - 9) < 0.001f, "half speed");
            context.SetMotionSpeed(100);
            for (int i = 0; i < 6; i++) context.Update(1f / 30);
            Check(MathF.Abs(walker.Position.X - 27) < 0.001f, "normal speed restored");

            var parts = Pal5ActorModel.Read(data.LoadModel(1, out _)!).Sections;
            var cloth = parts.First(s => s.Positions.Length == 172).Surface;
            var leather = parts.First(s => s.Positions.Length == 170).Surface;
            Check(cloth.MaterialFloor && cloth.NormalMap == "JYF_N" && leather.NormalMap == cloth.NormalMap &&
                MathF.Abs(cloth.Specular - 0.1f) < 0.001f && cloth.Exponent == 50 &&
                MathF.Abs(leather.Specular - 0.3f) < 0.001f && leather.Exponent == 70,
                "shared atlas retains distinct cloth and leather gloss");
            Check(parts.Any(s => s.Positions.Length == 957 && s.Surface is { MaterialFloor: true, NormalMap: null }) &&
                parts.Any(s => s.Positions.Length == 1132 && s.Surface.SoftEdge) &&
                parts.Any(s => s.Positions.Length == 52 && s.Surface.AlphaSpecular),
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
                yurou.Sections.Any(s => s.Positions.Length == 736 && s.Surface.NormalMap == null),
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

        private static int CheckSaves(string path)
        {
            var data = Pal5GameData.Load(path);
            foreach (var point in Pal5StoryPoint.For(data.Profile))
            {
                using var seek = new Pal5StorySeek(data, point);
                Pal5LuaDirector? ready;
                do ready = seek.Step(); while (ready == null);
                using var original = ready;
                var save = original.CaptureSave();
                var snapshot = Pal5Save.Parse(data, save.Serialize());
                if (point is { Map: 24, Progress: 11 }) CheckPartyRecovery(data, snapshot);
                if (point is { Map: 11, Progress: 17 })
                {
                    var old = save with { Version = 1, Events = [] };
                    using var upgraded = Pal5LuaDirector.FromSave(data, Pal5Save.Parse(data, old.Serialize()));
                    if (upgraded.Context.StoryTrigger != 7017 || !upgraded.Context.Npcs.ContainsKey(101))
                        throw new InvalidDataException("Missing legacy cellar events");
                }
                if (point is { Map: 1065, Progress: 12 })
                {
                    var door = snapshot.Events.Single(e => e.Script == 12037 && e.Arguments is [1]);
                    // Legacy v1 doors had geometry but no argument lists.
                    var old = save with
                    {
                        Version = 1, Events = save.Events.Select(e => e with { Arguments = null }).Reverse().ToArray()
                    };
                    using var restored = Pal5LuaDirector.FromSave(data, Pal5Save.Parse(data, old.Serialize()));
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
                using var loaded = Pal5LuaDirector.FromSave(data, snapshot);
                var context = loaded.Context;
                if (!context.CanSave || context.Scene?.MapId != point.Map || context.StoryProgress != point.Progress ||
                    context.QuestId != original.Context.QuestId || context.Players.Count != original.Context.Players.Count ||
                    context.Npcs.Count != original.Context.Npcs.Count || context.PlayerGetItemCount(304) != original.Context.PlayerGetItemCount(304) ||
                    context.Players[1].Position != original.Context.Players[1].Position ||
                    context.StoryTrigger != original.Context.StoryTrigger || context.ExitTrigger != original.Context.ExitTrigger)
                    throw new InvalidDataException($"Restore failed at {point.Label}");

                uint next = (context.StoryTrigger ?? context.ExitTrigger)!.Value;
                if (!loaded.StartScript(next)) throw new InvalidDataException($"Cannot resume {next}");
                loaded.RunToCompletion(6000);
                if (context.Scene?.MapId == point.Map && context.StoryProgress == point.Progress)
                    throw new InvalidDataException($"No progress after {point.Label}");
                Console.WriteLine($"Save OK {point.Label} -> {next}");
            }
            return 0;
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
            var context = new Pal5ScriptContext(data);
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
            Console.WriteLine($"PAL5Q opening passed: maps={string.Join(",", visits)} dialogs={context.DialogsShown} quest={context.QuestId}");
            return 0;
        }

        private static int Story(string path, string[] args)
        {
            bool realTime = args.Contains("--real-time");
            Pal5GameData data = Pal5GameData.Load(path);
            var context = new Pal5ScriptContext(data) { AutoAdvanceDialogs = !realTime };
            using var director = new Pal5LuaDirector(context, fastForward: !realTime);
            var timer = Stopwatch.StartNew();
            if (!realTime)
            {
                director.RunToCompletion();
            }
            else
            {
                var clock = Stopwatch.StartNew();
                while (!director.Finished && clock.Elapsed < TimeSpan.FromMinutes(10))
                {
                    director.Update(1f / 30f);
                    Thread.Sleep(33);
                }
            }

            Console.WriteLine($"story finished: {director.Finished} in {timer.Elapsed.TotalSeconds:0.0}s, resumes={director.ResumeCount}, yields={director.YieldCount}");
            Console.WriteLine($"scene={context.Scene?.Name} map={context.Scene?.MapId} npcs={context.Npcs.Count} players={context.Players.Count} dialogs={context.DialogsShown}");
            Console.WriteLine($"flag {data.Profile.StoryFlag}={context.FlagGet(data.Profile.StoryFlag)} music={context.MusicId} wide={context.WideScreen} fade={context.FadeAlpha:0.00} quest={context.QuestId}");
            Console.WriteLine($"camera eye={context.CameraEye} look={context.CameraLook}");
            Console.WriteLine($"npcs: {string.Join(", ", context.Npcs.Values.Take(12).Select(n => $"{n.Handle}:{n.ModelId}@{n.Position.X:0},{n.Position.Z:0}"))}");
            return director.Finished && director.Error == null ? 0 : 2;
        }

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
