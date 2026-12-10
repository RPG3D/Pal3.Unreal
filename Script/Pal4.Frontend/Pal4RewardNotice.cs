using Pal4.Core.Game;
using Pal4.Core.UI;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.UMG;

namespace ManagedSharpDemo;

internal sealed class Pal4RewardNotice : IDisposable
{
    private const string Layout = """
        { "root": { "type": "canvas", "children": [
          { "type": "richtext", "id": "reward", "anchor": "top_center",
            "position": [0, 70], "size": [900, 80], "fontSize": 28,
            "align": "center", "color": [0.98, 1, 0.85, 1],
            "shadowOffset": [2, 2], "shadowColor": [0, 0, 0, 0.9] }
        ] } }
        """;

    private readonly Task<Pal4ItemNames.Catalog> _names;
    private readonly Queue<(int Id, int Count)> _pending = new();
    private URuntimeJsonWidget? _widget;
    private float _remaining;

    public Pal4RewardNotice(string dataRoot)
    {
        _names = Task.Run(() =>
        {
            try { return Pal4ItemNames.Load(dataRoot); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                UnrealSharp.Log.UnrealLogger.LogWarning("Pal4", $"[pal4] cannot load item names: {error.Message}");
                return new Pal4ItemNames.Catalog(new Dictionary<int, string>(), "获得 %s × %d");
            }
        });
    }

    public void Show(int item, int count) => _pending.Enqueue((item, count));

    public void Tick(float deltaTime)
    {
        if (_remaining > 0)
        {
            _remaining = Math.Max(0, _remaining - deltaTime);
            if (_remaining == 0 && _widget != null) _widget.Visibility = ESlateVisibility.Collapsed;
        }
        if (_remaining == 0 && _pending.Count > 0 && _names.IsCompleted)
        {
            var catalog = _names.GetAwaiter().GetResult();
            var reward = _pending.Dequeue();
            string name = catalog.Names.TryGetValue(reward.Id, out string? itemName) ? itemName : $"道具 {reward.Id}";
            string text = catalog.RewardTemplate.Replace("%s", name).Replace("%d", reward.Count.ToString());
            _widget ??= URuntimeJsonWidgetLibrary.CreatePassiveJsonWidget(Layout, 90);
            if (_widget != null)
            {
                _widget.SetElementText("reward", Pal4DialogMarkup.ToUnrealMarkup(text));
                _widget.Visibility = ESlateVisibility.SelfHitTestInvisible;
                _remaining = 2.5f;
            }
        }
    }

    public void Dispose()
    {
        if (_widget != null) URuntimeJsonWidgetLibrary.RemoveJsonWidget(_widget);
        _widget = null;
        _pending.Clear();
    }
}
