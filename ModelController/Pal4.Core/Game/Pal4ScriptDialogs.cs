namespace Pal4.Core.Game;

using System;
using System.Collections.Generic;
using System.Numerics;

public enum Pal4PromptKind { Message, Selection, Confirmation }

/// <summary>A script-owned modal decision; choice indices in UI/RC are zero-based.</summary>
public sealed record Pal4ScriptPrompt(long Id, Pal4PromptKind Kind, string Text,
    IReadOnlyList<string> Choices, int DefaultIndex, Vector2 Position);

/// <summary>Engine-independent decision state. Auto dialogue never answers a decision.</summary>
public sealed class Pal4ScriptDialogs
{
    private readonly List<string> _pending = new();
    private long _nextId;
    private int _defaultIndex;
    private int? _completedChoice;

    public Pal4ScriptPrompt? Current { get; private set; }

    public bool AddChoice(string text)
    {
        if (Current != null) return false;
        _pending.Add(text);
        return true;
    }

    public void SetDefaultIndex(int index) => _defaultIndex = Math.Max(0, index);

    public Pal4ScriptPrompt Begin(Pal4PromptKind kind, string text, Vector2 position)
    {
        if (Current != null) throw new InvalidOperationException("A script prompt is already active.");
        string[] choices = kind switch
        {
            Pal4PromptKind.Selection => _pending.Count == 0 ? ["确定"] : _pending.ToArray(),
            Pal4PromptKind.Confirmation => ["是", "否"],
            _ => ["确定"],
        };
        int selected = kind == Pal4PromptKind.Selection ? Math.Min(_defaultIndex, choices.Length - 1) : 0;
        Current = new Pal4ScriptPrompt(++_nextId, kind, text, Array.AsReadOnly(choices), selected, position);
        _pending.Clear();
        _defaultIndex = 0;
        // A new dialog must not inherit an unread result from an earlier one.
        _completedChoice = null;
        return Current;
    }

    public bool Choose(long promptId, int index)
    {
        if (Current is not { } prompt || prompt.Id != promptId || index < 0 || index >= prompt.Choices.Count)
            return false;
        _completedChoice = index;
        Current = null;
        return true;
    }

    // Select-dialog is zero-based. Common confirmations are Yes=1/No=0:
    // Q04.func5005 explicitly branches on both values after the inn price.
    public int TakeSelectionResult() => TakeResult();
    public int TakeCommonResult() => TakeResult() == 0 ? 1 : 0;
    public int TakeInnResult() => TakeResult() switch { 0 => 1, 1 => 0, _ => -1 };

    private int TakeResult()
    {
        int result = _completedChoice ?? 0;
        _completedChoice = null;
        _pending.Clear();
        _defaultIndex = 0;
        return result;
    }

    public void Reset()
    {
        Current = null;
        _pending.Clear();
        _completedChoice = null;
        _defaultIndex = 0;
        // Keep IDs monotonic across scene changes, rejecting old UI/RC clicks.
    }
}
