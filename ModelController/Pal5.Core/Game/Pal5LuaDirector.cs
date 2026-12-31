namespace Pal5.Core.Game
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Threading.Tasks;
    using Lua;
    using Lua.Runtime;
    using Lua.Standard;
    using Pal5.Core.Formats;

    /// <summary>
    /// Game-time driven PAL5 scripts. All host calls complete synchronously;
    /// only the Lua harness suspends execution, once per wait or dialog poll.
    /// </summary>
    public sealed class Pal5LuaDirector : IDisposable
    {
        private const uint NewGameScriptId = 1;

        private readonly HashSet<uint> _executedScripts = new();
        private readonly HashSet<uint> _nestedScripts = new();
        private readonly List<uint> _includes = new();

        private const string Harness = """
            local function loadScript(id)
              local chunk, name = __pal5_load(id)
              if not chunk then return end
              chunk()
              return _G[name]
            end

            function global.Include(id)
              __pal5_include(id)
              loadScript(id)
            end

            function global.CallScript(id)
              local f = loadScript(id)
              if type(f) == "function" then return f() end
            end

            function global.Wait(sec)
              coroutine.yield(sec or 0.05)
            end

            function global.WaitForCameraLerp()
              while __pal5_camera_lerp() > 0.001 do coroutine.yield(0.05) end
            end

            function global.WaitForCameraSE(owner)
              while __pal5_camera_se_active(owner or 0) == 1 do coroutine.yield(0.05) end
            end

            local rawCreateCameraSE = global.CreateCameraSE
            function global.CreateCameraSE(owner, id, wait)
              rawCreateCameraSE(owner, id, wait)
              if wait == 1 then
                while __pal5_camera_se_active(owner or 0) == 1 do coroutine.yield(0.05) end
              end
            end

            -- NPC conversations can issue several Popo lines and a choice
            -- without any explicit wait. Keep Popo_Auto non-blocking.
            local function blockingLine(show)
              return function(...)
                show(...)
                while __pal5_dialog_open() == 1 do coroutine.yield(0.05) end
              end
            end
            ui.Dialog = blockingLine(ui.Dialog)
            ui.Popo = blockingLine(ui.Popo)

            -- Timed speech allows stage directions to continue. Consecutive
            -- timed lines must not overwrite one another in a single tick.
            local timedDialog = ui.Dialog_t
            function ui.Dialog_t(...)
              while __pal5_timed_dialog() == 1 do coroutine.yield(0.05) end
              timedDialog(...)
            end

            local raw_pal5_choose = ui.DialogChoose
            function ui.DialogChoose(flag, callback, ...)
              raw_pal5_choose(flag, callback, ...)
              while __pal5_choice_open() == 1 do coroutine.yield(0.05) end
              if callback and callback > 0 then global.CallScript(callback) end
            end

            local raw_pal5_popo_choose = ui.PopoChoose
            function ui.PopoChoose(question, flag, callback, count, ...)
              raw_pal5_popo_choose(question, flag, callback, count, ...)
              while __pal5_choice_open() == 1 do coroutine.yield(0.05) end
              if callback and callback > 0 then global.CallScript(callback) end
            end

            function global.WaitForNpcPos(handle, x, z)
              while __pal5_npc_at(handle, x, 0, z) == 0 do coroutine.yield(0.05) end
            end

            function global.WaitForNpcPos3D(handle, x, y, z)
              while __pal5_npc_at(handle, x, y, z) == 0 do coroutine.yield(0.05) end
            end

            function global.WaitForNpcAnim(handle, animation)
              while __pal5_npc_anim_done(handle, animation) == 0 do coroutine.yield(0.05) end
            end

            function global.WaitForNpcTurn(handle)
              while __pal5_npc_turn_done(handle) == 0 do coroutine.yield(0.05) end
            end

            -- The prequel can request synchronous movement/turns with an
            -- extra 1. Without it the next facing calculation uses the
            -- actor's departure position. Omitted flags remain asynchronous.
            local function waitForMove(handle, wait)
              if wait == 1 then
                while __pal5_npc_moving(handle) == 1 do coroutine.yield(0) end
              end
            end

            local function groundMove(move)
              return function(handle, x, z, wait)
                move(handle, x, z)
                waitForMove(handle, wait)
              end
            end
            npc.MoveTo = groundMove(npc.MoveTo)
            npc.RunTo = groundMove(npc.RunTo)
            npc.MoveBackTo = groundMove(npc.MoveBackTo)
            local floatTo = npc.FloatTo
            function npc.FloatTo(handle, x, y, z, wait)
              floatTo(handle, x, y, z)
              waitForMove(handle, wait)
            end

            local function turn(turnFn, argumentCount)
              return function(handle, ...)
                turnFn(handle, ...)
                if select(argumentCount + 1, ...) == 1 then global.WaitForNpcTurn(handle) end
              end
            end
            npc.TurnTo = turn(npc.TurnTo, 2)
            npc.TurnToPos = turn(npc.TurnToPos, 2)
            npc.TurnToNpc = turn(npc.TurnToNpc, 1)

            function global.WaitForPlayerPos(x, z)
              while __pal5_player_at(x, z) == 0 do coroutine.yield(0.05) end
            end

            function global.WaitForNpcDisappear(handle)
              while __pal5_npc_gone(handle) == 0 do coroutine.yield(0.05) end
            end

            function global.WaitForCgEnd()
              while __pal5_movie_playing() == 1 do coroutine.yield(0.05) end
            end

            -- Yield before the next same-resume camera, audio or scene effect.
            -- The frontend resumes only after building the destination scene.
            local changeNoScript = map.ChangeNoScript
            function map.ChangeNoScript(...)
              changeNoScript(...)
              coroutine.yield(0)
            end

            local changeMap = map.Change
            function map.Change(variant, id)
              changeMap(variant, id)
              coroutine.yield(0)
              local setup = __pal5_request_map_script()
              if setup > 0 then global.CallScript(setup) end
            end

            -- Some scripts redefine the global `table` helper (table.lua);
            -- keep the library unpack before game Includes run.
            local unpackArgs = table.unpack
            function __pal5_event()
              return __pal5_event_entry(unpackArgs(__pal5_event_args))
            end

            function __pal5_main()
              NewGame()
              __pal5_done()
            end
            """;

        private readonly LuaState _script = LuaState.Create();
        private readonly LuaStack _results = new();
        private LuaState? _coroutine;
        private Pal5ScriptContext? _context;
        private Pal5Team? _battle;
        public Func<Pal5Team, bool>? BeginBattle { get; set; }
        public bool AwaitingBattle { get; private set; }
        private bool _startingGame;
        private bool _mapScriptPending;
        private bool _mapScriptRunning;
        private readonly PriorityQueue<uint, double>? _titleTimers;
        private readonly Dictionary<uint, LuaFunction> _timerCallbacks = new();
        private double _titleTime;

        // Title NPCs, timers and flags must not leak into NewGame.
        public static Pal5LuaDirector CreateTitle(Pal5GameData data)
        {
            var context = new Pal5ScriptContext(data);
            context.MapChangeNoScript(1, data.Profile.TitleMap);
            var info = context.Scene?.Info;
            if (!data.Profile.ScriptedTitle || info == null || info.ScriptId == 0)
                throw new InvalidDataException("No title map script");
            if (data.TitleMusicId is int music) context.PlayMusic(music, 90);
            return new Pal5LuaDirector(context, false, info.ScriptId);
        }

        public Pal5LuaDirector(Pal5ScriptContext context, bool fastForward = false)
            : this(context, fastForward, null) { }

        private Pal5LuaDirector(Pal5ScriptContext context, bool fastForward, uint? titleScript)
        {
            _context = context;
            FastForward = fastForward;
            if (titleScript.HasValue) _titleTimers = new();
            try
            {
                // Retail scripts come from user-selected data. All file access
                // goes through the indexed VFS. Never open io/os/package/debug.
                _script.OpenBasicLibrary();
                foreach (string key in new[] { "dofile", "loadfile", "load", "collectgarbage" })
                    _script.Environment[key] = LuaValue.Nil;
                _script.OpenTableLibrary();
                _script.OpenStringLibrary();
                _script.OpenMathLibrary();
                _script.OpenCoroutineLibrary();
                RegisterApi();
                Complete(_script.DoStringAsync(Harness, "pal5_harness"));
                if (titleScript is uint id)
                    _coroutine = _script.CreateCoroutine(LoadEntry(id).Read<LuaFunction>());
                else
                {
                    _startingGame = true;
                    LoadEntry(NewGameScriptId);
                    _coroutine = _script.CreateCoroutine(_script.Environment["__pal5_main"].Read<LuaFunction>());
                }
                Context.MovieRequested += OnMovieRequested;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public Pal5Save CaptureSave() => Error == null && Finished
            ? Context.Capture(_executedScripts, _includes) : throw new InvalidOperationException("当前剧情尚未结束。");

        public static Pal5LuaDirector FromSave(Pal5GameData data, Pal5Save save)
        {
            var context = new Pal5ScriptContext(data);
            context.Restore(save);
            if (save.Version == 1 && save.Events.Length != 0 && context.MapScript > 0)
            {
                using var probe = RestoreLua(context.LegacyMapProbe(save), save);
                RestoreMapEntry(probe, save.Map);
                context.RecoverEventArguments(probe.Context);
            }
            if ((save.Monsters == null || save.PlatformHandles == null) && context.MapScript != 0 && (save.Version != 1 || save.Events.Length != 0))
                RecoverLegacyMapActors(context, save);

            var director = RestoreLua(context, save);
            try
            {
                // v1 omitted entire maps outside the old allowlist. In that
                // case the scene also needs the original NPCs and mechanisms.
                if (save.Version == 1 && save.Events.Length == 0 && context.MapScript > 0)
                {
                    context.MapChange(1, save.Map);
                    RestoreMapEntry(director, save.Map);
                    if (!context.CanSave || context.StoryProgress != save.Progress)
                        throw new InvalidDataException("旧存档的地图初始化改变了剧情。");
                }
                return director;
            }
            catch
            {
                director.Dispose();
                throw;
            }
        }

        private static void RecoverLegacyMapActors(Pal5ScriptContext context, Pal5Save save)
        {
            try
            {
                var data = context.Data;
                var source = data.Scripts.ReadSource(data.Vfs, context.MapScript).AsSpan();
                bool monsters = save.Monsters == null && source.IndexOf("CreateMonster"u8) >= 0;
                bool platforms = save.PlatformHandles == null && source.IndexOf("SetCollisionType"u8) >= 0 &&
                    context.Npcs.Values.Any(context.IsBuilding);
                if (!monsters && !platforms) return;
                // Never replay the map entry on the restored actors. The isolated
                // context shares the loaded map, but not quest flags or Lua state.
                using var probe = RestoreLua(context.LegacyMapProbe(save), save);
                // PAL5 NewGame sets up the opening road at flag 1, then hands
                // over control at 2. At 2 the same Lua script spawns the revisit wave.
                if (data.Profile == Pal5Profile.Original && save.Map == 14 && save.Progress == 2)
                    probe.Context.FlagSet(data.Profile.StoryFlag, 1);
                RestoreMapEntry(probe, save.Map);
                if (monsters) context.ImportMonsters(probe.Context);
                if (platforms)
                    foreach (var (handle, platform) in probe.Context.Scene!.Platforms)
                        if (context.Npcs.TryGetValue(handle, out var actor) && actor.ModelId == platform.Actor.ModelId)
                            context.Scene!.Platforms[handle] = (actor, platform.Hull);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Console.Error.WriteLine($"[PAL5] legacy map actor setup {save.Map}: {error.Message}");
            }
        }

        private static void RestoreMapEntry(Pal5LuaDirector director, int map)
        {
            if (!director.StartScript(director.Context.MapScript))
                throw new InvalidDataException("无法恢复旧存档的地图事件。");
            director.RunToCompletion(6000);
            director.FastForward = false;
            if (director.Context.Scene?.MapId != map)
                throw new InvalidDataException("旧存档的地图初始化切换了场景。");
        }

        private static Pal5LuaDirector RestoreLua(Pal5ScriptContext context, Pal5Save save)
        {
            var director = new Pal5LuaDirector(context);
            try
            {
                director.ReleaseCoroutine();
                // Restore shared definitions such as PAL5Q macro.lua, never
                // invoke NewGame or replay completed story entry points.
                foreach (uint id in save.Includes)
                {
                    director.LoadEntry(id);
                    director.RememberInclude(id);
                }
                director._executedScripts.UnionWith(save.Executed);
                return director;
            }
            catch
            {
                director.Dispose();
                throw;
            }
        }

        private void RememberInclude(uint id)
        {
            if (!_includes.Contains(id)) _includes.Add(id);
        }

        private void OnMovieRequested(int id)
        {
            if (FastForward) Context.EndMovie();
        }

        public void Dispose()
        {
            if (_context is not { } context) return;
            _context = null;
            context.MovieRequested -= OnMovieRequested;
            BeginBattle = null;
            AwaitingBattle = false;
            _battle = null;
            _titleTimers?.Clear();
            _timerCallbacks.Clear();
            try
            {
                ReleaseCoroutine();
                _script.Dispose();
            }
            finally
            {
                context.ReleaseRuntime();
            }
        }

        private void ReleaseCoroutine()
        {
            // Lua-CSharp rejects Dispose on a suspended stack. Drop that
            // managed thread for GC without resuming it into more gameplay.
            _startingGame = false;
            var thread = _coroutine;
            _coroutine = null;
            _results.Clear();
            if (thread != null && thread.GetCallStackFrames().IsEmpty)
                thread.Dispose();
        }

        // Do not block UE's game thread or resume gameplay on a pool thread.
        private static T Complete<T>(ValueTask<T> operation)
        {
            if (!operation.IsCompleted)
                throw new InvalidOperationException("PAL5 requires synchronous Lua host calls");
            return operation.GetAwaiter().GetResult();
        }

        public Exception? Error { get; private set; }
        public Pal5ScriptContext Context => _context ?? throw new ObjectDisposedException(nameof(Pal5LuaDirector));
        public bool FastForward { get; set; }
        public ISet<uint> ExecutedScripts => _executedScripts;
        /// <summary>Scripts invoked by another script through CallScript/Include.</summary>
        public ISet<uint> NestedScripts => _nestedScripts;
        public bool Finished => !AwaitingBattle && (Context.Finished || _coroutine == null);
        /// <summary>
        /// True while the deferred map initialization script is the active
        /// coroutine. The frontend keeps the loading cover up for this one
        /// synchronous resume so map actors exist before the first frame.
        /// </summary>
        public bool MapScriptRunning => _mapScriptRunning;
        public int ResumeCount { get; private set; }
        public int YieldCount { get; private set; }

        public void Update(float deltaSeconds)
        {
            if (AwaitingBattle) return;
            Context.Update(deltaSeconds);
            if (_titleTimers != null && Error == null)
            {
                _titleTime += deltaSeconds;
                if (Finished && _titleTimers.TryPeek(out _, out double due) && due <= _titleTime)
                {
                    // The ambient wave script schedules itself every second.
                    // Reuse its function without reopening and compiling Lua.
                    StartScript(_titleTimers.Dequeue());
                }
            }
            if (Context.Finished || _coroutine == null) return;

            if (FastForward)
            {
                Context.SetSleep(0f);
                Context.CompleteCameraLerp();
                Context.CompleteCameraSe();
                Context.CloseDialog();
                Context.ResolveChoice(0);
            }
            else if (Context.IsSleeping)
            {
                return;
            }

            try
            {
                _results.Clear();
                int count = Complete(_coroutine.ResumeAsync(_results));
                ResumeCount++;
                if (count < 1 || !_results[0].Read<bool>())
                    throw new InvalidDataException(count > 1 ? _results[1].ToString() : "Lua resume failed");
                if (!_coroutine.CanResume)
                {
                    _mapScriptRunning = false;
                    ReleaseCoroutine();
                    // Some callers remove prop weapons after battle.Begin. Let them
                    // finish, then hold the handoff without keeping a Lua stack alive.
                    if (_battle != null && !FastForward && BeginBattle?.Invoke(_battle) == true)
                    {
                        Context.ResetFinished();
                        AwaitingBattle = true;
                        return;
                    }
                    ContinueAfterScript(_battle?.Victory ?? 0);
                    return;
                }

                YieldCount++;
                double seconds = count > 1 && _results[1].Type == LuaValueType.Number
                    ? _results[1].Read<double>() : 0.05;
                Context.SetSleep((float)Math.Clamp(seconds, 0.0, 3600.0));
            }
            catch (Exception e)
            {
                Error = e;
                _mapScriptRunning = false;
                Console.Error.WriteLine($"[PAL5] script VM stopped: {e}");
                ReleaseCoroutine();
                Context.MarkFinished();
            }
        }

        public void ResolveBattle(bool won)
        {
            if (!AwaitingBattle || _battle == null) throw new InvalidOperationException("No pending battle");
            if (!won && _battle.Defeat == 0) throw new InvalidOperationException("This battle requires a retry");
            AwaitingBattle = false;
            ContinueAfterScript(won ? _battle.Victory : _battle.Defeat);
        }

        public void EscapeBattle()
        {
            if (!AwaitingBattle || _battle is not { AllowsEscape: true })
                throw new InvalidOperationException("No escapable battle");
            AwaitingBattle = false;
            // Neither victory rewards nor a defeat branch apply to a retreat.
            ContinueAfterScript(0);
        }

        private void ContinueAfterScript(uint next)
        {
            _battle = null;
            if (next != 0)
            {
                if (StartScript(next)) return;
                Error = new InvalidDataException($"Missing battle end script {next}");
            }
            else if (_mapScriptPending)
            {
                _mapScriptPending = false;
                uint setup = Context.MapScript;
                if (setup != 0 && StartScript(setup))
                {
                    _mapScriptRunning = true;
                    return;
                }
            }
            Context.MarkFinished();
        }

        /// <summary>Runs the whole story with no real-time waits (CLI/debug).</summary>
        public void RunToCompletion(int maxResumes = 200000)
        {
            if (AwaitingBattle) throw new InvalidOperationException("Resolve the pending battle before fast-forwarding");
            FastForward = true;
            int guard = 0;
            while (!Finished && guard++ < maxResumes) Update(1f / 30f);
            if (Error != null) throw new InvalidOperationException("PAL5 script failed", Error);
            if (guard >= maxResumes && !Finished) throw new InvalidOperationException("PAL5 script did not terminate");
        }

        private LuaFunction LoadChunk(uint scriptId, out string name, bool nested = false)
        {
            Pal5ScriptEntry entry = Context.Data.Scripts.Find(scriptId)
                ?? throw new FileNotFoundException($"PAL5 script id {scriptId} is not in scriptlist.ini");
            byte[] source = Context.Data.Scripts.ReadSource(Context.Data.Vfs, scriptId);
            if (source.AsSpan().StartsWith("SDFA"u8))
                throw new InvalidDataException($"PAL5 script {entry.RelativePath} is SDFA-encrypted");

            name = entry.Name;
            LuaFunction chunk = _script.Load(Pal5Gbk.Decode(source), entry.RelativePath);
            _executedScripts.Add(scriptId);
            if (nested) _nestedScripts.Add(scriptId);
            if (TraceLoads) Console.Error.WriteLine($"[pal5] load script {scriptId} {entry.RelativePath}" +
                (nested ? " (nested)" : string.Empty));
            return chunk;
        }

        /// <summary>CLI/debug: print every script chunk loaded, including nested calls.</summary>
        public static bool TraceLoads { get; set; }

        private LuaValue LoadEntry(uint scriptId)
        {
            LuaFunction chunk = LoadChunk(scriptId, out string name);
            Complete(_script.CallAsync(chunk, []));
            return _script.Environment[name];
        }

        private uint _randomState = 0x9E3779B9u;
        private double NextRandomNumber(Arguments a)
        {
            int low = (int)a.Number(0);
            int high = a.Count >= 2 ? (int)a.Number(1) : low;
            if (high < low) (low, high) = (high, low);
            if (high == low) return low;
            uint state = _randomState;
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            _randomState = state;
            ulong span = (ulong)((long)high - low + 1);
            return low + (long)((ulong)state % span);
        }

        // PAL5 frequently omits optional numeric arguments. Preserve zero for
        // absent/nil/non-number values, including strings that look numeric.
        private delegate void ArgumentsHandler(Arguments arguments);
        private delegate double ArgumentsNumberHandler(Arguments arguments);

        private readonly ref struct Arguments(ReadOnlySpan<LuaValue> values)
        {
            private readonly ReadOnlySpan<LuaValue> _values = values;
            public int Count => _values.Length;
            public LuaValue Get(int index) => index < _values.Length ? _values[index] : LuaValue.Nil;
            public double Number(int index) => Get(index).Type == LuaValueType.Number ? Get(index).Read<double>() : 0;
            public string Text(int index) => Get(index).Type == LuaValueType.String ? Get(index).Read<string>() : string.Empty;
        }

        private void RegisterApi()
        {
            LuaTable Ns(string name)
            {
                if (_script.Environment[name].TryRead<LuaTable>(out var existing)) return existing;
                var table = new LuaTable { Metatable = new LuaTable() };
                table.Metatable["__index"] = new LuaFunction((ctx, _) =>
                {
                    string member = ctx.GetArgument(1).ToString();
                    return new(ctx.Return(new LuaFunction((call, _) =>
                    {
                        if (name != "battle")
                            Console.WriteLine($"[PAL5] unimplemented {name}.{member}({call.ArgumentCount} args)");
                        return new(call.Return(0));
                    })));
                });
                _script.Environment[name] = table;
                return table;
            }

            void Register(string ns, string name, ArgumentsHandler handler)
            {
                Ns(ns)[name] = new LuaFunction(name, (ctx, _) =>
                {
                    handler(new(ctx.Arguments));
                    return new(ctx.Return(LuaValue.Nil));
                });
            }

            static LuaFunction Number(ArgumentsNumberHandler handler) =>
                new((ctx, _) => new(ctx.Return(handler(new(ctx.Arguments)))));

            void RegisterNumber(string ns, string name, ArgumentsNumberHandler handler) =>
                Ns(ns)[name] = Number(handler);

            Register("battle", "Begin", a => _battle = Context.Data.Config.BattleTeam((int)a.Number(1)));
            if (_titleTimers != null)
            {
                // No completed save yet. Use the first of the authored dock
                // arrangements so CLI and UE can check the same composition.
                RegisterNumber("global", "GetGameCycle", _ => 1);
                RegisterNumber("battle", "GetRndNumber", a => a.Number(0));
                Register("global", "AddTimer", a =>
                    _titleTimers.Enqueue((uint)a.Number(1), _titleTime + Math.Max(0, a.Number(0))));
            }
            else RegisterNumber("battle", "GetRndNumber", NextRandomNumber);
            Register("global", "Print", a =>
            {
                if (_titleTimers == null) Context.Print(a.Get(0).ToString());
            });
            Register("global", "BeginScene", a => Context.BeginScene(a.Number(0)));
            Register("global", "EndScene", a => Context.EndScene(a.Number(0)));
            Register("global", "SetWideScreen", a => Context.SetWideScreen(a.Number(0)));
            Register("global", "SetMotionSpeed", a => Context.SetMotionSpeed(a.Number(0)));
            Register("global", "PlayMusic", a =>
                Context.PlayMusic(a.Number(0), a.Number(1), a.Count > 2 ? a.Number(2) : 0));
            RegisterNumber("global", "GetMusicID", _ => Context.GetMusicId());
            Register("global", "MusicFadeIn", a => Context.MusicFadeIn(a.Number(0),
                a.Count > 1 ? a.Number(1) : null, a.Count > 2 ? a.Number(2) : 100));
            Register("global", "MusicFadeOut", a => Context.MusicFadeOut(a.Number(0),
                a.Count > 1 ? a.Number(1) : null, a.Count > 2 ? a.Number(2) : 0));
            Register("global", "PlaySound", a => Context.PlaySound(a.Number(0), a.Number(1)));
            Register("global", "StopLastSound", _ => Context.StopLastSound());
            Register("global", "PlayCg", a => Context.PlayCg(a.Number(0)));
            // Scene effects reference Config/SETable.tb type-3 records.
            Register("global", "CreateSE", a =>
                Context.GlobalCreateSe(a.Number(0), a.Number(1), a.Number(2), a.Number(3)));
            Register("global", "CreateSERot", a =>
                Context.GlobalCreateSe(a.Number(0), a.Number(1), a.Number(2), a.Number(3), a.Number(4)));
            Register("global", "CreateCameraSE", a => Context.CameraSeCreate(a.Number(0), a.Number(1)));
            Register("global", "ClearCameraSE", _ => Context.CameraSeClear());
            Register("global", "ClearSE", a => Context.ClearSe(a.Count > 0 ? a.Number(0) : 0));
            Register("global", "PlaySoundLoop", a => Context.PlaySoundLoop(a.Number(0), a.Number(1)));
            Register("global", "SetSoundVolume", _ => { });
            // End-of-story "restart" is a launcher concern; keep the coroutine
            // terminating normally instead of reloading NewGame inside the VM.
            Register("global", "Restart", _ => { });

            Register("flag", "SetValue", a => Context.FlagSet(a.Number(0), a.Number(1)));
            RegisterNumber("flag", "GetValue", a => Context.FlagGet(a.Number(0)));

            Register("player", "Create", a => Context.PlayerCreate(a.Number(0), a.Number(1), a.Number(2)));
            Register("player", "SetPos", a => Context.PlayerSetPos(a.Number(0), a.Number(1)));
            Register("player", "MoveTo", a => Context.PlayerMoveTo(a.Number(0), a.Number(1)));
            // MoveBackTo optionally prefixes the destination with the leader id.
            Register("player", "MoveBackTo", a =>
            {
                int offset = a.Count >= 3 ? 1 : 0;
                Context.PlayerMoveTo(a.Number(offset), a.Number(offset + 1), backwards: true);
            });
            Register("player", "SetMoveMode", a => Context.PlayerSetMoveMode(a.Number(0)));
            Register("player", "SetAnim", a => Context.PlayerSetAnim(a.Number(0), a.Number(1)));
            Register("player", "SetXiuWei", _ => { });
            Register("player", "AddPointLight", _ => { });
            Register("player", "SetPointLightFlash", _ => { });
            Register("player", "SetMainPlayer", a => Context.PlayerSetMainPlayer(a.Number(0)));
            Register("player", "AddMoney", _ => { });
            Register("player", "ChangeLevel", _ => { });
            Ns("player")["GetPos"] = new LuaFunction((ctx, _) =>
            {
                (double x, double y, double z) = Context.PlayerGetPos(new Arguments(ctx.Arguments).Number(0));
                return new(ctx.Return(x, y, z));
            });
            Register("player", "SetVisible", a => Context.PlayerSetVisible(a.Number(0), a.Number(1)));
            Register("player", "Remove", a => Context.PlayerRemove(a.Number(0)));
            Register("player", "SetAt", a => Context.PlayerSetAt(a.Number(0), a.Number(1), a.Number(2)));
            Register("player", "SetAtPos", a => Context.PlayerSetAt(a.Number(0), a.Number(1), a.Number(2)));
            Register("player", "Stop", _ => Context.PlayerStop());
            Register("player", "Control", a => Context.PlayerControl(a.Number(0)));
            RegisterNumber("player", "IsPlayerInTeam", a => Context.PlayerIsInTeam(a.Number(0)));
            RegisterNumber("player", "GetItemCount", a => Context.PlayerGetItemCount(a.Number(0)));
            RegisterNumber("player", "GetMainPlayer", _ => Context.PlayerGetMainPlayer());
            RegisterNumber("player", "GetWeaponModelID", _ => Context.PlayerGetWeaponModelId());
            Register("player", "Add", a => Context.PlayerAdd(a.Number(0), a.Number(1), a.Number(2)));
            Register("player", "AddItem", a => Context.PlayerAddItem(a.Number(0), a.Number(1)));
            Register("player", "AddMagic", _ => { });
            Register("player", "AddEquip", _ => { });
            Register("player", "AddFormula", _ => { });
            Register("player", "ChangeMP", _ => { });
            Register("player", "ChangeHP", _ => { });

            Register("npc", "Create", a => Context.NpcCreate(a.Number(0), a.Number(1), a.Number(2), a.Number(3)));
            Register("npc", "CreateMonster", a => Context.CreateMonster((int)a.Number(0), (int)a.Number(1),
                new((float)a.Number(2), (float)a.Number(3))));
            Register("npc", "SetFightSpace", a => Context.SetFightSpace((int)a.Number(0),
                (float)a.Number(1), (float)a.Number(2), (float)a.Number(3)));
            Register("npc", "SetViewSpace", a => Context.SetViewSpace((int)a.Number(0),
                (float)a.Number(1), (float)a.Number(2)));
            Register("npc", "SetRefreshTime", a => Context.SetRefreshTime((int)a.Number(0), (float)a.Number(1)));
            Register("map", "ClearAllMonsters", _ => Context.ClearMonsters());
            Register("map", "DestroyMonster", a => Context.DestroyMonster((int)a.Number(0)));
            Register("npc", "SetPos", a => Context.NpcSetPos(a.Number(0), a.Number(1), a.Number(2)));
            Register("npc", "SetPos3D", a => Context.NpcSetPos3D(a.Number(0), a.Number(1), a.Number(2), a.Number(3)));
            Register("npc", "MoveTo", a => Context.NpcMoveTo(a.Number(0), a.Number(1), a.Number(2), false));
            Register("npc", "MoveBackTo", a => Context.NpcMoveTo(a.Number(0), a.Number(1), a.Number(2), false, backwards: true));
            Register("npc", "RunTo", a => Context.NpcMoveTo(a.Number(0), a.Number(1), a.Number(2), true));
            Register("npc", "FloatTo", a => Context.NpcFloatTo(a.Number(0), a.Number(1), a.Number(2), a.Number(3)));
            Register("npc", "CreateFloat", a =>
            {
                double handle = a.Number(1);
                Context.NpcCreateFloat(a.Number(0), handle, a.Number(2), a.Number(3), a.Number(4));
                // Title effect models carry their entire route in the ANM.
                // Leave that world-space track unrotated until Lua sets a facing.
                if (_titleTimers != null && Context.Npcs.TryGetValue((int)handle, out var npc) &&
                    Context.Data.FindAsset((uint)npc.ModelId)?.NormalizedPath.StartsWith("Effect/", StringComparison.OrdinalIgnoreCase) == true)
                    Context.NpcSetRot(handle, 0);
            });
            Register("npc", "DashTo", a => Context.NpcDashTo(a.Number(0), a.Number(1), a.Number(2)));
            Register("npc", "Stop", a => Context.NpcStop(a.Number(0)));
            Register("npc", "AddRefItem", a => Context.NpcAddRefItem(a.Number(0), a.Number(1), a.Number(2)));
            Register("npc", "RemoveRefItem", a => Context.NpcRemoveRefItem(a.Number(0), a.Number(1)));
            Register("npc", "SetVisible", a => Context.NpcSetVisible(a.Number(0), a.Number(1)));
            Register("npc", "Disable", a => Context.NpcDisable(a.Number(0)));
            Register("npc", "Enable", a => Context.NpcEnable(a.Number(0)));
            Register("npc", "Destroy", a => Context.NpcDestroy(a.Number(0)));
            RegisterNumber("npc", "IsCreated", a => Context.NpcIsCreated(a.Number(0)));
            Register("npc", "SetSpeed", a => Context.NpcSetSpeed(a.Number(0), a.Number(1)));
            Register("npc", "SetAnim", a => Context.NpcSetAnim(a.Number(0), a.Number(1)));
            Register("npc", "AddAnimChain", a => Context.NpcAddAnimChain(a.Number(0), a.Number(1), a.Number(2)));
            Register("npc", "SetAt", a => Context.NpcSetAt(a.Number(0), a.Number(1), a.Number(2)));
            Register("npc", "SetAtPos", a => Context.NpcSetAtPos(a.Number(0), a.Number(1), a.Number(2)));
            Register("npc", "TurnTo", a => Context.NpcTurnTo(a.Number(0), a.Number(1), a.Number(2)));
            Register("npc", "TurnToNpc", a => Context.NpcTurnToNpc(a.Number(0), a.Number(1)));
            Register("npc", "TurnToPlayer", a => Context.NpcTurnToPlayer(a.Number(0)));
            Register("npc", "SetAnimSpeed", a => Context.NpcSetAnimSpeed(a.Number(0), a.Number(1)));
            Register("npc", "SetRot", a => Context.NpcSetRot(a.Number(0), a.Number(1)));
            Register("npc", "SetAppear", a => Context.NpcSetAppear(a.Number(0), a.Number(1)));
            Register("npc", "SetCollisionType", a => Context.NpcSetCollisionType(a.Number(0), a.Number(1)));
            Register("npc", "StopSE", a => Context.NpcStopSe(a.Number(0), a.Count > 1 ? a.Number(1) : 0));
            Register("npc", "SetSEVisible", a => Context.NpcSetSeVisible(a.Number(0), a.Number(1)));
            Register("npc", "CreateScaledSE", a => Context.NpcCreateScaledSe(a.Number(0), a.Number(1), a.Number(2)));
            // An attached effect never owns the NPC. m002_3 uses effects 178 and 4
            // on both speakers. Disappearance is signalled separately by SetAppear.
            Register("npc", "CreateSE", a => Context.NpcCreateSe(a.Number(0), a.Number(1)));
            Ns("npc")["GetAt"] = new LuaFunction((ctx, _) =>
            {
                (double x, double z) = Context.NpcGetAt(new Arguments(ctx.Arguments).Number(0));
                return new(ctx.Return(x, z));
            });
            RegisterNumber("npc", "GetCurrentID", _ => Context.NpcGetCurrentId());
            Register("npc", "TurnToPos", a => Context.NpcTurnToPos(a.Number(0), a.Number(1), a.Number(2)));
            Register("npc", "AddPatrolPoint", a => Context.NpcAddPatrolPoint(
                a.Number(0), a.Number(1), a.Number(2), a.Number(3)));
            Register("npc", "SetPatrolType", a => Context.NpcSetPatrolType(a.Number(0), a.Number(1)));
            Register("npc", "StopPatrol", a => Context.NpcStopPatrol(a.Number(0)));
            Register("npc", "ContinuePatrol", a => Context.NpcContinuePatrol(a.Number(0)));
            Register("npc", "CreateObject", _ => { });
            Register("npc", "CreateChest", _ => { });

            Register("camera", "ChangeCameraStatic", a => Context.CameraChangeStatic(
                a.Number(0), a.Number(1), a.Number(2), a.Number(3), a.Number(4), a.Number(5)));
            Register("camera", "ChangeCameraStaticEye", a => Context.CameraChangeStaticEye(
                a.Number(0), a.Number(1), a.Number(2)));
            Register("camera", "ResetLerp", a => Context.CameraResetLerp(a.Number(0)));
            Register("camera", "ChangeCameraPath", a => Context.CameraChangePath(a.Text(0), a.Text(1)));
            Register("camera", "ChangeCameraBindNpc", a => Context.CameraChangeBindNpc(a.Number(0), a.Number(1), a.Number(2), a.Number(3)));
            Register("camera", "SetBindNpcOffset", a => Context.CameraSetBindNpcOffset(a.Number(0), a.Number(1), a.Number(2)));
            Register("camera", "ChangeCameraFixDegree", a => Context.CameraChangeFixDegree(a.Number(0), a.Number(1), a.Number(2)));
            Register("camera", "ChangeCameraStaticToNpc", a => Context.CameraChangeStaticToNpc(
                a.Number(0), a.Number(1), a.Number(2), a.Number(3)));
            Register("camera", "Save", _ => Context.CameraSave());
            Register("camera", "Resume", _ => Context.CameraResume());
            Register("camera", "Shake", a => Context.CameraShake(a.Number(0), a.Number(1)));

            Register("effect", "FadeIn", a => Context.EffectFadeIn(a.Number(0), a.Number(1)));
            Register("effect", "FadeOut", a => Context.EffectFadeOut(a.Number(0), a.Number(1)));
            Register("effect", "FadeInWhite", a => Context.EffectFadeInWhite(a.Number(0), a.Number(1)));
            Register("effect", "FadeOutWhite", a => Context.EffectFadeOutWhite(a.Number(0), a.Number(1)));
            Register("effect", "SetFilterTexture", a => Context.EffectSetFilterTexture(a.Number(0), a.Number(1)));
            Register("effect", "MotionBlur", _ => { });
            Register("effect", "Clear", _ => { });
            Register("effect", "Heat", _ => { });
            Register("effect", "BlackWhite", _ => { });
            Register("effect", "Sepia", _ => { });

            Register("ui", "Dialog", a => Context.UiDialog(
                a.Number(0), a.Number(1), a.Number(2), a.Number(3), a.Number(4), a.Number(5)));
            Register("ui", "Message", a =>
            {
                if (a.Get(0).Type == LuaValueType.Number) Context.UiMessageById(a.Number(0));
                else Context.UiMessage(a.Text(0));
            });
            Register("ui", "SetDialogFontSize", a => Context.UiSetDialogFontSize(a.Number(0)));
            Register("ui", "CloseStartMenu", _ => Context.UiCloseStartMenu());
            Register("ui", "AddQuest", a => Context.UiAddQuest(a.Number(0)));
            Register("ui", "MirrorPic", _ => { });
            Register("ui", "Dialog_t", a => Context.UiDialog(
                a.Number(0), a.Number(1), a.Number(2), a.Number(3), a.Number(4), a.Number(5), a.Number(6)));
            Register("ui", "Popo", a => Context.UiPopo(a.Number(0), a.Number(1), a.Number(2), a.Number(3)));
            Register("ui", "Popo_Auto", a => Context.UiPopo(a.Number(0), a.Number(1), a.Number(2), a.Number(3)));
            Register("ui", "DialogChoose", a =>
            {
                var numbers = new double[a.Count];
                for (int i = 0; i < numbers.Length; i++) numbers[i] = a.Number(i);
                Context.UiDialogChoose(numbers);
            });
            Register("ui", "PopoChoose", a =>
            {
                var numbers = new double[a.Count];
                for (int i = 0; i < numbers.Length; i++)
                {
                    LuaValue value = a.Get(i);
                    if (value.Type == LuaValueType.Number) numbers[i] = value.Read<double>();
                    else if (value.Type == LuaValueType.String &&
                             double.TryParse(value.Read<string>(), out double parsed)) numbers[i] = parsed;
                }
                Context.UiPopoChoose(numbers);
            });
            Register("ui", "ShowHelpDlg", _ => { });
            Register("ui", "ShowSmallRender", _ => { });
            Register("ui", "SetSmallRenderPos", _ => { });
            Register("ui", "CloseSmallRender", _ => { });
            Register("ui", "ShowTimerDlg", _ => { });
            Register("ui", "CloseFan", _ => { });
            Register("ui", "FinishQuest", a => Context.UiFinishQuest(a.Number(0)));

            Register("map", "ChangeNoScript", a => Context.MapChangeNoScript(a.Number(0), a.Number(1)));
            Register("map", "Change", a => Context.MapChange(a.Number(0), a.Number(1)));
            RegisterNumber("map", "GetCurrentMapID", _ => Context.MapGetCurrentMapId());
            Register("map", "AddEvent", a =>
            {
                int count = Math.Clamp((int)a.Number(4), 0, Math.Max(0, a.Count - 5));
                double[]? args = count == 0 ? null : new double[count];
                for (int i = 0; i < count; i++) args![i] = a.Number(i + 5);
                Context.MapAddEvent(a.Number(0), a.Number(1), a.Number(2), a.Number(3), args);
            });
            Register("map", "CreateNameSE", a => Context.MapCreateNameSe(a.Number(0)));
            Register("map", "Weather", a => Context.MapWeather(
                a.Number(0), a.Number(1), a.Number(2)));
            Register("map", "SetAmbColor", _ => { });
            Register("map", "SetDirColor", _ => { });
            Register("map", "EnablePreLight", _ => { });
            Register("map", "ChangeFog", _ => { });
            Register("map", "SetGrassColor", _ => { });

            LuaTable env = _script.Environment;
            env["__pal5_include"] = new LuaFunction((ctx, _) =>
            {
                RememberInclude((uint)ctx.GetArgument<double>(0));
                return new(ctx.Return());
            });
            env["__pal5_request_map_script"] = Number(_ =>
            {
                // PAL5's NewGame needs map actors before m001_1 advances the flag.
                // Later transitions can chain ChangeNoScript before handoff.
                // The prequel also destroys temporary actors before map setup.
                if (_startingGame && Context.Data.Profile == Pal5Profile.Original)
                    return Context.MapScript;
                _mapScriptPending = true;
                return 0;
            });
            env["__pal5_camera_se_active"] = Number(a =>
                Context.CameraSeActive(a.Count > 0 ? a.Number(0) : 0) ? 1 : 0);
            env["__pal5_load"] = new LuaFunction((ctx, _) =>
            {
                uint id = (uint)ctx.GetArgument<double>(0);
                try
                {
                    LuaFunction chunk = LoadChunk(id, out string name, nested: true);
                    return new(ctx.Return(chunk, name));
                }
                catch (Exception error) when (error is IOException or InvalidDataException)
                {
                    // Optional Includes can be listed but absent on disk.
                    Console.Error.WriteLine($"[PAL5] load script {id} failed: {error.Message}");
                    return new(ctx.Return(LuaValue.Nil));
                }
            });
            env["__pal5_done"] = new LuaFunction((ctx, _) =>
            {
                Context.MarkFinished();
                return new(ctx.Return());
            });
            env["__pal5_dialog_open"] = Number(_ => Context.IsDialogOpen ? 1 : 0);
            env["__pal5_timed_dialog"] = Number(_ => Context.Dialog is { Duration: > 0 } ? 1 : 0);
            env["__pal5_choice_open"] = Number(_ => Context.IsChoiceOpen ? 1 : 0);
            env["__pal5_movie_playing"] = Number(_ => Context.MoviePlaying ? 1 : 0);
            env["__pal5_npc_at"] = Number(a =>
                Context.NpcAt(a.Number(0), a.Number(1), a.Number(2) == 0 ? null : a.Number(2), a.Number(3)) ? 1 : 0);
            env["__pal5_npc_anim_done"] = Number(a => Context.NpcAnimationDone(a.Number(0), a.Number(1)) ? 1 : 0);
            env["__pal5_npc_moving"] = Number(a =>
                Context.Npcs.TryGetValue((int)a.Number(0), out var actor) && actor.IsMoving && actor.MoveSpeed > 0 ? 1 : 0);
            env["__pal5_npc_turn_done"] = Number(a => Context.NpcTurnDone(a.Number(0)) ? 1 : 0);
            env["__pal5_camera_lerp"] = Number(_ => Context.CameraLerpRemaining);
            env["__pal5_npc_gone"] = Number(a => Context.NpcGone(a.Number(0)) ? 1 : 0);
            env["__pal5_player_at"] = Number(a => Context.PlayerAt(a.Number(0), a.Number(1)) ? 1 : 0);
        }

        // Maps overlap triggers from different chapters. Let Lua evaluate its
        // guard immediately. A silent return must not steal an ongoing drag or
        // make debug playback think a future chapter has already played.
        public uint? MovePlayer(System.Numerics.Vector2 input, float dt)
        {
            if (Context.MovePlayer(input, dt) is not { } gate) return null;
            int progress = Context.StoryProgress;
            bool visited = _executedScripts.Contains(gate.Script);
            if (!StartScript(gate.Script, gate.Arguments)) return null;
            Context.PlayerStop();
            Update(0);
            if (Finished && Context.CanExplore && Error == null && Context.StoryProgress == progress)
            {
                if (!visited) _executedScripts.Remove(gate.Script);
                return null;
            }
            return gate.Script;
        }

        public bool StartScript(uint scriptId, double[]? arguments = null)
        {
            if (AwaitingBattle) return false;
            try
            {
                if (!_timerCallbacks.TryGetValue(scriptId, out var function))
                {
                    if (!LoadEntry(scriptId).TryRead<LuaFunction>(out function)) return false;
                    if (_titleTimers != null) _timerCallbacks[scriptId] = function;
                }
                if (arguments is { Length: > 0 })
                {
                    var args = new LuaTable();
                    for (int i = 0; i < arguments.Length; ++i) args[i + 1] = arguments[i];
                    _script.Environment["__pal5_event_entry"] = function;
                    _script.Environment["__pal5_event_args"] = args;
                    function = _script.Environment["__pal5_event"].Read<LuaFunction>();
                }
                var next = _script.CreateCoroutine(function);
                ReleaseCoroutine();
                _mapScriptRunning = false;
                _battle = null;
                _startingGame = scriptId == NewGameScriptId;
                _coroutine = next;
                Error = null;
                _nestedScripts.Remove(scriptId);
                Context.ResetFinished();
                return true;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"[PAL5] start script {scriptId} failed: {e.Message}");
                return false;
            }
        }

    }
}
