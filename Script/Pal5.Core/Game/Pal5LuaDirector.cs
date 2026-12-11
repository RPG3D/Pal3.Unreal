namespace Pal5.Core.Game
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using MoonSharp.Interpreter;
    using Pal5.Core.Formats;

    /// <summary>
    /// PAL5's Lua 5.0 script driver on MoonSharp (Lua 5.2). The shipped
    /// scripts use no Lua 5.0-only features (no <c>arg</c>, <c>setfenv</c>,
    /// <c>table.getn</c>, <c>string.gfind</c> or <c>math.mod</c>), so the
    /// modern runtime is source-compatible. Yielding is kept inside Lua
    /// functions (the harness), avoiding yields across a C# callback.
    /// </summary>
    public sealed class Pal5LuaDirector
    {
        private const uint NewGameScriptId = 1;

        private readonly HashSet<uint> _executedScripts = new();

        private const string Harness = """
            function global.Include(id)
              __pal5_load(id)
            end

            function global.CallScript(id)
              local f = __pal5_load(id)
              if f then return f() end
            end

            function global.Wait(sec)
              coroutine.yield(sec or 0.05)
            end

            function global.WaitForCameraLerp()
              while __pal5_camera_lerp() > 0.001 do coroutine.yield(0.05) end
            end

            local raw_pal5_dialog = ui.Dialog
            function ui.Dialog(a, b, c, d, e, f)
              raw_pal5_dialog(a, b, c, d, e, f)
              while __pal5_dialog_open() == 1 do coroutine.yield(0.05) end
            end

            local raw_pal5_choose = ui.DialogChoose
            function ui.DialogChoose(...)
              raw_pal5_choose(...)
              while __pal5_choice_open() == 1 do coroutine.yield(0.05) end
            end

            function global.WaitForNpcPos(handle, x, z)
              while __pal5_npc_at(handle, x, 0, z) == 0 do coroutine.yield(0.05) end
            end

            function global.WaitForNpcPos3D(handle, x, y, z)
              while __pal5_npc_at(handle, x, y, z) == 0 do coroutine.yield(0.05) end
            end

            function global.WaitForNpcAnim(handle, animation)
              while __pal5_npc_anim_done(handle) == 0 do coroutine.yield(0.05) end
            end

            function global.WaitForNpcTurn(handle)
              while __pal5_npc_turn_done(handle) == 0 do coroutine.yield(0.05) end
            end

            function global.WaitForPlayerPos(x, z)
              while __pal5_player_at(x, z) == 0 do coroutine.yield(0.05) end
            end

            function global.WaitForNpcDisappear(handle)
              while __pal5_npc_gone(handle) == 0 do coroutine.yield(0.05) end
            end

            function global.WaitForCgEnd()
              while __pal5_movie_playing() == 1 do coroutine.yield(0.05) end
            end

            function __pal5_main()
              NewGame()
              __pal5_done()
            end
            """;

        private readonly Script _script;
        private readonly Dictionary<string, Table> _namespaces = new();
        private readonly DynValue _entry;
        private DynValue? _coroutine;

        public Pal5LuaDirector(Pal5ScriptContext context, bool fastForward = false)
        {
            Context = context;
            FastForward = fastForward;
            // Preset_Complete initializes MoonSharp's IO module, which calls
            // Console.OpenStandardInput and throws PlatformNotSupportedException
            // on Android. PAL5 scripts use no io/os/debug APIs; the soft sandbox
            // keeps basic/table/string/math/coroutine and avoids the crash.
            _script = new Script(CoreModules.Preset_SoftSandbox);
            RegisterApi();
            InstallHarness();
            LoadEntry(NewGameScriptId);
            _entry = _script.Globals.Get("__pal5_main");
            if (_entry.Type != DataType.Function) throw new InvalidDataException("PAL5 harness did not define __pal5_main");
            _coroutine = _script.CreateCoroutine(_entry);
            Context.MovieRequested += id =>
            {
                if (FastForward) Context.EndMovie();
            };
        }

        public Pal5ScriptContext Context { get; }
        public bool FastForward { get; set; }
        public IReadOnlySet<uint> ExecutedScripts => _executedScripts;
        public bool Finished => Context.Finished || _coroutine == null || _coroutine.Coroutine.State == CoroutineState.Dead;
        public int ResumeCount { get; private set; }
        public int YieldCount { get; private set; }

        public void Update(float deltaSeconds)
        {
            Context.Update(deltaSeconds);
            if (Context.Finished || _coroutine == null) return;

            if (FastForward)
            {
                Context.SetSleep(0f);
                Context.CompleteCameraLerp();
                Context.CloseDialog();
                Context.ResolveChoice(0);
            }
            else if (Context.IsSleeping)
            {
                return;
            }

            try
            {
                DynValue result = _coroutine.Coroutine.Resume();
                ResumeCount++;
                if (_coroutine.Coroutine.State == CoroutineState.Dead)
                {
                    Context.MarkFinished();
                    _coroutine = null;
                    return;
                }

                YieldCount++;
                double seconds = result.Type == DataType.Number ? result.Number : 0.05;
                Context.SetSleep((float)Math.Clamp(seconds, 0.0, 3600.0));
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"[PAL5] script VM stopped: {e.Message}");
                Context.MarkFinished();
                _coroutine = null;
            }
        }

        /// <summary>Runs the whole story with no real-time waits (CLI/debug).</summary>
        public void RunToCompletion(int maxResumes = 200000)
        {
            FastForward = true;
            int guard = 0;
            while (!Finished && guard++ < maxResumes) Update(1f / 30f);
            if (guard >= maxResumes) throw new InvalidOperationException("PAL5 script did not terminate");
        }

        private void LoadEntry(uint scriptId)
        {
            Pal5ScriptEntry entry = Context.Data.Scripts.Find(scriptId)
                ?? throw new FileNotFoundException($"PAL5 script id {scriptId} is not in scriptlist.ini");
            _executedScripts.Add(scriptId);
            byte[] source = Context.Data.Scripts.ReadSource(Context.Data.Vfs, scriptId);
            if (source.Length >= 4 && source[0] == 'S' && source[1] == 'D' && source[2] == 'F' && source[3] == 'A')
            {
                throw new InvalidDataException($"PAL5 script {entry.RelativePath} is SDFA-encrypted; that file is not needed for the opening");
            }

            string text = Pal5Gbk.Decode(source);
            DynValue chunk = _script.LoadString(text, null, entry.RelativePath);
            _script.Call(chunk);
        }

        private void InstallHarness()
        {
            _script.DoString(Harness, null, "pal5_harness");
        }

        private void RegisterApi()
        {
            Table Ns(string name)
            {
                if (_namespaces.TryGetValue(name, out Table? existing)) return existing;
                var table = new Table(_script);
                var meta = new Table(_script);
                meta["__index"] = DynValue.NewCallback((_, args) =>
                {
                    string member = args[1].String ?? string.Empty;
                    return DynValue.NewCallback((_, callArgs) =>
                    {
                        Console.WriteLine($"[PAL5] unimplemented {name}.{member}({callArgs.Count} args)");
                        return DynValue.NewNumber(0);
                    });
                });
                table.MetaTable = meta;
                _namespaces[name] = table;
                _script.Globals[name] = table;
                return table;
            }

            void Register(string ns, string name, Action<CallbackArguments> handler)
            {
                Ns(ns)[name] = DynValue.NewCallback((_, args) =>
                {
                    handler(args);
                    return DynValue.Nil;
                });
            }

            void RegisterNumber(string ns, string name, Func<CallbackArguments, double> handler)
            {
                Ns(ns)[name] = DynValue.NewCallback((_, args) => DynValue.NewNumber(handler(args)));
            }

            void RegisterTuple(string ns, string name, Func<CallbackArguments, DynValue[]> handler)
            {
                Ns(ns)[name] = DynValue.NewCallback((_, args) => DynValue.NewTuple(handler(args)));
            }

            Table global = Ns("global");
            Table flag = Ns("flag");
            Table player = Ns("player");
            Table npc = Ns("npc");
            Table camera = Ns("camera");
            Table effect = Ns("effect");
            Table ui = Ns("ui");
            Table map = Ns("map");
            // Battles are out of scope for the story-only port: every battle.*
            // call must return immediately without spamming the unimplemented
            // log for each of the ~2500 call sites.
            Table battle = Ns("battle");
            var battleMeta = new Table(_script);
            battleMeta["__index"] = DynValue.NewCallback((_, _) =>
                DynValue.NewCallback((_, _) => DynValue.NewNumber(0)));
            battle.MetaTable = battleMeta;

            global["Print"] = DynValue.NewCallback((_, a) => { Context.Print(a[0].ToPrintString()); return DynValue.Nil; });
            Register("global", "BeginScene", a => Context.BeginScene(a[0].Number));
            Register("global", "EndScene", a => Context.EndScene(a[0].Number));
            Register("global", "SetWideScreen", a => Context.SetWideScreen(a[0].Number));
            Register("global", "SetMotionSpeed", a => Context.SetMotionSpeed(a[0].Number));
            Register("global", "PlayMusic", a => Context.PlayMusic(a[0].Number, a[1].Number));
            RegisterNumber("global", "GetMusicID", _ => Context.GetMusicId());
            Register("global", "MusicFadeIn", a => Context.MusicFadeIn(a[0].Number));
            Register("global", "MusicFadeOut", a => Context.MusicFadeOut(a[0].Number));
            Register("global", "PlaySound", a => Context.PlaySound(a[0].Number, a[1].Number));
            Register("global", "StopLastSound", _ => Context.StopLastSound());
            Register("global", "PlayCg", a => Context.PlayCg(a[0].Number));
            // Scene entity/effect emitters; the ids are neither role models nor
            // sound.lst entries, so keep them inert until the SE table is RE'd.
            Register("global", "CreateSE", _ => { });
            Register("global", "CreateSERot", _ => { });
            Register("global", "ClearSE", _ => { });
            Register("global", "PlaySoundLoop", a => Context.PlaySoundLoop(a[0].Number, a[1].Number));
            Register("global", "SetSoundVolume", _ => { });
            // End-of-story "restart" is a launcher concern; keep the coroutine
            // terminating normally instead of reloading NewGame inside the VM.
            Register("global", "Restart", _ => { });

            Register("flag", "SetValue", a => Context.FlagSet(a[0].Number, a[1].Number));
            RegisterNumber("flag", "GetValue", a => Context.FlagGet(a[0].Number));

            Register("player", "Create", a => Context.PlayerCreate(a[0].Number, a[1].Number, a[2].Number));
            Register("player", "SetPos", a => Context.PlayerSetPos(a[0].Number, a[1].Number));
            Register("player", "MoveTo", a => Context.PlayerMoveTo(a[0].Number, a[1].Number));
            Register("player", "MoveBackTo", a => Context.PlayerMoveTo(a[0].Number, a[1].Number));
            Register("player", "SetMoveMode", _ => { });
            Register("player", "SetAnim", _ => { });
            Register("player", "SetXiuWei", _ => { });
            Register("player", "AddPointLight", _ => { });
            Register("player", "SetPointLightFlash", _ => { });
            Register("player", "SetMainPlayer", _ => { });
            Register("player", "AddMoney", _ => { });
            Register("player", "ChangeLevel", _ => { });
            RegisterTuple("player", "GetPos", a =>
            {
                (double x, double y, double z) = Context.PlayerGetPos(a[0].Number);
                return [DynValue.NewNumber(x), DynValue.NewNumber(y), DynValue.NewNumber(z)];
            });
            Register("player", "SetVisible", a => Context.PlayerSetVisible(a[0].Number, a[1].Number));
            Register("player", "Remove", a => Context.PlayerRemove(a[0].Number));
            Register("player", "SetAt", a => Context.PlayerSetAt(a[0].Number, a[1].Number, a[2].Number));
            Register("player", "SetAtPos", a => Context.PlayerSetAt(a[0].Number, a[1].Number, a[2].Number));
            Register("player", "Stop", _ => Context.PlayerStop());
            Register("player", "Control", a => Context.PlayerControl(a[0].Number));
            RegisterNumber("player", "IsPlayerInTeam", a => Context.PlayerIsInTeam(a[0].Number));
            RegisterNumber("player", "GetItemCount", a => Context.PlayerGetItemCount(a[0].Number));
            RegisterNumber("player", "GetMainPlayer", _ => Context.PlayerGetMainPlayer());
            RegisterNumber("player", "GetWeaponModelID", _ => Context.PlayerGetWeaponModelId());
            Register("player", "Add", a => Context.PlayerAdd(a[0].Number, a[1].Number, a[2].Number));
            Register("player", "AddItem", _ => { });
            Register("player", "AddMagic", _ => { });
            Register("player", "AddEquip", _ => { });
            Register("player", "AddFormula", _ => { });
            Register("player", "ChangeMP", _ => { });
            Register("player", "ChangeHP", _ => { });

            Register("npc", "Create", a => Context.NpcCreate(a[0].Number, a[1].Number, a[2].Number, a[3].Number));
            Register("npc", "SetPos", a => Context.NpcSetPos(a[0].Number, a[1].Number, a[2].Number));
            Register("npc", "SetPos3D", a => Context.NpcSetPos3D(a[0].Number, a[1].Number, a[2].Number, a[3].Number));
            Register("npc", "MoveTo", a => Context.NpcMoveTo(a[0].Number, a[1].Number, a[2].Number, false));
            Register("npc", "MoveBackTo", a => Context.NpcMoveTo(a[0].Number, a[1].Number, a[2].Number, false));
            Register("npc", "RunTo", a => Context.NpcMoveTo(a[0].Number, a[1].Number, a[2].Number, true));
            Register("npc", "FloatTo", a => Context.NpcFloatTo(a[0].Number, a[1].Number, a[2].Number, a[3].Number));
            Register("npc", "CreateFloat", a => Context.NpcCreateFloat(a[0].Number, a[1].Number, a[2].Number, a[3].Number, a[4].Number));
            Register("npc", "DashTo", a => Context.NpcDashTo(a[0].Number, a[1].Number, a[2].Number));
            Register("npc", "Stop", a => Context.NpcStop(a[0].Number));
            Register("npc", "AddRefItem", a => Context.NpcAddRefItem(a[0].Number, a[1].Number, a[2].Number));
            Register("npc", "RemoveRefItem", a => Context.NpcRemoveRefItem(a[0].Number, a[1].Number));
            Register("npc", "SetVisible", a => Context.NpcSetVisible(a[0].Number, a[1].Number));
            Register("npc", "Disable", _ => { });
            Register("npc", "Enable", _ => { });
            Register("npc", "Destroy", a => Context.NpcDestroy(a[0].Number));
            RegisterNumber("npc", "IsCreated", a => Context.NpcIsCreated(a[0].Number));
            Register("npc", "SetSpeed", a => Context.NpcSetSpeed(a[0].Number, a[1].Number));
            Register("npc", "SetAnim", a => Context.NpcSetAnim(a[0].Number, a[1].Number));
            Register("npc", "AddAnimChain", a => Context.NpcAddAnimChain(a[0].Number, a[1].Number, a[2].Number));
            Register("npc", "SetAt", a => Context.NpcSetAt(a[0].Number, a[1].Number, a[2].Number));
            Register("npc", "SetAtPos", a => Context.NpcSetAtPos(a[0].Number, a[1].Number, a[2].Number));
            Register("npc", "TurnTo", a => Context.NpcTurnTo(a[0].Number, a[1].Number, a[2].Number));
            Register("npc", "TurnToNpc", a => Context.NpcTurnToNpc(a[0].Number, a[1].Number));
            Register("npc", "TurnToPlayer", a => Context.NpcTurnToPlayer(a[0].Number));
            Register("npc", "SetAnimSpeed", a => Context.NpcSetAnimSpeed(a[0].Number, a[1].Number));
            Register("npc", "SetRot", a => Context.NpcSetRot(a[0].Number, a[1].Number));
            Register("npc", "SetAppear", a => Context.NpcSetAppear(a[0].Number, a[1].Number));
            Register("npc", "SetCollisionType", _ => { });
            Register("npc", "StopSE", _ => { });
            Register("npc", "SetSEVisible", _ => { });
            Register("npc", "CreateScaledSE", _ => { });
            Register("npc", "CreateSE", a => Context.NpcCreateSE(a[0].Number, a[1].Number));
            RegisterTuple("npc", "GetAt", a =>
            {
                (double x, double z) = Context.NpcGetAt(a[0].Number);
                return [DynValue.NewNumber(x), DynValue.NewNumber(z)];
            });
            RegisterNumber("npc", "GetCurrentID", a => Context.NpcGetCurrentId(a[0].Number));
            Register("npc", "TurnToPos", a => Context.NpcTurnToPos(a[0].Number, a[1].Number, a[2].Number));
            Register("npc", "AddPatrolPoint", _ => { });
            Register("npc", "SetPatrolType", _ => { });
            Register("npc", "CreateSE", a => Context.NpcCreateSE(a[0].Number, a[1].Number));
            Register("npc", "CreateObject", _ => { });
            Register("npc", "CreateChest", _ => { });

            Register("camera", "ChangeCameraStatic", a => Context.CameraChangeStatic(
                a[0].Number, a[1].Number, a[2].Number, a[3].Number, a[4].Number, a[5].Number));
            Register("camera", "ChangeCameraStaticEye", a => Context.CameraChangeStaticEye(
                a[0].Number, a[1].Number, a[2].Number));
            Register("camera", "ResetLerp", a => Context.CameraResetLerp(a[0].Number));
            Register("camera", "ChangeCameraPath", a => Context.CameraChangePath(a[0].String ?? string.Empty, a[1].String ?? string.Empty));
            Register("camera", "ChangeCameraBindNpc", a => Context.CameraChangeBindNpc(a[0].Number, a[1].Number, a[2].Number, a[3].Number));
            Register("camera", "SetBindNpcOffset", a => Context.CameraSetBindNpcOffset(a[0].Number, a[1].Number, a[2].Number));
            Register("camera", "ChangeCameraFixDegree", a => Context.CameraChangeFixDegree(a[0].Number, a[1].Number, a[2].Number));
            Register("camera", "ChangeCameraStaticToNpc", a => Context.CameraChangeStaticToNpc(
                a[0].Number, a[1].Number, a[2].Number, a[3].Number));
            Register("camera", "Save", _ => Context.CameraSave());
            Register("camera", "Resume", _ => Context.CameraResume());
            Register("camera", "Shake", a => Context.CameraShake(a[0].Number, a[1].Number));

            Register("effect", "FadeIn", a => Context.EffectFadeIn(a[0].Number, a[1].Number));
            Register("effect", "FadeOut", a => Context.EffectFadeOut(a[0].Number, a[1].Number));
            Register("effect", "FadeInWhite", a => Context.EffectFadeInWhite(a[0].Number, a[1].Number));
            Register("effect", "FadeOutWhite", a => Context.EffectFadeOutWhite(a[0].Number, a[1].Number));
            Register("effect", "SetFilterTexture", a => Context.EffectSetFilterTexture(a[0].Number, a[1].Number));
            Register("effect", "MotionBlur", _ => { });
            Register("effect", "Clear", _ => { });
            Register("effect", "Heat", _ => { });
            Register("effect", "BlackWhite", _ => { });
            Register("effect", "Sepia", _ => { });

            Register("ui", "Dialog", a => Context.UiDialog(
                a[0].Number, a[1].Number, a[2].Number, a[3].Number, a[4].Number, a[5].Number));
            Register("ui", "Message", a =>
            {
                if (a[0].Type == DataType.Number) Context.UiMessageById(a[0].Number);
                else Context.UiMessage(a[0].String ?? string.Empty);
            });
            Register("ui", "SetDialogFontSize", a => Context.UiSetDialogFontSize(a[0].Number));
            Register("ui", "CloseStartMenu", _ => Context.UiCloseStartMenu());
            Register("ui", "AddQuest", a => Context.UiAddQuest(a[0].Number));
            Register("ui", "MirrorPic", _ => { });
            Register("ui", "Dialog_t", a => Context.UiDialogT(
                a[0].Number, a[1].Number, a[2].Number, a[3].Number, a[4].Number, a[5].Number, a[6].Number));
            Register("ui", "Popo", a => Context.UiPopo(a[0].Number, a[1].Number, a[2].Number, a[3].Number));
            Register("ui", "Popo_Auto", a => Context.UiPopo(a[0].Number, a[1].Number, a[2].Number, a[3].Number));
            Register("ui", "DialogChoose", a =>
            {
                DynValue[] values = a.GetArray();
                var numbers = new double[values.Length];
                for (int i = 0; i < values.Length; i++)
                    numbers[i] = values[i].Type == DataType.Number ? values[i].Number : 0;
                Context.UiDialogChoose(numbers);
            });
            Register("ui", "ShowHelpDlg", _ => { });
            Register("ui", "ShowSmallRender", _ => { });
            Register("ui", "SetSmallRenderPos", _ => { });
            Register("ui", "CloseSmallRender", _ => { });
            Register("ui", "ShowTimerDlg", _ => { });
            Register("ui", "CloseFan", _ => { });
            Register("ui", "FinishQuest", a => Context.UiFinishQuest(a[0].Number));

            Register("map", "ChangeNoScript", a => Context.MapChangeNoScript(a[0].Number, a[1].Number));
            Register("map", "Change", a => Context.MapChange(a[0].Number, a[1].Number));
            RegisterNumber("map", "GetCurrentMapID", _ => Context.MapGetCurrentMapId());
            Register("map", "AddEvent", a => Context.MapAddEvent(a[0].Number));
            Register("map", "CreateNameSE", a => Context.MapCreateNameSe(a[0].Number));
            Register("map", "Weather", a => Context.MapWeather(
                a[0].Number, a.Count > 1 ? a[1].Number : 0, a.Count > 2 ? a[2].Number : 0));
            Register("map", "SetAmbColor", _ => { });
            Register("map", "SetDirColor", _ => { });
            Register("map", "EnablePreLight", _ => { });
            Register("map", "ChangeFog", _ => { });
            Register("map", "SetGrassColor", _ => { });

            _script.Globals["__pal5_load"] = DynValue.NewCallback((_, a) =>
            {
                uint id = (uint)a[0].Number;
                try
                {
                    return LoadScriptFunction(id);
                }
                catch (Exception e)
                {
                    Console.Error.WriteLine($"[PAL5] load script {id} failed: {e.Message}");
                    return DynValue.Nil;
                }
            });
            _script.Globals["__pal5_done"] = DynValue.NewCallback((_, _) => { Context.MarkFinished(); return DynValue.Nil; });
            _script.Globals["__pal5_dialog_open"] = DynValue.NewCallback((_, _) => DynValue.NewNumber(Context.IsDialogOpen ? 1 : 0));
            _script.Globals["__pal5_choice_open"] = DynValue.NewCallback((_, _) => DynValue.NewNumber(Context.IsChoiceOpen ? 1 : 0));
            _script.Globals["__pal5_movie_playing"] = DynValue.NewCallback((_, _) => DynValue.NewNumber(Context.MoviePlaying ? 1 : 0));
            _script.Globals["__pal5_npc_at"] = DynValue.NewCallback((_, a) =>
                DynValue.NewNumber(Context.NpcAt(a[0].Number, a[1].Number, a[2].Number == 0 ? null : a[2].Number, a[3].Number) ? 1 : 0));
            _script.Globals["__pal5_npc_anim_done"] = DynValue.NewCallback((_, a) =>
                DynValue.NewNumber(Context.NpcAnimationDone(a[0].Number) ? 1 : 0));
            _script.Globals["__pal5_npc_turn_done"] = DynValue.NewCallback((_, a) =>
                DynValue.NewNumber(Context.NpcTurnDone(a[0].Number) ? 1 : 0));
            _script.Globals["__pal5_camera_lerp"] = DynValue.NewCallback((_, _) =>
                DynValue.NewNumber(Context.CameraLerpRemaining));
            _script.Globals["__pal5_npc_gone"] = DynValue.NewCallback((_, a) =>
                DynValue.NewNumber(Context.NpcGone(a[0].Number) ? 1 : 0));
            _script.Globals["__pal5_player_at"] = DynValue.NewCallback((_, a) =>
                DynValue.NewNumber(Context.PlayerAt(a[0].Number, a[1].Number) ? 1 : 0));
        }

        /// <summary>Starts a named story script as a new coroutine in the same context.</summary>
        public bool StartScript(uint scriptId)
        {
            try
            {
                DynValue function = LoadScriptFunction(scriptId);
                if (function.Type != DataType.Function) return false;
                _coroutine = _script.CreateCoroutine(function);
                Context.ResetFinished();
                return true;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"[PAL5] start script {scriptId} failed: {e.Message}");
                return false;
            }
        }

        private DynValue LoadScriptFunction(uint scriptId)
        {
            Pal5ScriptEntry entry = Context.Data.Scripts.Find(scriptId)
                ?? throw new FileNotFoundException($"PAL5 script id {scriptId} is not in scriptlist.ini");
            _executedScripts.Add(scriptId);
            byte[] source = Context.Data.Scripts.ReadSource(Context.Data.Vfs, scriptId);
            if (source.Length >= 4 && source[0] == 'S' && source[1] == 'D' && source[2] == 'F' && source[3] == 'A')
            {
                throw new InvalidDataException($"PAL5 script {entry.RelativePath} is SDFA-encrypted");
            }

            string text = Pal5Gbk.Decode(source);
            DynValue chunk = _script.LoadString(text, null, entry.RelativePath);
            _script.Call(chunk);
            DynValue function = _script.Globals.Get(entry.Name);
            return function.Type == DataType.Function ? function : DynValue.Nil;
        }
    }
}
