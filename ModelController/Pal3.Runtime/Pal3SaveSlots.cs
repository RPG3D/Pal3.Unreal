using Pal3.Core.Command;

namespace Pal3.Runtime;

// Hosts own the folder, timestamp conversion and atomic replacement.
public interface IPal3SaveFiles
{
    bool Exists(string name);
    DateTime LastWriteTime(string name);
    string Read(string name);
    void WriteAtomic(string name, string text);
}

public sealed class Pal3SaveSlots(Pal3Session session, IPal3SaveFiles files)
{
    public const int Auto = 0;
    public const int ManualCount = 99;
    private const double Interval = 120;
    private double _lastWrite = -Interval;
    public bool AutoEnabled { get; set; }

    public static string Name(int slot) => slot is >= Auto and <= ManualCount
        ? $"slot_{slot}_v1.txt" : throw new ArgumentOutOfRangeException(nameof(slot));

    public bool Exists(int slot) => files.Exists(Name(slot));
    public DateTime LastWriteTime(int slot) => files.LastWriteTime(Name(slot));
    public string? Read(int slot) => Exists(slot) ? files.Read(Name(slot)) : null;
    public void Write(int slot, IEnumerable<ICommand> commands) =>
        files.WriteAtomic(Name(slot), string.Join('\n', commands.Select(session.Commands.Format)));

    // A failed write must not consume the next autosave opportunity.
    public bool TryAutoSave(double now, bool canSave, Func<IEnumerable<ICommand>> capture)
    {
        if (!AutoEnabled || !canSave || now - _lastWrite <= Interval) return false;
        Write(Auto, capture());
        _lastWrite = now;
        return true;
    }
}

/// <summary>Filesystem-backed v1 saves. The view supplies its user-writable
/// root and an atomic rename appropriate to its platform.</summary>
public class Pal3SaveDirectory(string folder, Action<string,string> replace) : IPal3SaveFiles
{
    public string Folder { get; } = folder;

    private string Resolve(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name != Path.GetFileName(name))
            throw new ArgumentException("Expected a slot file name.", nameof(name));
        return Path.Combine(Folder, name);
    }

    public bool Exists(string name) => File.Exists(Resolve(name));
    public DateTime LastWriteTime(string name) => File.GetLastWriteTime(Resolve(name));
    public string Read(string name) => File.ReadAllText(Resolve(name));

    public void WriteAtomic(string name, string text)
    {
        string path = Resolve(name);
        Directory.CreateDirectory(Folder);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, text);
            replace(temp, path);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
