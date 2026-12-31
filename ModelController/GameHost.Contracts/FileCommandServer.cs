namespace GameHost.Contracts;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

// PAL3's existing wire format. Argument stays opaque to the transport;
// PAL4 carries its structured arguments as a JSON string.
public sealed record FileCommandRequest(string Command, string? Argument, DateTimeOffset DeadlineUtc, string? Game = null);

/// <summary>PAL3 file-command transport, shared by game hosts and the CLI.
/// Call Poll on the game thread. Filesystem access is supplied by the host.</summary>
public sealed class FileCommandServer : IDisposable
{
    private readonly Func<string, IEnumerable<string>> _findRequests;
    private readonly Func<string, string> _read;
    private readonly Action<string> _delete;
    private readonly Action<string, string> _write;
    private readonly string _directory;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { IncludeFields = true };
    public string SessionId { get; } = Guid.NewGuid().ToString("N");
    public string? LastError { get; private set; }

    public FileCommandServer(string root, Action<string> createDirectory,
        Func<string, IEnumerable<string>> findRequests, Func<string, string> read,
        Action<string> delete, Action<string, string> write, object capabilities)
    {
        _findRequests = findRequests; _read = read; _delete = delete; _write = write;
        _directory = Path.Combine(root, SessionId);
        createDirectory(_directory);
        int processId;
        using (System.Diagnostics.Process process = System.Diagnostics.Process.GetCurrentProcess())
        {
            processId = process.Id;
        }
        _write(Path.Combine(root, "session.json"), JsonSerializer.Serialize(new { session = SessionId, pid = processId, capabilities }, Json));
    }

    public bool Poll(Func<FileCommandRequest, object?> execute)
    {
        LastError = null;
        try
        {
            string? name = _findRequests(_directory).FirstOrDefault(n =>
                n.Length == 45 && n.EndsWith(".request.json", StringComparison.Ordinal) && Guid.TryParseExact(n[..32], "N", out _));
            if (name == null) return false;
            string path = Path.Combine(_directory, name);
            string payload = _read(path);
            // Claim before dispatch. A failed response never repeats gameplay.
            _delete(path);
            object reply;
            try
            {
                if (payload.Length > 256 * 1024) throw new InvalidDataException("Command exceeds 256 KiB.");
                var request = JsonSerializer.Deserialize<FileCommandRequest>(payload, Json)
                    ?? throw new InvalidDataException("Empty command.");
                if (request.DeadlineUtc <= DateTimeOffset.UtcNow) throw new TimeoutException("Request expired before dispatch.");
                reply = new { ok = true, result = execute(request) };
            }
            catch (Exception error) { reply = new { ok = false, error = error.GetBaseException().Message }; }
            _write(Path.Combine(_directory, name[..32] + ".response.json"), JsonSerializer.Serialize(reply, Json));
            return true;
        }
        catch (Exception error) { LastError = error.GetBaseException().Message; return false; }
    }

    public void Dispose() => _write(Path.Combine(_directory, "stopped.json"), "{\"stopped\":true}");
}
