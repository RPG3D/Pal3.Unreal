namespace Pal4.Cli;

using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using GameHost.Contracts;
using Pal4.Core.Game;

/// <summary>Independent CLI server process. It never reads scenario scripts.</summary>
internal static class AutomationServer
{
    public static int Run(string[] args)
    {
        if (args.Length != 5 || args[3] != "--directory") throw new ArgumentException("serve <script.cpk> <scenedata.cpk> --directory <mailbox>");
        string directory = Path.GetFullPath(args[4]); Directory.CreateDirectory(directory);
        using var library = new Pal4ScriptLibrary(args[1]); using var scenes = new Pal4SceneData(args[2]);
        using var movies = new MovieConverter(Path.GetDirectoryName(Path.GetFullPath(args[2]))!);
        using var trace = new StreamWriter(Path.Combine(directory, "Trace.log")) { AutoFlush = true };
        bool stop = false; int frames = 0;
        var stubHosts = new HashSet<string>(StringComparer.Ordinal);
        Pal4GameSession game = null!; Pal4AutomationController controller = null!;
        Pal4GameSession Create()
        {
            var session = new Pal4GameSession(library)
            { SceneData = scenes, WaitForMoviePlayback = true, WaitForArenaLoading = true, TraceHostCalls = true };
            // Story-only run: no battles/rewards or economy simulation. Keep
            // this query explicitly mocked in the CLI, never in UE gameplay.
            session.Vm.Context.Functions.Single(f => f.Name == "giGetMoney").Impl = (vm, name) =>
            { vm.LogHostStub(name + " [CLI balance mock]"); vm.SetReturnI32(9_999_999); return Pal4.Core.AngelScript.AsHostResult.Completed; };
            return session;
        }
        void Use(Pal4GameSession next)
        {
            movies.Reset();
            game = next;
            stubHosts.Clear();
            game.Log += s =>
            {
                trace.WriteLine($"[{frames}] {s}");
                const string marker = "[as] stub host call: ";
                if (s.StartsWith(marker, StringComparison.Ordinal)) stubHosts.Add(s[marker.Length..].Split(" (fn=", 2)[0]);
            };
            controller = new(game);
        }
        Use(Create());
        object Execute(FileCommandRequest request)
        {
            using var document = JsonDocument.Parse(string.IsNullOrEmpty(request.Argument) ? "{}" : request.Argument);
            string command = request.Command;
            JsonElement parameters = document.RootElement;
            if (command == "automation")
            {
                command = parameters.GetProperty("command").GetString()!;
                parameters = parameters.GetProperty("arguments");
            }
            if (request.Game != null && request.Game != "pal4") throw new InvalidOperationException("Wrong game");
            switch (command)
            {
                case "new":
                    var fresh = Create();
                    if (!fresh.StartNewGame()) throw new InvalidOperationException("NewGame refused");
                    Use(fresh);
                    break;
                case "checkpoint":
                    Pal4StoryPoint? point = parameters.TryGetProperty("point", out var inline)
                        ? JsonSerializer.Deserialize<Pal4StoryPoint>(inline.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true, IncludeFields = true })
                        : Pal4StoryPoints.Find(parameters.GetProperty("id").GetString()!);
                    if (point == null) throw new ArgumentException("Unknown checkpoint");
                    var candidate = Create();
                    if (!candidate.StartAtStoryPoint(point)) throw new InvalidOperationException("Checkpoint refused");
                    Use(candidate);
                    break;
                case "source-saves": return Pal4SaveFile.Enumerate(Path.GetDirectoryName(Path.GetFullPath(args[2]))!);
                case "diagnostics": return new { state = controller.Snapshot(), movies = movies.Completed, stubHosts = stubHosts.Order().ToArray() };
                case "tick":
                    int count = parameters.GetProperty("count").GetInt32();
                    if (count < 1 || count > 600) throw new ArgumentOutOfRangeException("count", "Tick batch must be 1..600");
                    for (int i = 0; i < count; i++)
                    {
                        if (game.PendingMovie is { } movie)
                        {
                            if (!movies.Poll(movie)) break;
                            trace.WriteLine($"[{frames}] [headless] movie converted, no playback: {movie}");
                            game.CompleteMovie();
                        }
                        if (game.PendingArenaLoad is { } load) { trace.WriteLine($"[{frames}] [headless] acknowledge load {load.Scene}/{load.Block}"); game.ContinueArenaLoad(); }
                        controller.TickMovement(1f / 60f); game.Tick(1f / 60f); frames++;
                        if (game.FaultCount > 0 || game.AbortCount > 0 || game.Prompts.Current != null) break;
                    }
                    break;
                case "quit": stop = true; break;
                default: return controller.Execute(command, parameters);
            }
            return controller.Snapshot();
        }
        using var server = new FileCommandServer(directory, p => Directory.CreateDirectory(p),
            p => Directory.EnumerateFiles(p, "*.request.json").Select(p => Path.GetFileName(p)),
            File.ReadAllText, File.Delete,
            (p, s) => { string tmp = p + ".tmp"; File.WriteAllText(tmp, s); File.Move(tmp, p, true); },
            new { game = "pal4", simulatedClock = true, media = "convert to Saved MP4, no playback", combat = "skipped via existing host stubs", economy = "balance query mocked; no reward or payment validation", diagnostics = true });
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop = true; };
        Console.WriteLine($"PAL4 server pid={Environment.ProcessId} session={server.SessionId} directory={directory}");
        while (!stop) { if (!server.Poll(Execute)) Thread.Sleep(5); }
        return 0;
    }
}
