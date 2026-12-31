using Pal.UI;

namespace PalUiFramework;

public enum UiEditKey { Left, Right, Home, End, Backspace, Delete, SelectAll, Enter, Escape }

/// <summary>Single-line editor. Hosts exchange UTF-16 offsets. Preedit never changes Value.</summary>
public sealed class UiEditBox : UiText
{
    private readonly TextEditBuffer _buffer;
    internal UiEditBox(UiDocument document, UiNode node) : base(document, node) =>
        _buffer = new TextEditBuffer((int)UiJson.GetNumber(node.Properties, "maxLength", 2048),
            UiJson.GetString(node.Properties, "text", ""));
    public int MaxLength => _buffer.MaxLength;
    public string Value => _buffer.Value;
    public int Anchor => _buffer.Anchor;
    public int Caret => _buffer.Caret;
    public int Revision => _buffer.Revision;
    public bool Composing => _buffer.Composing;
    public string Display => _buffer.Display;
    public int DisplayAnchor => _buffer.DisplayAnchor;
    public int DisplayCaret => _buffer.DisplayCaret;
    public string Selected => _buffer.Selected;
    public event Action<string>? Changed { add => _buffer.Changed += value; remove => _buffer.Changed -= value; }
    public event Action<string>? Submitted { add => _buffer.Submitted += value; remove => _buffer.Submitted -= value; }
    internal void Detach() => _buffer.Detach();
    public static int ScalarOffset(string text, int offset) => TextEditBuffer.ScalarOffset(text, offset);
    public void Select(int anchor, int caret) => _buffer.Select(anchor, caret);
    public void CancelComposition() => _buffer.CancelComposition();
    public void Preview(string text, int start, int end) => _buffer.Preview(text, start, end);
    public void Compose(string text) => _buffer.Compose(text);
    public void Replace(string text, int anchor = int.MaxValue, int caret = int.MaxValue) => _buffer.Replace(text, anchor, caret);
    public void Commit(string text) => _buffer.Commit(text);
    public void Key(UiEditKey key, bool shift = false) => _buffer.Key((EditCommand)key, shift);
}
