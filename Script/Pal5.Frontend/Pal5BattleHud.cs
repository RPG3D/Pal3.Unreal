using System.Numerics;
using Pal5.Runtime;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.InputCore;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.UMG;

namespace ManagedSharpDemo;

internal sealed class Pal5BattleHud : IDisposable
{
    private readonly URuntimeJsonWidget _widget;
    private readonly Dictionary<string, string> _labels = new();
    private readonly Dictionary<string, bool> _visibility = new();
    private int _heroHp = -1, _enemyHp = -1, _count = -1;
    private BattleFighter? _target;
    private int _rev = -1;
    private int _seconds = -1;
    private bool _dodgeReady = true, _parryReady = true;

    public Pal5BattleHud()
    {
        _widget = URuntimeJsonWidgetLibrary.CreateJsonWidgetFromFile(
            "Script/Pal5.Frontend/Layouts/Pal5Battle.json", 131, true)
            ?? throw new InvalidOperationException("Cannot create Pal5Battle.json");
        Show("keys", !PalTouchStick.IsSupported);
    }

    public BattleAction Poll(APlayerController? pc, out string? menu)
    {
        menu = null;
        if (_widget.ConsumeClickedButton(out var id))
        {
            switch (id.ToString().ToLowerInvariant())
            {
                case "battle_attack": return BattleAction.Attack;
                case "battle_skill": return BattleAction.Skill;
                case "battle_parry": return BattleAction.Parry;
                case "battle_dodge": return BattleAction.Dodge;
                default: menu = id.ToString().ToLowerInvariant(); break;
            }
        }
        if (pc == null) return BattleAction.None;
        if (pc.WasInputKeyJustPressed(Keys.Escape)) menu = "battle_pause";
        if (pc.WasInputKeyJustPressed(Keys.Enter)) menu = "battle_resume";
        if (pc.WasInputKeyJustPressed(Keys.SpaceBar)) return BattleAction.Dodge;
        if (pc.WasInputKeyJustPressed(Keys.L)) return BattleAction.Parry;
        if (pc.WasInputKeyJustPressed(Keys.K)) return BattleAction.Skill;
        if (pc.IsInputKeyDown(Keys.J)) return BattleAction.Attack;
        return BattleAction.None;
    }

    private void Show(string id, bool visible)
    {
        if (_visibility.TryGetValue(id, out bool old) && old == visible) return;
        _visibility[id] = visible;
        _widget.SetElementVisible(id, visible);
    }

    private void Text(string id, string label)
    {
        if (_labels.GetValueOrDefault(id) == label) return;
        _labels[id] = label;
        _widget.SetElementText(id, label);
    }

    public void Draw(Pal5Battle b, bool paused, Vector2? target)
    {
        bool modal = paused || b.Hero.Dead;
        Show("result", modal);
        Show("actions", !modal && !b.Won);
        Show("battle_pause", !modal && !b.Won);
        if (modal)
        {
            Text("result_text", paused ? "战斗暂停" : "落败");
            Text("battle_resume", paused ? "继续" : "重新挑战");
            Text("battle_leave", b.Practice ? "结束切磋" :
                b.Hero.Dead && b.Team.Defeat != 0 ? "继续剧情" : "返回游戏列表");
        }
        if (_heroHp != b.Hero.Health)
        {
            _heroHp = b.Hero.Health;
            Text("hero", $"{b.Hero.Name}     {_heroHp} / {b.Hero.MaxHealth}");
            _widget.SetElementProgress("hp", (float)_heroHp / b.Hero.MaxHealth);
        }
        if (_enemyHp != b.Target.Health || _target != b.Target || _count != b.Remaining)
        {
            _target = b.Target;
            _enemyHp = _target.Health;
            _count = b.Remaining;
            Text("target", $"{_target.Name}    {_enemyHp} / {_target.MaxHealth}" + (_count > 1 ? $"    余 {_count}" : ""));
            _widget.SetElementProgress("enemy_hp", (float)_enemyHp / _target.MaxHealth);
        }
        Show("focus", target != null && !b.Over && !paused);
        if (target is { } p)
        {
            double dpi = Math.Max(.001, UWidgetLayoutLibrary.ViewportScale);
            _widget.SetElementRenderTranslation("focus", new FVector2D(p.X / dpi, p.Y / dpi));
        }
        if (b.Threat is { } enemy && !modal)
        {
            Show("warning", true);
            Show("white", enemy.Phase == BattlePhase.White);
            Show("red", enemy.Phase == BattlePhase.Red);
            Show("yellow", enemy.Phase == BattlePhase.Yellow);
            _widget.SetElementProgress("windup", enemy.Warning);
        }
        else Show("warning", false);

        int seconds = (int)Math.Ceiling(b.SkillCooldown);
        if (_seconds != seconds)
        {
            _seconds = seconds;
            Text("battle_skill", seconds == 0 ? "回风斩" : $"回风斩 {seconds}");
            _widget.SetElementRenderOpacity("battle_skill", seconds == 0 ? 1 : .50f);
        }
        if (_rev != b.Revision)
        {
            _rev = b.Revision;
            Text("feedback", b.Feedback switch
            {
                BattleEvent.Deflected => "卸势 · 破绽",
                BattleEvent.Evaded => "闪避",
                BattleEvent.Hit => b.Amount.ToString(),
                BattleEvent.Hurt => $"-{b.Amount}",
                BattleEvent.Won => "胜利",
                BattleEvent.Skill => "回风斩",
                _ => ""
            });
        }
        Show("feedback", !modal && (b.Won || b.FeedbackTime < .56f));
        if (b.Won || b.FeedbackTime < .56f)
            _widget.SetElementRenderOpacity("feedback", b.Won ? 1 : Math.Clamp((.56f - b.FeedbackTime) * 5, 0, 1));
        if (_dodgeReady != (b.DodgeCooldown <= 0))
        {
            _dodgeReady = b.DodgeCooldown <= 0;
            _widget.SetElementRenderOpacity("battle_dodge", _dodgeReady ? 1 : .55f);
        }
        if (_parryReady != (b.ParryCooldown <= 0))
        {
            _parryReady = b.ParryCooldown <= 0;
            _widget.SetElementRenderOpacity("battle_parry", _parryReady ? 1 : .55f);
        }
    }

    public void ShowFailure()
    {
        Show("actions", false);
        Show("warning", false);
        Show("battle_pause", false);
        Show("result", true);
        Text("result_text", "战斗资源加载失败");
        Text("battle_resume", "跳过本场");
        Text("battle_leave", "返回游戏列表");
    }

    public void Dispose() => URuntimeJsonWidgetLibrary.RemoveJsonWidget(_widget);
}
