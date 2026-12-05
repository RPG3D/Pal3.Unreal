using Pal4.Core.Game;
using Pal4.Core.UI;
using UnrealSharp.CoreUObject;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.SharpDemo;
using UnrealSharp.UMG;

namespace ManagedSharpDemo;

/// <summary>JSON layout + C# decisions. Mouse, touch, keyboard and RC share HandleAction.</summary>
internal sealed class Pal4PromptScreen : IDisposable
{
    private const string Layout = "Script/Pal4.Frontend/Layouts/Pal4Prompt.json";
    private URuntimeJsonWidget? _widget;
    private string? _template;
    private Pal4ScriptPrompt? _prompt;
    private int _selected;
    private double _width, _height;
    private long _failedPromptId;

    public bool Visible => _widget != null;
    public long? PromptId => _prompt?.Id;

    public bool Tick(Pal4GameSession game)
    {
        bool wasOpen = _widget != null;
        Synchronize(game);
        if (_widget != null && _widget.ConsumeClickedButton(out var action))
            HandleAction(game, action.ToString());
        return wasOpen || game.Prompts.Current != null;
    }

    public void Synchronize(Pal4GameSession game)
    {
        if (game.Prompts.Current is not { } prompt)
        {
            Close();
            return;
        }
        bool changed = _prompt?.Id != prompt.Id;
        if (changed)
        {
            Close();
            _prompt = prompt;
            _selected = prompt.DefaultIndex;
        }
        // A missing/broken layout should not allocate and throw every frame.
        // The request remains answerable through RC; a new request may retry.
        if (_failedPromptId == prompt.Id) return;
        FVector2D viewport = UWidgetLayoutLibrary.ViewportSize;
        double dpi = Math.Max(0.001, UWidgetLayoutLibrary.ViewportScale);
        double width = viewport.X / dpi, height = viewport.Y / dpi;
        if (width <= 0 || height <= 0) return;
        if (_widget != null && Math.Abs(width - _width) < 2 && Math.Abs(height - _height) < 2) return;
        RemoveWidget();
        try
        {
            if (_template == null && !UProjectFileLibrary.ReadText(
                Path.Combine(UProjectFileLibrary.ProjectDirectory, Layout), out _template))
                throw new FileNotFoundException("Cannot read " + Layout);
            _widget = URuntimeJsonWidgetLibrary.CreateJsonWidget(
                Pal4PromptLayout.Fit(_template!, width, height, prompt.Position), 240)
                ?? throw new InvalidOperationException("Cannot create PAL4 prompt widget.");
            _width = width; _height = height;
            _widget.SetElementText("prompt_heading", prompt.Kind == Pal4PromptKind.Message ? "提示"
                : prompt.Kind == Pal4PromptKind.Confirmation ? "请确认" : "请选择");
            _widget.SetElementText("prompt_question", Pal4DialogMarkup.ToUnrealMarkup(prompt.Text));
            _widget.SetSwitcherPage("prompt_pages", prompt.Kind == Pal4PromptKind.Message
                ? "prompt_message_page" : "prompt_choice_page");
            Refresh();
        }
        catch (Exception error)
        {
            // Keep the script pending and allow RC to answer; never silently
            // pick a branch because rendering failed. Log once per request.
            if (_failedPromptId != prompt.Id)
                UnrealSharp.Log.UnrealLogger.LogError("Pal4", "[pal4] prompt UI unavailable: " + error);
            RemoveWidget();
            _failedPromptId = prompt.Id;
        }
    }

    public string HandleAction(Pal4GameSession game, string action)
    {
        if (_prompt is not { } prompt || game.Prompts.Current?.Id != prompt.Id) return "no-prompt";
        int count = prompt.Choices.Count;
        if (action is "prompt_previous_choice" or "prompt_next_choice")
            _selected = (_selected + (action == "prompt_next_choice" ? 1 : count - 1)) % count;
        else if (action is "prompt_previous_page" or "prompt_next_page")
            _selected = Math.Clamp(_selected + (action == "prompt_next_page"
                ? Pal4PromptLayout.RowsPerPage : -Pal4PromptLayout.RowsPerPage), 0, count - 1);
        else
        {
            int answer = _selected;
            if (action.StartsWith("prompt_choice_", StringComparison.Ordinal) &&
                int.TryParse(action.AsSpan(14), out int row))
            {
                if (row < 0 || row >= Pal4PromptLayout.RowsPerPage) return "bad-choice";
                answer = (_selected / Pal4PromptLayout.RowsPerPage) * Pal4PromptLayout.RowsPerPage + row;
            }
            else if (action == "prompt_cancel")
            {
                if (prompt.Kind == Pal4PromptKind.Selection) return "choice-required";
                answer = prompt.Kind == Pal4PromptKind.Confirmation ? 1 : 0;
            }
            else if (action is not ("prompt_ok" or "prompt_accept")) return "unknown-action";
            return Choose(game, prompt.Id, answer) ? "ok" : "bad-choice";
        }
        Refresh();
        return "ok";
    }

    public bool Choose(Pal4GameSession game, long requestId, int index)
    {
        if (!game.Prompts.Choose(requestId, index)) return false;
        Close();
        return true;
    }

    private void Refresh()
    {
        if (_widget == null || _prompt is not { } prompt) return;
        int first = (_selected / Pal4PromptLayout.RowsPerPage) * Pal4PromptLayout.RowsPerPage;
        for (int row = 0; row < Pal4PromptLayout.RowsPerPage; row++)
        {
            int index = first + row;
            string id = "prompt_choice_" + row;
            _widget.SetElementVisible(id, index < prompt.Choices.Count);
            if (index >= prompt.Choices.Count) continue;
            string text = string.Concat(Pal4DialogMarkup.Parse(prompt.Choices[index]).Select(run => run.Text));
            // Original scripts already include numbering where they need it.
            _widget.SetElementText(id, (index == _selected ? "> " : "   ") + text);
        }
        int pages = (prompt.Choices.Count + Pal4PromptLayout.RowsPerPage - 1) / Pal4PromptLayout.RowsPerPage;
        _widget.SetElementVisible("prompt_previous_page", pages > 1 && first > 0);
        _widget.SetElementVisible("prompt_next_page", pages > 1 && first + Pal4PromptLayout.RowsPerPage < prompt.Choices.Count);
        _widget.SetElementText("prompt_page", pages > 1 ? $"{first / Pal4PromptLayout.RowsPerPage + 1} / {pages}" : "");
    }

    private void RemoveWidget()
    {
        if (_widget != null) URuntimeJsonWidgetLibrary.RemoveJsonWidget(_widget);
        _widget = null;
    }
    private void Close() { RemoveWidget(); _prompt = null; }
    public void Dispose() => Close();
}
