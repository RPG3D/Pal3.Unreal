// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

using Pal3.Core.Command;
using Pal3.Core.Command.SceCommands;
using Pal3.Game.Command.Extensions;
using Pal3.Game.Script.Waiter;
using Pal3.Game.State;
using Pal3.Runtime;

namespace Pal3.Game.GameSystems.Dialogue
{
    using System;
    using System.Collections.Generic;

    /// <summary>Dialogue and choice state. Only portrait resolution and drawing belong to the host.</summary>
    public sealed class DialogueManager : ICommandExecutor<DialogueRenderActorAvatarCommand>,
        ICommandExecutor<DialogueRenderTextCommand>, ICommandExecutor<DialogueRenderTextWithTimeLimitCommand>,
        ICommandExecutor<DialogueAddSelectionsCommand>, ICommandExecutor<ScriptVarSetDialogueSelectionResultCommand>,
        ICommandExecutor<ScriptVarSetLimitTimeDialogueSelectionResultCommand>, ICommandExecutor<ResetGameStateCommand>
    {
        private const float Transition = 0.12f;
        private sealed record Line(string[] Pages, DialogueRenderActorAvatarCommand? Avatar, bool Timed, WaitUntilCanceled Wait);
        private readonly Queue<Line> _queue = [];
        private readonly Pal3StoryController _story;
        private Line? _line;
        private int _page;
        private bool _advance;
        private float _elapsed, _readTime, _reactionTime;
        private DialogueRenderActorAvatarCommand? _nextAvatar;
        private WaitUntilCanceled? _choice;
        private GameState _returnState;
        private int _selection;
        private string _lastText = "";
        private DialogueRenderActorAvatarCommand? _lastAvatar;

        public string Text { get; private set; } = "";
        public DialogueRenderActorAvatarCommand? Avatar { get; private set; }
        public IReadOnlyList<string> Choices { get; private set; } = [];
        public string ChoicePrompt => _choice == null ? "" : _lastText;
        public DialogueRenderActorAvatarCommand? ChoiceAvatar => _choice == null ? null : _lastAvatar;
        public bool AutoAdvance { get; set; } = true;
        public bool Paused { get; set; }

        internal DialogueManager(Pal3StoryController story) => _story = story;

        public void Execute(DialogueRenderActorAvatarCommand command) => _nextAvatar = command;
        public void Execute(DialogueRenderTextCommand command) => Enqueue(command.DialogueText, false);
        public void Execute(DialogueRenderTextWithTimeLimitCommand command) => Enqueue(command.DialogueText, true);
        public void Execute(ScriptVarSetDialogueSelectionResultCommand command) => _story.Variables.Set(command.Variable, _selection);
        public void Execute(ScriptVarSetLimitTimeDialogueSelectionResultCommand command) =>
            _story.Variables.Set(command.Variable, _reactionTime < 4f ? 1 : 0);

        private void Enqueue(string text, bool timed)
        {
            var wait = new WaitUntilCanceled();
            var pages = DialogueTextProcessor.Pages(DialogueTextProcessor.GetDisplayText(text), _nextAvatar != null).ToArray();
            _queue.Enqueue(new(pages, _nextAvatar, timed, wait));
            _nextAvatar = null;
            _story.Execute(new ScriptRunnerAddWaiterRequest(wait));
        }

        public void RequestContinue()
        {
            if (_line != null && _choice == null) _advance = true;
        }

        internal void Update(float dt)
        {
            if (Paused || _choice != null) return;
            if (_line == null)
            {
                if (!_queue.TryDequeue(out _line)) return;
                _story.Execute(new DialogueRenderingStartedNotification());
                _page = -1;
                _advance = false;
                _reactionTime = _elapsed = _readTime = 0;
            }

            var line = _line;
            if (_page >= 0 && _page < line.Pages.Length)
            {
                if (line.Timed) _reactionTime += dt;
                _readTime = AutoAdvance ? _readTime + dt : 0;
                if (!_advance && _readTime < 3f) return;
                _advance = false;
                _readTime = 0;
                if (++_page < line.Pages.Length) Text = _lastText = line.Pages[_page];
                else _elapsed = 0;
                return;
            }

            _elapsed += dt;
            if (_elapsed < Transition) return;
            if (_page < 0)
            {
                Avatar = _lastAvatar = line.Avatar;
                _page = 0;
                Text = _lastText = line.Pages[_page];
                return;
            }
            Text = "";
            Avatar = null;
            _line = null;
            line.Wait.CancelWait();
        }

        public void Execute(DialogueAddSelectionsCommand command)
        {
            if (_choice != null || command.Selections.Length == 0) return;
            Choices = command.Selections.Cast<string>().Select(DialogueTextProcessor.GetSelectionDisplayText).ToArray();
            _returnState = _story.State.GetCurrentState();
            _story.State.TryGoToState(GameState.UI);
            _choice = new WaitUntilCanceled();
            _story.Execute(new ScriptRunnerAddWaiterRequest(_choice));
        }

        public bool TryChoose(int index)
        {
            if (_choice == null || (uint)index >= Choices.Count) return false;
            _selection = index;
            _choice.CancelWait();
            _choice = null;
            Choices = [];
            _lastText = "";
            _lastAvatar = null;
            _story.State.TryGoToState(_returnState);
            return true;
        }

        public void Execute(ResetGameStateCommand command)
        {
            _line = null;
            _queue.Clear();
            _choice = null;
            _selection = 0;
            _reactionTime = 0;
            Choices = [];
            Text = _lastText = "";
            Avatar = _nextAvatar = _lastAvatar = null;
        }
    }

    public static class DialogueTextProcessor
    {
        // The shared dialogue area fits four rows. Leave a little space for
        // punctuation and the font outline when estimating CJK soft wraps.
        public static IEnumerable<string> Pages(string text, bool withPortrait = false)
        {
            int columns = withPortrait ? 24 : 32;
            int firstBreak = text.IndexOf('\n');
            string speaker = firstBreak > 0 && firstBreak <= columns && text[firstBreak - 1] is '：' or ':'
                ? text[..(firstBreak + 1)] : "";
            int rows = speaker.Length == 0 ? 4 : 3;
            int start = speaker.Length;
            while (true)
            {
                int end = start;
                for (int row = 0; row < rows && end < text.Length; row++)
                {
                    int next = text.IndexOf('\n', end, Math.Min(columns + 1, text.Length - end));
                    end = next >= 0 ? next + 1 : Math.Min(end + columns, text.Length);
                }
                if (end >= text.Length)
                {
                    yield return speaker + text[start..];
                    yield break;
                }

                // Prefer an authored break or the end of a phrase over
                // splitting a sentence between taps.
                int split = text.LastIndexOf('\n', end - 1, end - start);
                if (split <= start)
                    split = text.LastIndexOfAny(['。', '！', '？', '，', '；'], end - 1, end - start);
                if (split > start && (text[split] == '\n' || split >= start + columns)) end = split + 1;
                yield return speaker + text[start..end].TrimEnd('\n');
                start = end;
            }
        }

        // UMG and headless clients display plain text. Strip the original emphasis delimiters.
        public static string GetDisplayText(string text) =>
            text.Replace("\\n", "\n").Replace("\\i", "").Replace("\\r", "");

        public static string GetSelectionDisplayText(string selectionText)
        {
            if (selectionText.EndsWith("；") || selectionText.EndsWith("。")) selectionText = selectionText[..^1];

            if (selectionText.Contains('.'))
            {
                string numberStr = selectionText[..selectionText.IndexOf('.')];
                if (int.TryParse(numberStr, out _))
                {
                    return selectionText[(selectionText.IndexOf('.') + 1)..];
                }
            }

            if (selectionText.Contains('、'))
            {
                string numberStr = selectionText[..selectionText.IndexOf('、')];
                if (int.TryParse(numberStr, out _))
                {
                    return selectionText[(selectionText.IndexOf('、') + 1)..];
                }
            }

            // I don't think there will be more than 20 options, so let's start with 20
            for (int i = 20; i >= 0; i--)
            {
                string intStr = i.ToString();
                if (selectionText.StartsWith(intStr) && !string.Equals(selectionText, intStr))
                {
                    return selectionText[intStr.Length..];
                }
            }

            return selectionText;
        }
    }
}
