using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Lua;
using Lua.Standard;
using Pal5.Core.Archive;
using Pal5.Core.Formats;
using Pal5.Core.Game;

namespace Pal5.Combat;

public enum Pal5RoamCommandKind
{
    CreateMonster,
    SetFightSpace,
    SetViewSpace,
    SetRefreshTime,
    AddPatrolPoint,
    SetPatrolType,
    SetSpeed,
    SetRot,
    SetAt,
    SetAtPos,
    SetPos,
    SetVisible,
    SetAnim,
    SetAnimSpeed,
}

/// <summary>One monster-setup call recorded from the map's retail Lua setup script.</summary>
public readonly record struct Pal5RoamCall(
    Pal5RoamCommandKind Kind, double Handle, double A, double B, double C, double D);

public sealed class Pal5MapRoamEvaluation
{
    public List<Pal5RoamCall> Calls { get; } = new();
    public string? Error { get; set; }
}

/// <summary>
/// Evaluates a PAL5 map's retail Lua setup script in a side-effect-free
/// sandbox to recover its default roaming-monster placement and patrol setup.
/// Save restores do not re-run the map script (the saved NPC/event list is
/// authoritative), so the host replays just these calls to restore the map's
/// default monsters without touching flags, events or story NPCs.
/// </summary>
public static class Pal5MapRoamScript
{
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "math", "string", "table", "coroutine", "os", "io", "utf8", "debug", "package", "_G",
        "if", "then", "else", "elseif", "end", "function", "local", "return", "while", "for",
        "do", "in", "and", "or", "not", "nil", "true", "false", "repeat", "until", "break",
        "goto", "npc", "flag",
    };

    private static readonly Regex NamespaceRegex = new(@"\b([A-Za-z_][A-Za-z0-9_]*)\s*\.",
        RegexOptions.Compiled);

    private static readonly string[] GlobalNoops =
    {
        "Wait", "CallScript", "Include", "CreateCameraSE", "WaitForCameraLerp",
        "WaitForCameraSE", "WaitForNpcPos", "WaitForNpcPos3D", "WaitForNpcAnim",
        "WaitForNpcTurn", "WaitForPlayerPos", "WaitForNpcDisappear", "WaitForCgEnd",
        "print",
    };

    private static readonly string[] CommonNamespaces =
    {
        "map", "player", "camera", "global", "ui", "battle", "item", "quest", "sound",
        "title", "movie", "scene", "weather", "effect", "timer", "se", "dialogue",
    };

    public static Pal5MapRoamEvaluation Evaluate(
        Pal5GameData data, uint scriptId, IReadOnlyDictionary<int, int> flags)
    {
        var evaluation = new Pal5MapRoamEvaluation();
        Pal5ScriptEntry? entry = data.Scripts.Find(scriptId);
        if (entry == null) return evaluation;
        byte[] raw = data.Scripts.ReadSource(data.Vfs, scriptId);
        if (raw.Length == 0 || raw.AsSpan().StartsWith("SDFA"u8))
            return evaluation;
        string source = Pal5Gbk.Decode(raw);

        LuaState? state = null;
        try
        {
            state = LuaState.Create();
            state.OpenBasicLibrary();
            state.OpenTableLibrary();
            state.OpenStringLibrary();
            state.OpenMathLibrary();
            state.OpenCoroutineLibrary();

            var sandboxFlags = new Dictionary<int, int>();
            foreach (var pair in flags) sandboxFlags[pair.Key] = pair.Value;
            var calls = evaluation.Calls;
            var namespaces = new HashSet<string>(StringComparer.Ordinal);

            LuaTable MakeNamespace(string name)
            {
                if (state.Environment[name].TryRead<LuaTable>(out LuaTable? existing) && existing != null)
                    return existing;
                var table = new LuaTable { Metatable = new LuaTable() };
                table.Metatable["__index"] = new LuaFunction((ctx, _) =>
                {
                    return new(ctx.Return(new LuaFunction((call, _) => new(call.Return(0)))));
                });
                state.Environment[name] = table;
                namespaces.Add(name);
                return table;
            }

            static double Num(ReadOnlySpan<LuaValue> args, int index) =>
                index >= 0 && index < args.Length && args[index].Type == LuaValueType.Number
                    ? args[index].Read<double>() : 0;

            void RegisterGlobalNoop(string name)
            {
                state.Environment[name] = new LuaFunction(name, (ctx, _) =>
                    new(ctx.Return(0)));
            }

            foreach (string name in GlobalNoops) RegisterGlobalNoop(name);
            foreach (string name in CommonNamespaces) MakeNamespace(name);

            // Unknown global identifiers become a callable/indexable dummy table;
            // this keeps retail scripts from aborting on unrelated engine APIs.
            var fallback = new LuaTable { Metatable = new LuaTable() };
            fallback.Metatable["__index"] = new LuaFunction((ctx, _) =>
                new(ctx.Return(new LuaFunction((call, _) => new(call.Return(0))))));
            fallback.Metatable["__call"] = new LuaFunction((ctx, _) => new(ctx.Return(0)));
            state.Environment.Metatable = new LuaTable();
            state.Environment.Metatable["__index"] = new LuaFunction((ctx, _) => new(ctx.Return(fallback)));

            foreach (Match match in NamespaceRegex.Matches(source))
            {
                string name = match.Groups[1].Value;
                if (Reserved.Contains(name) || namespaces.Contains(name)) continue;
                MakeNamespace(name);
            }

            LuaTable flagTable = MakeNamespace("flag");
            flagTable["GetValue"] = new LuaFunction("flag.GetValue", (ctx, _) =>
            {
                int id = (int)Num(ctx.Arguments, 0);
                return new(ctx.Return(sandboxFlags.TryGetValue(id, out int value) ? value : 0));
            });
            flagTable["SetValue"] = new LuaFunction("flag.SetValue", (ctx, _) =>
            {
                int id = (int)Num(ctx.Arguments, 0);
                sandboxFlags[id] = (int)Num(ctx.Arguments, 1);
                return new(ctx.Return(LuaValue.Nil));
            });

            LuaTable npcTable = MakeNamespace("npc");
            npcTable["CreateMonster"] = new LuaFunction("CreateMonster", (ctx, _) =>
            {
                var a = ctx.Arguments;
                calls.Add(new Pal5RoamCall(Pal5RoamCommandKind.CreateMonster,
                    Num(a, 1), Num(a, 0), Num(a, 2), Num(a, 3), 0));
                return new(ctx.Return(LuaValue.Nil));
            });
            void Rec(string method, Pal5RoamCommandKind kind)
            {
                npcTable[method] = new LuaFunction(method, (ctx, _) =>
                {
                    var a = ctx.Arguments;
                    calls.Add(new Pal5RoamCall(kind, Num(a, 0),
                        Num(a, 1), Num(a, 2), Num(a, 3), Num(a, 4)));
                    return new(ctx.Return(LuaValue.Nil));
                });
            }
            Rec("SetFightSpace", Pal5RoamCommandKind.SetFightSpace);
            Rec("SetViewSpace", Pal5RoamCommandKind.SetViewSpace);
            Rec("SetRefreshTime", Pal5RoamCommandKind.SetRefreshTime);
            Rec("AddPatrolPoint", Pal5RoamCommandKind.AddPatrolPoint);
            Rec("SetPatrolType", Pal5RoamCommandKind.SetPatrolType);
            Rec("SetSpeed", Pal5RoamCommandKind.SetSpeed);
            Rec("SetRot", Pal5RoamCommandKind.SetRot);
            Rec("SetAt", Pal5RoamCommandKind.SetAt);
            Rec("SetAtPos", Pal5RoamCommandKind.SetAtPos);
            Rec("SetPos", Pal5RoamCommandKind.SetPos);
            Rec("SetVisible", Pal5RoamCommandKind.SetVisible);
            Rec("SetAnim", Pal5RoamCommandKind.SetAnim);
            Rec("SetAnimSpeed", Pal5RoamCommandKind.SetAnimSpeed);

            LuaFunction chunk = state.Load(source, entry.RelativePath);
            var loadTask = state.CallAsync(chunk, []);
            if (!loadTask.IsCompleted)
                throw new InvalidOperationException("map roam seed did not complete synchronously");
            loadTask.GetAwaiter().GetResult();
            if (!state.Environment[entry.Name].TryRead<LuaFunction>(out LuaFunction? fn) || fn == null)
                throw new InvalidOperationException($"map script entry '{entry.Name}' missing");
            var callTask = state.CallAsync(fn, []);
            if (!callTask.IsCompleted)
                throw new InvalidOperationException("map roam seed entry did not complete synchronously");
            callTask.GetAwaiter().GetResult();
        }
        catch (Exception error)
        {
            evaluation.Error = $"{error.Message} (calls={evaluation.Calls.Count})";
            return evaluation;
        }
        finally
        {
            state?.Dispose();
        }
        return evaluation;
    }
}
