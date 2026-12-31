namespace Pal4.Core.Game;

using System;
using System.Numerics;
using Pal4.Core.AngelScript;

public sealed partial class Pal4GameSession
{
    /// <summary>RC/layout diagnostic using the same modal state as real hosts.</summary>
    public bool PreviewPrompt(Pal4PromptKind kind, string text, System.Collections.Generic.IReadOnlyList<string> choices,
        int defaultIndex = 0)
    {
        if (!Enum.IsDefined(typeof(Pal4PromptKind), kind) || !CanWalk || IsDialogVisible || _periodicVm.IsRunning) return false;
        Prompts.Reset();
        if (kind == Pal4PromptKind.Selection)
            foreach (string choice in choices) Prompts.AddChoice(choice);
        Prompts.SetDefaultIndex(defaultIndex);
        var prompt = Prompts.Begin(kind, text, new Vector2(0.5f));
        Log?.Invoke($"[prompt:preview] id={prompt.Id} kind={kind} choices={prompt.Choices.Count}");
        return true;
    }

    private AsHostResult SelectDialogAddItem(AsVm vm, string name)
    {
        string text = ResolveString(vm, vm.PopU32());
        if (!Prompts.AddChoice(text)) vm.AbortScript("Cannot append choices while a prompt is active.");
        return AsHostResult.Completed;
    }

    private AsHostResult ShowSelectDialog(AsVm vm, string name) =>
        BeginPrompt(vm, Pal4PromptKind.Selection, ResolveString(vm, vm.PopU32()), new Vector2(0.5f));

    private AsHostResult ShowInnDialog(AsVm vm, string name)
    {
        vm.PopBool(); // Original inn mode; prices and plot gates remain in the script.
        Prompts.AddChoice("住宿");
        Prompts.AddChoice("交谈");
        Prompts.AddChoice("离开");
        return BeginPrompt(vm, Pal4PromptKind.Selection, "客栈", new Vector2(0.5f));
    }

    private AsHostResult ShowCommonDialog(AsVm vm, string name)
    {
        string text = ResolveString(vm, vm.PopU32());
        float x = vm.PopF32(), y = vm.PopF32();
        return BeginPrompt(vm, name == "giShowCommonDialogInSelectMode"
            ? Pal4PromptKind.Confirmation : Pal4PromptKind.Message, text, new Vector2(x, y));
    }

    private AsHostResult BeginPrompt(AsVm vm, Pal4PromptKind kind, string text, Vector2 position)
    {
        if (Prompts.Current != null)
        {
            vm.AbortScript("Another script prompt is already active.");
            return AsHostResult.Completed;
        }
        var prompt = Prompts.Begin(kind, text, position);
        _promptVm = vm;
        IsDialogVisible = false;
        IsDialogVoicePlaying = false;
        _dialogRemaining = 0;
        Log?.Invoke($"[prompt] id={prompt.Id} kind={kind} choices={prompt.Choices.Count} text={text}");
        return AsHostResult.Yield((v, delta) => Prompts.Current?.Id == prompt.Id
            ? AsContinuationState.Loop : AsContinuationState.Completed);
    }

}
