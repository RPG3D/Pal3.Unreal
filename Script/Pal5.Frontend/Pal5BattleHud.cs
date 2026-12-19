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
    private BattleFighter? _target, _hero;
    private int _rev = -1;
    private int _seconds = -1;
    private int _stamina = -1, _parryTenths = -1;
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
        var action = BattleAction.None;
        // Reduce every click before advancing a frame. Never leave a second tap
        // queued across a pause, retry or change of actor.
        while (_widget.ConsumeClickedButton(out var id))
        {
            string key = id.ToString().ToLowerInvariant();
            var next = key switch
            {
                "battle_attack" => BattleAction.Attack,
                "battle_skill" => BattleAction.Skill,
                "battle_parry" => BattleAction.Parry,
                "battle_dodge" => BattleAction.Dodge,
                _ => BattleAction.None
            };
            if (next == BattleAction.None) menu ??= key;
            else action = BattleInput.Prefer(action, next);
        }
        if (menu != null) return BattleAction.None;
        if (pc == null) return action;
        if (pc.WasInputKeyJustPressed(Keys.Escape)) menu = "battle_pause";
        if (pc.WasInputKeyJustPressed(Keys.Enter)) menu = "battle_resume";
        if (menu != null) return BattleAction.None;
        if (pc.WasInputKeyJustPressed(Keys.SpaceBar)) return BattleAction.Dodge;
        if (pc.WasInputKeyJustPressed(Keys.L)) return BattleAction.Parry;
        if (pc.WasInputKeyJustPressed(Keys.K)) return BattleInput.Prefer(action, BattleAction.Skill);
        if (pc.IsInputKeyDown(Keys.J)) return BattleInput.Prefer(action, BattleAction.Attack);
        return action;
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

    private static string DefenseHint(Pal5Battle battle, BattleFighter enemy)
    {
        if (battle.Defense != BattleAction.None && battle.Miss == DefenseMiss.None)
            return battle.Defense == BattleAction.Parry ? "卸势" : "闪避";
        bool canRoll = battle.Stamina >= Pal5Battle.DodgeCost;
        if (!enemy.ActiveAttack!.CanParry) return canRoll ? "黄招 · 立即闪避" : "黄招 · 耐力不足";
        if (!battle.CanParry) return canRoll ? "立即闪避" : "耐力不足";
        return canRoll ? "现在卸势或闪避" : "立即卸势";
    }

    public void Draw(Pal5Battle b, bool paused, Vector2? target, Vector2? damagePoint)
    {
        bool modal = paused || b.Defeated;
        Show("result", modal);
        Show("actions", !paused && b.CanAct);
        Text("battle_attack", b.CanPursue ? "追击" : "普攻");
        Show("battle_pause", !modal && !b.Over);
        if (modal)
        {
            Text("result_text", paused ? "战斗暂停" : "落败");
            Text("battle_resume", paused ? "继续" : "重新挑战");
            Text("battle_leave", b.Practice ? "结束切磋" :
                b.Defeated && b.Team.Defeat != 0 ? "继续剧情" : "返回游戏列表");
        }
        if (_hero != b.Hero)
        {
            _hero = b.Hero;
            _heroHp = _seconds = -1;
            Text("keys", $"WASD  移动     J  普攻     K  {_hero.SkillName}     空格  闪避     L  卸势");
        }
        if (_heroHp != b.Hero.Health)
        {
            _heroHp = b.Hero.Health;
            Text("hero", $"{b.Hero.Name}  {_heroHp}/{b.Hero.MaxHealth}" + (b.Reserves > 0 ? $"  后备 {b.Reserves}" : ""));
            _widget.SetElementProgress("hp", (float)_heroHp / b.Hero.MaxHealth);
        }
        if (_enemyHp != b.Target.Health || _target != b.Target || _count != b.Remaining)
        {
            _target = b.Target;
            _enemyHp = _target.Health;
            _count = b.Remaining;
            Text("target", $"{_target.Name}  {_enemyHp}/{_target.MaxHealth}" + (_count > 1 ? $"  余 {_count}" : ""));
            _widget.SetElementProgress("enemy_hp", (float)_enemyHp / _target.MaxHealth);
        }
        Show("skill_refresh", b.SkillRefreshed);
        Show("boss_notice", !modal && b.CanAct && (b.BossRefreshed || b.Target.Enraged));
        if (b.BossRefreshed) Text("boss_notice", b.Threat?.Phase == BattlePhase.Yellow ? "黄招重置" : "重击重置");
        else if (b.Target.Enraged) Text("boss_notice", "强攻");
        Show("focus", target != null && b.CanAct && !paused);
        if (target is { } p)
        {
            double dpi = Math.Max(.001, UWidgetLayoutLibrary.ViewportScale);
            _widget.SetElementRenderTranslation("focus", new FVector2D(p.X / dpi, p.Y / dpi));
        }
        if (b.Threat is { } enemy && !modal)
        {
            bool ready = enemy.DefenseWindow;
            Show("warning", true);
            Show("white", !ready && enemy.Phase == BattlePhase.White);
            Show("red", !ready && enemy.Phase == BattlePhase.Red);
            Show("yellow", !ready && enemy.Phase == BattlePhase.Yellow);
            Show("window_glow", ready);
            Show("react", ready);
            if (ready) Text("react", DefenseHint(b, enemy));
            _widget.SetElementProgress("windup", enemy.Warning);
            _widget.SetElementRenderTranslation("windup_head", new FVector2D(440 * enemy.Warning, 0));
        }
        else Show("warning", false);
        Show("damage", damagePoint != null && !paused);
        if (damagePoint is { } hit)
        {
            double dpi = Math.Max(.001, UWidgetLayoutLibrary.ViewportScale);
            Text("damage", $"-{b.DamageTaken}");
            // Keep the number below the feedback line when the camera arm retracts.
            double y = Math.Max(370, hit.Y / dpi - 104 * b.DamageAge);
            _widget.SetElementRenderTranslation("damage", new FVector2D(hit.X / dpi - 54, y));
            _widget.SetElementRenderOpacity("damage", Math.Clamp((.8f - b.DamageAge) * 3, 0, 1));
        }

        int seconds = (int)Math.Ceiling(b.SkillCooldown);
        if (_seconds != seconds)
        {
            _seconds = seconds;
            Text("battle_skill", seconds == 0 ? b.Hero.SkillName : $"{b.Hero.SkillName} {seconds}");
            _widget.SetElementRenderOpacity("battle_skill", seconds == 0 ? 1 : .50f);
        }
        if (_rev != b.Revision)
        {
            _rev = b.Revision;
            Text("feedback", b.Feedback switch
            {
                BattleEvent.Deflected => "卸势成功 · 破绽",
                BattleEvent.Evaded => "闪避成功 · 追击",
                BattleEvent.Hit => b.Amount.ToString(),
                BattleEvent.Whiff => "卸势落空",
                BattleEvent.Hurt when b.Miss == DefenseMiss.Unparryable => "黄招不可卸势",
                BattleEvent.Hurt when b.Miss == DefenseMiss.Early => b.Defense == BattleAction.Parry ? "卸势过早" : "闪避过早",
                BattleEvent.Hurt when b.Miss == DefenseMiss.Late => b.Defense == BattleAction.Parry ? "卸势过晚" : "闪避过晚",
                BattleEvent.Won => "胜利",
                BattleEvent.Escaped => "脱离战斗",
                BattleEvent.Skill => b.Hero.SkillName,
                BattleEvent.Relay => $"{b.Hero.Name} · 接战",
                BattleEvent.Exhausted => "耐力不足",
                _ => ""
            });
        }
        Show("feedback", !modal && (b.Won || b.FeedbackTime < .56f));
        if (b.Won || b.FeedbackTime < .56f)
            _widget.SetElementRenderOpacity("feedback", b.Won ? 1 : Math.Clamp((.56f - b.FeedbackTime) * 5, 0, 1));
        if (_stamina != b.Stamina)
        {
            _stamina = b.Stamina;
            Text("stamina_value", $"耐力 {_stamina}");
            _widget.SetElementProgress("stamina", (float)_stamina / Pal5Battle.MaxStamina);
        }
        if (_dodgeReady != (b.Stamina >= Pal5Battle.DodgeCost))
        {
            _dodgeReady = b.Stamina >= Pal5Battle.DodgeCost;
            _widget.SetElementRenderOpacity("battle_dodge", _dodgeReady ? 1 : .55f);
        }
        int tenths = (int)Math.Ceiling(b.ParryCooldown * 10 - .0001f);
        if (_parryTenths != tenths)
        {
            _parryTenths = tenths;
            Text("battle_parry", tenths == 0 ? "卸势" : $"卸势 {tenths / 10f:F1}");
        }
        if (_parryReady != b.CanParry)
        {
            _parryReady = b.CanParry;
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
