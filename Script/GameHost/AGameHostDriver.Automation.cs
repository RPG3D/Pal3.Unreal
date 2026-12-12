using System.Text.Json;
using GameHost.Contracts;
using UnrealSharp.SharpDemo;

namespace GameHost;

public partial class AGameHostDriver
{
    private void StartAutomation()
    {
        UnrealSharp.Engine.SystemLibrary.ParseCommandLine(UnrealSharp.Engine.SystemLibrary.CommandLine,
            out _, out _, out var parameters);
        parameters.TryGetValue("GameAutomationDir", out string? directory);
        if (directory == null && !UnrealSharp.Engine.SystemLibrary.ParseParam(UnrealSharp.Engine.SystemLibrary.CommandLine, "GameAutomation")) return;
        directory ??= Path.Combine(UProjectFileLibrary.SavedDirectory, "Automation");
        try
        {
            _fileCommands = UeFileCommands.Create(directory, new { game = "host", simulatedClock = false });
            // A paused game must still be able to receive a resume request.
            TickableWhenPaused = true;
            UnrealSharp.Log.UnrealLogger.Log("GameHost", "File command server: " + directory);
        }
        catch (Exception error) { UnrealSharp.Log.UnrealLogger.LogError("GameHost", "Automation unavailable: " + error.Message); }
    }

    private object ExecuteAutomationRequest(FileCommandRequest request)
    {
        bool hostCommand = request.Command.StartsWith("host-", StringComparison.Ordinal);
        if (!hostCommand && request.Game != null && request.Game != _runningGame)
            throw new InvalidOperationException("Requested game is not running.");
        string response = ExecuteGameCommand(request.Command, request.Argument ?? string.Empty);
        JsonDocument parsed;
        try { parsed = JsonDocument.Parse(response); }
        catch (JsonException) { return response; } // Existing commands can return plain text.
        using (parsed)
        {
            var result = parsed.RootElement;
            // PAL3's UE-facing command already has an ok/result envelope.
            if (!hostCommand && result.ValueKind == JsonValueKind.Object && result.TryGetProperty("ok", out var ok))
            {
                if (!ok.GetBoolean()) throw new InvalidOperationException(result.TryGetProperty("error", out var error) ? error.GetString() : "Game command failed.");
                if (result.TryGetProperty("result", out var value)) return value.Clone();
            }
            return result.Clone();
        }
    }
}
