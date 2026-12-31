using System.Numerics;
using Pal5.Runtime;
using PalUiFramework;

namespace Pal5.UI.Frontend;

/// <summary>All projections are in logical canvas units. The renderer owns world projection and safe margins.</summary>
public sealed class BattleHudPresenter
{
    private static readonly UiShortcut[] Shortcuts =
    {
        new(UiKey.Escape, "battle_pause"), new(UiKey.Enter, "battle_resume"),
        new(UiKey.Space, "battle_dodge"), new(UiKey.L, "battle_parry"),
        new(UiKey.K, "battle_skill"), new(UiKey.J, "battle_attack", held: true)
    };

    public static UiPage Open(IPalUi ui) => ui.Open(new UiPageSpec("Pal5BattleHud",
        ui.LoadLayout("Pal5", "Pal5Battle"), UiLayer.Hud, UiInteraction.Overlay, Shortcuts));

    private readonly UiDocument _ui;
    private readonly float _damageMinY;
    private int _heroHp = -1, _enemyHp = -1, _count = -1;
    private BattleFighter? _target, _hero;
    private int _rev = -1;
    private int _seconds = -1;
    private int _stamina = -1, _parryTenths = -1;
    private bool _dodgeReady = true, _parryReady = true;

    public BattleHudPresenter(UiDocument ui, bool touch, float damageMinY)
    {
        _ui = ui;
        _damageMinY = damageMinY;
        Show("keys", !touch);
        foreach (var id in new[] { "result", "actions", "warning", "focus", "damage" }) Show(id, false);
    }

    private void Show(string id, bool visible) => _ui.SetVisible(id, visible);
    private void Text(string id, string text) => _ui.SetText(id, text);
    private void Opacity(string id, float opacity) => _ui.SetOpacity(id, opacity);
    private void Offset(string id, Vector2 offset) =>
        _ui.Set(id, UiChannel.Translation, new UiValue(offset.X, offset.Y));

    public BattleAction Poll(UiActions? keys, out string? menu)
    {
        menu = null;
        BattleAction action = BattleAction.None;
        while (_ui.TryConsumeClick(out var clicked))
        {
            string key = clicked.ToLowerInvariant();
            BattleAction next = key switch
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
        if (keys?.IsActive("battle_pause") == true) menu = "battle_pause";
        if (keys?.IsActive("battle_resume") == true) menu = "battle_resume";
        if (menu != null) return BattleAction.None;
        if (keys?.IsActive("battle_dodge") == true) return BattleAction.Dodge;
        if (keys?.IsActive("battle_parry") == true) return BattleAction.Parry;
        if (keys?.IsActive("battle_skill") == true) action = BattleInput.Prefer(action, BattleAction.Skill);
        if (keys?.IsActive("battle_attack") == true) action = BattleInput.Prefer(action, BattleAction.Attack);
        return action;
    }

    private static string DefenseHint(Pal5Battle battle, BattleFighter enemy)
    {
        bool canRoll = battle.Stamina >= Pal5Battle.DodgeCost;
        if (!enemy.ActiveAttack!.CanParry || !battle.CanParry)
            return canRoll ? "准备闪避" : "耐力不足";
        return canRoll ? "准备卸势、闪避" : "准备卸势";
    }

    public void Draw(Pal5Battle b, bool paused, bool roamEncounter, Vector2? target, Vector2? damagePoint)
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
            Text("battle_leave", b.Practice
                ? (roamEncounter ? "结束战斗" : "结束切磋")
                : b.Defeated && b.Team.Defeat != 0 ? "继续剧情" : "返回游戏列表");
        }
        if (!ReferenceEquals(_hero, b.Hero))
        {
            _hero = b.Hero;
            _heroHp = _seconds = -1;
            Text("keys", $"WASD  移动     J  普攻     K  {_hero.SkillName}     空格  闪避     L  卸势");
        }
        if (_heroHp != b.Hero.Health)
        {
            _heroHp = b.Hero.Health;
            Text("hero", $"{b.Hero.Name}  {_heroHp}/{b.Hero.MaxHealth}" +
                         (b.Reserves > 0 ? $"  后备 {b.Reserves}" : string.Empty));
            _ui.SetProgress("hp", (float)_heroHp / b.Hero.MaxHealth);
        }
        if (_enemyHp != b.Target.Health || !ReferenceEquals(_target, b.Target) || _count != b.Remaining)
        {
            _target = b.Target;
            _enemyHp = _target.Health;
            _count = b.Remaining;
            Text("target", $"{_target.Name}  {_enemyHp}/{_target.MaxHealth}" +
                           (_count > 1 ? $"  余 {_count}" : string.Empty));
            _ui.SetProgress("enemy_hp", (float)_enemyHp / _target.MaxHealth);
        }
        Show("skill_refresh", b.SkillRefreshed);
        Show("boss_notice", !modal && b.CanAct && (b.BossRefreshed || b.Target.Enraged));
        if (b.BossRefreshed) Text("boss_notice", b.Threat?.Phase == BattlePhase.Yellow ? "黄招重置" : "重击重置");
        else if (b.Target.Enraged) Text("boss_notice", "强攻");
        Show("focus", target != null && b.CanAct && !paused);
        if (target is { } focusPoint) Offset("focus", focusPoint);
        if (b.Threat is { } enemy && !modal)
        {
            string bar = enemy.Phase switch
            {
                BattlePhase.Red => "red",
                BattlePhase.Yellow => "yellow",
                _ => "white"
            };
            Show("warning", true);
            Show("white", bar == "white");
            Show("red", bar == "red");
            Show("yellow", bar == "yellow");
            Text("react", b.Defense == BattleAction.None ? DefenseHint(b, enemy) : string.Empty);
            _ui.SetProgress(bar, enemy.Warning);
        }
        else Show("warning", false);
        Show("damage", damagePoint != null && !paused);
        if (damagePoint is { } hit)
        {
            Text("damage", $"-{b.DamageTaken}");
            float y = MathF.Max(_damageMinY, hit.Y - 104f * b.DamageAge);
            Offset("damage", new Vector2(hit.X, y));
            Opacity("damage", Math.Clamp((.8f - b.DamageAge) * 3f, 0f, 1f));
        }
        int seconds = (int)MathF.Ceiling(b.SkillCooldown);
        if (_seconds != seconds)
        {
            _seconds = seconds;
            Text("battle_skill", seconds == 0 ? b.Hero.SkillName : $"{b.Hero.SkillName} {seconds}");
            Opacity("battle_skill", seconds == 0 ? 1f : .50f);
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
                BattleEvent.Hurt when b.Miss == DefenseMiss.Early =>
                    b.Defense == BattleAction.Parry ? "卸势过早" : "闪避过早",
                BattleEvent.Hurt when b.Miss == DefenseMiss.Late =>
                    b.Defense == BattleAction.Parry ? "卸势过晚" : "闪避过晚",
                BattleEvent.Won => "胜利",
                BattleEvent.Escaped => "脱离战斗",
                BattleEvent.Skill => b.Hero.SkillName,
                BattleEvent.Relay => $"{b.Hero.Name} · 接战",
                BattleEvent.Exhausted => "耐力不足",
                _ => string.Empty
            });
        }
        Show("feedback", !modal && (b.Won || b.FeedbackTime < .56f));
        if (b.Won || b.FeedbackTime < .56f)
            Opacity("feedback", b.Won ? 1f : Math.Clamp((.56f - b.FeedbackTime) * 5f, 0f, 1f));
        if (_stamina != b.Stamina)
        {
            _stamina = b.Stamina;
            Text("stamina_value", $"耐力 {_stamina}");
            _ui.SetProgress("stamina", (float)_stamina / Pal5Battle.MaxStamina);
        }
        if (_dodgeReady != (b.Stamina >= Pal5Battle.DodgeCost))
        {
            _dodgeReady = b.Stamina >= Pal5Battle.DodgeCost;
            Opacity("battle_dodge", _dodgeReady ? 1f : .55f);
        }
        int tenths = (int)MathF.Ceiling(b.ParryCooldown * 10f - .0001f);
        if (_parryTenths != tenths)
        {
            _parryTenths = tenths;
            Text("battle_parry", tenths == 0 ? "卸势" : $"卸势 {tenths / 10f:F1}");
        }
        if (_parryReady != b.CanParry)
        {
            _parryReady = b.CanParry;
            Opacity("battle_parry", _parryReady ? 1f : .55f);
        }
    }

    public void ShowFailure()
    {
        // Ignore queued combat actions and projected markers from the interrupted frame.
        _ui.ClearClicks();
        Show("focus", false);
        Show("damage", false);
        Show("boss_notice", false);
        Show("skill_refresh", false);
        Show("actions", false);
        Show("warning", false);
        Show("battle_pause", false);
        Show("result", true);
        Text("result_text", "战斗资源加载失败");
        Text("battle_resume", "跳过本场");
        Text("battle_leave", "返回游戏列表");
    }
}
