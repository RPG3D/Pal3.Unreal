using System.Globalization;

namespace Pal.UI;

public enum EditCommand { Left, Right, Home, End, Backspace, Delete, SelectAll, Enter, Escape }

/// <summary>Single-line editor. Hosts exchange UTF-16 offsets. Preedit never changes Value.</summary>
public sealed class TextEditBuffer
{
    private string? _preview;
    private int _previewStart, _previewEnd;
    private int[] _boundaries = Array.Empty<int>();
    public int MaxLength { get; }
    public string Value { get; private set; } = "";
    public int Anchor { get; private set; }
    public int Caret { get; private set; }
    public int Revision { get; private set; }
    public bool Composing => _preview != null;
    public string Display => _preview ?? Value;
    public int DisplayAnchor => Composing ? _previewStart : Anchor;
    public int DisplayCaret => Composing ? _previewEnd : Caret;
    public string Selected => Value.Substring(Math.Min(Anchor, Caret), Math.Abs(Anchor - Caret));
    public event Action<string>? Changed;
    public event Action<string>? Submitted;

    public TextEditBuffer(int maxLength, string initial)
    {
        MaxLength = Math.Clamp(maxLength, 1, 16384);
        Replace(initial);
    }

    public void Detach()
    {
        Changed = null;
        Submitted = null;
    }

    private static string Line(string value)
    {
        if (!value.Any(char.IsControl) && !value.Any(char.IsSurrogate)) return value;
        var result = new System.Text.StringBuilder(value.Length);
        for (int i = 0; i < value.Length; ++i)
        {
            if (char.IsSurrogatePair(value, i)) result.Append(value[i]).Append(value[++i]);
            else if (!char.IsControl(value[i]) && !char.IsSurrogate(value[i])) result.Append(value[i]);
        }
        return result.ToString();
    }

    private static string Limit(string text, int capacity)
    {
        if (capacity <= 0) return "";
        if (text.Length <= capacity) return text;
        int[] starts = StringInfo.ParseCombiningCharacters(text);
        return starts.Length <= capacity ? text : text.Substring(0, starts[capacity]);
    }

    private int Boundary(int offset)
    {
        if (offset <= 0) return 0;
        if (offset >= Value.Length) return Value.Length;
        int index = Array.BinarySearch(_boundaries, Math.Max(0, offset));
        return _boundaries[index < 0 ? ~index - 1 : index];
    }

    // Some native controls address Unicode scalars. Keep conversions at the host boundary.
    public static int ScalarOffset(string text, int offset)
    {
        int count = 0;
        for (int i = 0; i < Math.Min(offset, text.Length); i++, count++)
            if (char.IsSurrogatePair(text, i)) i++;
        return count;
    }

    public void Select(int anchor, int caret)
    {
        anchor = Boundary(anchor);
        caret = Boundary(caret);
        if (!Composing && Anchor == anchor && Caret == caret) return;
        _preview = null;
        Anchor = anchor;
        Caret = caret;
        Revision++;
    }

    public void CancelComposition() => Select(Anchor, Caret);

    // Keyboards such as TSF can replace an arbitrary range in the full buffer.
    public void Preview(string text, int start, int end)
    {
        _preview = Line(text);
        _previewStart = Math.Clamp(start, 0, _preview.Length);
        _previewEnd = Math.Clamp(end, 0, _preview.Length);
        Revision++;
    }

    // Composition-only services give us just the marked string.
    public void Compose(string text)
    {
        if (text.Length == 0) { CancelComposition(); return; }
        int start = Math.Min(Anchor, Caret);
        Preview(Value.Remove(start, Math.Abs(Anchor - Caret)).Insert(start, text), start, start + text.Length);
    }

    public void Replace(string text, int anchor = int.MaxValue, int caret = int.MaxValue)
    {
        text = Limit(Line(text), MaxLength);
        bool changed = Value != text;
        if (changed)
        {
            Value = text;
            _boundaries = StringInfo.ParseCombiningCharacters(Value);
            Revision++;
        }
        Select(anchor, caret);
        if (changed) Changed?.Invoke(Value);
    }

    public void Commit(string text)
    {
        if (text.Length > 0)
        {
            text = Line(text);
            if (text.Length == 0) return;
        }
        int start = Math.Min(Anchor, Caret);
        int count = Math.Abs(Anchor - Caret);
        int retained = _boundaries.Length - (count == 0 ? 0 : StringInfo.ParseCombiningCharacters(Selected).Length);
        string insert = Limit(text, MaxLength - retained);
        if (text.Length != 0 && insert.Length == 0) { CancelComposition(); return; }
        int next = start + insert.Length;
        Replace(Value.Remove(start, count).Insert(start, insert), next, next);
    }

    public void Key(EditCommand key, bool shift = false)
    {
        if (Composing)
        {
            if (key == EditCommand.Escape) CancelComposition();
            return; // Candidate navigation belongs to the IME.
        }
        int index = Caret == Value.Length ? _boundaries.Length : Array.BinarySearch(_boundaries, Caret);
        int left = index > 0 ? _boundaries[index - 1] : 0;
        int right = index + 1 < _boundaries.Length ? _boundaries[index + 1] : Value.Length;
        switch (key)
        {
            case EditCommand.Enter: Submitted?.Invoke(Value); return;
            case EditCommand.SelectAll: Select(0, Value.Length); return;
            case EditCommand.Delete:
            case EditCommand.Backspace:
                if (Anchor == Caret) Select(Caret, key == EditCommand.Delete ? right : left);
                Commit("");
                return;
            case EditCommand.Home: left = 0; break;
            case EditCommand.End: left = Value.Length; break;
            case EditCommand.Left: if (!shift && Anchor != Caret) left = Math.Min(Anchor, Caret); break;
            case EditCommand.Right: left = !shift && Anchor != Caret ? Math.Max(Anchor, Caret) : right; break;
            default: return;
        }
        Select(shift ? Anchor : left, left);
    }
}
