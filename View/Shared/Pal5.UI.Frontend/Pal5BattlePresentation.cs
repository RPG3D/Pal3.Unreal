using System.Numerics;
using Pal5.Runtime;

namespace Pal5.UI.Frontend;

/// <summary>One presentation clock per battle. Engines project the markers and play the cues.</summary>
public sealed class Pal5BattlePresentation
{
    private BattleFighter? _threat;
    private int _revision;
    private float _hitStop;

    public static int Music(Pal5Battle battle) => battle.Team.Boss ? 108 : 101;
    public static Vector3 TargetPoint(Pal5Battle b) => b.Target.Pose.Position + Vector3.UnitY * (38 + b.Target.Radius);
    public static Vector3? DamagePoint(Pal5Battle b) => b.DamageTaken > 0 && b.DamageAge < .8f
        ? b.Hero.Pose.Position + Vector3.UnitY * 44 : null;

    public void Reset(Pal5Battle? battle = null)
    {
        _threat = null;
        _revision = battle?.Revision ?? 0;
        _hitStop = 0;
    }

    public float SimulationDelta(float dt)
    {
        _hitStop = Math.Max(0, _hitStop - dt);
        return _hitStop > 0 ? dt * .1f : dt;
    }

    public (int Warning, int Action) ReadCues(Pal5Battle b)
    {
        int warning = 0;
        if (!ReferenceEquals(_threat, b.Threat))
        {
            _threat = b.Threat;
            if (_threat != null) warning = _threat.Phase == BattlePhase.Yellow ? 1206 : 1203;
        }
        if (_revision == b.Revision) return (warning, 0);
        _revision = b.Revision;
        _hitStop = b.Feedback switch
        {
            BattleEvent.Deflected => .088f,
            BattleEvent.Hit or BattleEvent.Hurt or BattleEvent.Won => .048f,
            _ => 0
        };
        int sound = b.Feedback switch
        {
            BattleEvent.Swing => 504,
            BattleEvent.Skill => 518,
            BattleEvent.Dodge => 510,
            BattleEvent.Parry => 511,
            BattleEvent.Whiff => 596,
            BattleEvent.Deflected => 595,
            BattleEvent.Evaded => 597,
            BattleEvent.Hit or BattleEvent.Won => 501,
            BattleEvent.Hurt or BattleEvent.Lost => b.Defense == BattleAction.None ? 514 : 596,
            _ => 0
        };
        return (warning, sound);
    }

    /// <returns>True when the host should return to its launcher.</returns>
    public bool HandleMenu(Pal5StoryController story, string action, ref bool paused)
    {
        if (story.Battle is not { } b) return false;
        switch (action)
        {
            case "battle_pause" when !b.Over:
                paused = !paused;
                break;
            case "battle_resume":
                if (b.Defeated) { b.Reset(); Reset(b); }
                paused = false;
                break;
            case "battle_leave" when paused || b.Defeated:
                return !story.LeaveBattle();
        }
        return false;
    }
}
