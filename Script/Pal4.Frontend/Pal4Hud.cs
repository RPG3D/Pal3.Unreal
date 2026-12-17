using Pal4.Core.Game;
using Pal4.Core.UI;
using UnrealSharp.CoreUObject;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.UMG;

namespace ManagedSharpDemo;

/// <summary>Compact story label, original mission objective and item rewards.</summary>
internal sealed class Pal4Hud : IDisposable
{
    private readonly Task<Pal4GameText> _text;
    private readonly Queue<(int Id, int Count)> _rewards = new();
    private readonly HudTips _tips = new();
    private readonly URuntimeJsonWidget? _widget;
    private (uint Progress, string? Scene, string? Block)? _shown;
    private bool _hidden;
    private string _objective = "";
    private bool _loaded;
    public string Hint { get; private set; } = "";

    public Pal4Hud(string dataRoot)
    {
        _text = Task.Run(() =>
        {
            try { return Pal4GameText.Load(dataRoot); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
            {
                UnrealSharp.Log.UnrealLogger.LogWarning("Pal4", $"[pal4] cannot load HUD text: {error.Message}");
                return new Pal4GameText();
            }
        });
        try
        {
            _widget = URuntimeJsonWidgetLibrary.CreateJsonWidgetFromFile("Script/Pal4.Frontend/Layouts/Pal4StoryHud.json", 85, false);
            if (Pal4TouchButtons.IsSupported)
            {
                _widget?.SetElementRenderTranslation("story_progress", new FVector2D(-150, 0));
                _widget?.SetElementRenderTranslation("task_hint", new FVector2D(-150, 0));
            }
        }
        catch (Exception error)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal4", $"[pal4] story HUD unavailable: {error.Message}");
        }
    }

    public void ShowTip(string message) => _tips.Enqueue(Pal4DialogMarkup.ToUnrealMarkup(message));

    public void ShowReward(int item, int count) => _rewards.Enqueue((item, count));

    public void Tick(Pal4GameSession game, float dt, bool hidden)
    {
        var text = _text.IsCompletedSuccessfully ? _text.Result : null;
        if (text != null)
        {
            while (_rewards.TryDequeue(out var reward))
            {
                string name = text.Names.TryGetValue(reward.Id, out var itemName) ? itemName : $"道具 {reward.Id}";
                string message = text.RewardTemplate.Replace("%s", name).Replace("%d", reward.Count.ToString());
                ShowTip(message);
            }
        }
        _tips.Tick(dt, hidden);
        if (_widget == null) return;
        if (hidden != _hidden)
        {
            _hidden = hidden;
            _widget.Visibility = hidden ? ESlateVisibility.Collapsed : ESlateVisibility.HitTestInvisible;
        }
        if (hidden) return;

        uint progress = game.StoryProgress;
        var key = (progress, game.Scene, game.Block);
        if (_shown != key || _loaded != (text != null))
        {
            _shown = key;
            _loaded = text != null;
            _objective = text?.MainQuestHint(progress) ?? "";
            string label = Pal4StoryProgress.Describe(progress, game.Scene, game.Block);
            _widget.SetElementText("story_progress", label.Length == 0 ? "" : "剧情 · " + label);
        }
        string hint = game.CanWalk && !_tips.Visible ? _objective : "";
        if (hint == Hint) return;
        Hint = hint;
        _widget.SetElementText("task_hint", hint);
    }

    public void Dispose()
    {
        if (_widget != null) URuntimeJsonWidgetLibrary.RemoveJsonWidget(_widget);
        _tips.Dispose();
        _rewards.Clear();
    }
}
