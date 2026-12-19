using System.Numerics;
using Pal5.Core.Game;
using Pal5.Runtime;
using UnrealSharp.Engine;
using UnrealSharp.InputCore;
using UnrealSharp.Log;
using UnrealSharp.UMG;

namespace ManagedSharpDemo;

public partial class APal5Driver
{
    private readonly Dictionary<int, ActorEntry> _fighters = new();
    private Pal5BattleHud? _battleHud;
    private Pal5BattleFx? _battleFx;
    private bool _battlePaused, _battleUnavailable;
    private BattleAction _remoteAction;
    private int _battleRevision;
    private BattleFighter? _warned;
    private float _hitStop;

    // Suspends the UE presentation of the Lua cast. Keep the actual views and
    // their caches alive: Lua can refer to the same handles after the fight.
    private void EnterBattle(Pal5Battle b)
    {
        _battleHud = new Pal5BattleHud();
        _battlePaused = false;
        _battleUnavailable = false;
        _remoteSeconds = 0;
        _manualRoad = false;
        _hitStop = 0;
        _battleRevision = b.Revision;
        _warned = null;
        _dialogWidget?.Clear();
        _shownDialogRevision = -1;
        _mapNameEffect?.Dispose();
        _mapNameEffect = null;
        _cameraSeEffect?.Dispose();
        _cameraSeEffect = null;
        _effects?.HideAll();
        _hud?.SetVisible(false);
        _filterWidget?.SetElementVisible("filter", false);
        UpdateFade("fade", 0, ref _blackOpacity);
        UpdateFade("fade_white", 0, ref _whiteOpacity);
        _sceneView?.ResetCameraArm();
        foreach (var entry in _npcViews.Values) entry.View.SetVisible(false);
        foreach (var entry in _playerViews.Values) entry.View.SetVisible(false);
        _audio?.StopLoop();
        _audio?.StopVoice();
        _audio?.PlayMusic(b.Team.Boss ? 108 : 101, 75);
        UnrealLogger.Log("Pal5", $"[combat] begin team={b.Team.Id} practice={b.Practice} field={b.FieldMonster?.Handle} actors={b.Poses.Count}");
    }

    private void ReleaseBattleView(bool resume = true)
    {
        if (_battleHud == null) return;
        _battleHud.Dispose();
        _battleHud = null;
        _battleFx?.Dispose();
        _battleFx = null;
        foreach (var entry in _fighters.Values) entry.Dispose();
        _fighters.Clear();
        _warned = null;
        _remoteAction = BattleAction.None;
        _remoteSeconds = 0;
        _battlePaused = false;
        if (!resume) return;
        _sceneView?.ResetCameraArm();
        if (UGameplayStatics.GetPlayerController(0) is { } pc) _stick.Tick(pc, false, false);
        _hud?.SetVisible(true);
        if (_shownFilterId > 0 && _filterTexture != null) _filterWidget?.SetElementVisible("filter", true);
        if (_context != null) _audio?.PlayMusic(_context.MusicId, _context.MusicVolume);
        UnrealLogger.Log("Pal5", "[combat] release");
    }

    private bool TickBattle(float dt)
    {
        if (_story?.Battle is not { } b || _sceneLoading || _dismissSceneCover ||
            _context!.SceneVersion != _shownSceneVersion) return false;
        try
        {
            bool opening = _battleHud == null;
            if (opening) EnterBattle(b);
            var pc = UGameplayStatics.GetPlayerController(0);
            var action = _battleHud!.Poll(pc, out string? button);
            if (_battleUnavailable)
            {
                if (button == "battle_resume") _story.LeaveBattle(skip: true);
                else if (button == "battle_leave") _returnToLauncher = true;
                return true;
            }
            if (button != null) BattleMenu(b, button);
            if (_story.Battle == null) return true;
            if (!opening && _remoteAction != BattleAction.None)
            {
                action = BattleInput.Prefer(action, _remoteAction);
                _remoteAction = BattleAction.None;
            }
            bool enabled = !_battlePaused && b.CanAct;
            Vector2 axis = pc == null ? default : _stick.Tick(pc, enabled, false).Movement;
            if (enabled && pc != null)
            {
                axis.X += (pc.IsInputKeyDown(Keys.D) ? 1 : 0) - (pc.IsInputKeyDown(Keys.A) ? 1 : 0);
                axis.Y += (pc.IsInputKeyDown(Keys.W) ? 1 : 0) - (pc.IsInputKeyDown(Keys.S) ? 1 : 0);
                if (_remoteSeconds > 0)
                {
                    axis = _remoteMove;
                    _remoteSeconds -= dt;
                }
            }
            if (!opening && !_battlePaused)
            {
                _hitStop = Math.Max(0, _hitStop - dt);
                _story.UpdateBattle(_hitStop > 0 ? dt * .1f : dt, new(axis, action));
            }
            if (_story.Battle == null) return true;
            _actorStats = default;
            SyncViews(b.Poses, _fighters);
            if (_fighters.Count != b.Poses.Count)
                throw new InvalidDataException("Missing combat model");
            if (opening)
            {
                try { _battleFx = new Pal5BattleFx(this, _textures!, _data!); }
                catch (Exception ex) { UnrealLogger.LogWarning("Pal5", $"[combat] effects unavailable: {ex.Message}"); }
            }
            if (_warned != b.Threat)
            {
                _warned = b.Threat;
                if (_warned != null) _audio?.PlaySound(_warned.Phase == BattlePhase.Yellow ? 1206 : 1203, 76);
            }
            if (_battleRevision != b.Revision)
            {
                _battleRevision = b.Revision;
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
                if (sound != 0) _audio?.PlaySound(sound, 82);
                _hitStop = b.Feedback switch
                {
                    BattleEvent.Deflected => .088f,
                    BattleEvent.Hit or BattleEvent.Hurt or BattleEvent.Won => .048f,
                    _ => 0
                };
            }
            _audio?.Tick(dt);
            UpdateCamera(_battlePaused ? 0 : dt);
            _battleFx?.Update(b);
            var target = b.Target.Pose.Position + Vector3.UnitY * (38 + b.Target.Radius);
            var damage = pc != null && b.DamageTaken > 0 && b.DamageAge < .8f
                ? ProjectNpc(pc, b.Hero.Pose.Position + Vector3.UnitY * 44) : null;
            _battleHud.Draw(b, _battlePaused, pc == null ? null : ProjectNpc(pc, target), damage);
        }
        catch (Exception error)
        {
            UnrealLogger.LogError("Pal5", $"[combat] cannot present battle {b.Team.Id}: {error}");
            // A missing mesh must not silently award a story victory.
            if (b.Practice) _story.LeaveBattle();
            else if (_battleHud != null)
            {
                _battleUnavailable = true;
                _battleHud.ShowFailure();
            }
            else _returnToLauncher = true;
        }
        finally
        {
            if (_story.Battle == null) ReleaseBattleView();
        }
        return true;
    }

    private (Vector3 Eye, Vector3 Look) BattleCamera(Pal5Battle b, float dt)
    {
        var hero = b.Hero.Pose.Position;
        var (eye, look) = b.CameraPose();
        var scene = _context!.Scene!;
        if (_avoidObstacles) _sceneView?.ResolveCamera(hero, scene, dt, ref eye, ref look);
        if (b.FeedbackTime < .14f && b.Feedback is BattleEvent.Hurt or BattleEvent.Deflected or BattleEvent.Hit)
            eye.Y += MathF.Sin(b.FeedbackTime * 95) * (1 - b.FeedbackTime / .14f) * 2;
        return (eye, look);
    }

    private void BattleMenu(Pal5Battle b, string button)
    {
        if (button == "battle_pause" && !b.Over) _battlePaused = !_battlePaused;
        else if (button == "battle_resume")
        {
            if (b.Defeated) b.Reset();
            _battlePaused = false;
        }
        else if (button == "battle_leave" && (_battlePaused || b.Defeated))
        {
            if (!_story!.LeaveBattle()) _returnToLauncher = true;
        }
    }

    // GameHost RC and the mobile file client feed the same action queue as the HUD.
    private string BattleCommand(string argument)
    {
        string[] p = argument.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (_story == null) return "unavailable";
        string op = p.FirstOrDefault() ?? "status";
        if (op == "roam")
        {
            var mobs = _story.Context.Npcs.Values.Where(n => n.Roamer != null);
            if (p.Length > 1)
            {
                if (!int.TryParse(p[1], out int handle)) return "usage: combat roam [handle]";
                mobs = mobs.Where(n => n.Handle == handle);
            }
            return string.Join("\n", mobs.OrderBy(n => n.Handle).Select(n =>
            {
                var m = n.Roamer!;
                string mode = m.RespawnIn > 0 ? "Respawn" :
                    m.Mode == Pal5RoamMode.Idle && n.PatrolPoints?.Count > 0 && n.IsMoving ? "Patrol" : m.Mode.ToString();
                return FormattableString.Invariant($"handle={n.Handle} template={n.NpcId} model={n.ModelId} pos={n.Position.X:F1},{n.Position.Z:F1} mode={mode} patrol={n.PatrolPoints?.Count ?? 0} anim={n.Animation} visible={n.Visible} respawn={m.RespawnIn:F1} view={_npcViews.ContainsKey(n.Handle)}");
            }));
        }
        if (op == "start")
        {
            if (!CanOpenMenu || _titleMenu != null || _pauseMenu != null || p.Length != 2 ||
                !int.TryParse(p[1], out int id) || !_story.Practice(id)) return "unavailable";
            return "ok";
        }
        if (_story.Battle is not { } b) return "inactive";
        if (op == "status")
        {
            var threat = b.Threat;
            return FormattableString.Invariant($"team={b.Team.Id} practice={b.Practice} paused={_battlePaused} hero={b.Hero.Health} phase={b.Hero.Phase} target={b.Target.Name} hp={b.Target.Health} remaining={b.Remaining} warning={threat?.Phase.ToString() ?? "none"} impact={threat?.Impact - threat?.Time ?? 0:F3} feedback={b.Feedback} skill={b.SkillCooldown:F2} won={b.Won} views={_fighters.Count} gpu={_actorStats.Gpu}") +
                FormattableString.Invariant($" actor={b.Hero.Name} reserves={b.Reserves} defeated={b.Defeated} ability={b.Hero.SkillName} anim={b.Hero.Pose.Animation} progress={threat?.Warning ?? 0:F3} window={threat?.DefenseWindow ?? false} defense={b.Defense} damage={b.DamageTaken} stamina={b.Stamina} parryCd={b.ParryCooldown:F3} pursuit={b.CanPursue}") +
                FormattableString.Invariant($" canEscape={b.CanEscape} escaped={b.Escaped} distance={b.DistanceFromStart:F1}") +
                FormattableString.Invariant($" enraged={b.Target.Enraged} redCd={b.RedCooldown:F2} yellowCd={b.YellowCooldown:F2} skillRefresh={b.SkillRefreshed} bossRefresh={b.BossRefreshed} field={b.FieldMonster?.Handle ?? -1}");
        }
        if (_capturePaused) return "frozen";
        if (op == "pause" && !b.Over) _battlePaused = true;
        else if (op == "resume") _battlePaused = false;
        else if (op == "retry" && b.Defeated) b.Reset();
        else if (op == "leave" && (b.Practice || b.Defeated && b.Team.Defeat != 0))
        {
            _story.LeaveBattle();
            ReleaseBattleView();
        }
        else if (op == "move" && !_battlePaused && b.CanAct)
            return MoveInput(string.Join(" ", p.Skip(1)));
        else if (!_battlePaused && b.CanAct && op is "attack" or "skill" or "dodge" or "parry")
            _remoteAction = BattleInput.Prefer(_remoteAction, Enum.Parse<BattleAction>(op, true));
        else return "unavailable";
        return "ok";
    }
}
