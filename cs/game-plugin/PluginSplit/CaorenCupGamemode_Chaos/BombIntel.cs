using System.Drawing;
using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Vec = System.Numerics.Vector3;

namespace CaorenCup.Gamemodes.Chaos;

internal sealed partial class BombRound
{

    private readonly BombRules.Quiz _quiz = new();
    private double _nextQuiz = 20, _planted, _beep, _examSight;
    private uint _examWinner;
    private bool _armedBomb, _found, _pulse;
    private CHandle<CPlantedC4>? _bomb;
    private readonly List<CHandle<CDynamicProp>> _decoys = [];
    private readonly Dictionary<uint, (uint Scanner, double Until)> _scanned = [];
    private readonly Dictionary<uint, double> _exposed = [];
    private readonly Dictionary<uint, CHandle<CDynamicProp>> _outlines = [];
    private readonly List<CHandle<CBeam>> _beams = [];

    private void Planted(EventBombPlanted plant)
    {
        if (_armedBomb) return;
        _armedBomb = true;
        _planted = Now;
        if (game == 29) Ask(true);
    }

    private void TickBomb(CCSPlayerController[] players)
    {
        if (!_armedBomb)
        {
            if (game == 29 && Now >= _nextQuiz)
            {
                _nextQuiz += 20;
                Ask(false);
            }
            return;
        }
        if (!_found)
        {
            var real = Utilities.FindAllEntitiesByDesignerName<CPlantedC4>("planted_c4")
                .FirstOrDefault(c => c.IsValid && c.BombTicking && !c.BombDefused);
            if (real == null) return;
            _bomb = new(real.EntityHandle.Raw);
            _found = true;
            if (game == 25)
            {
                ResetFuse(real, (float)(60 - (Now - _planted)));
                SpawnDecoys(real);
            }
        }
        if (game != 25) return;
        if (_bomb?.Value is not { IsValid: true, BombTicking: true, BombDefused: false } bomb)
        {
            ClearDecoys();
            return;
        }

        bool pulse = BombRules.RadarPulse(Now - _planted);
        if (pulse != _pulse) Radar(bomb, pulse, players);
        _pulse = pulse;
        float left = bomb.C4Blow - Server.CurrentTime;
        if (left <= 15) Outline(bomb);
        if (BombRules.RevealTerrorists(Now - _planted))
            foreach (var p in players)
                if (p.TeamNum == 2) Outline(p.PlayerPawn.Value!);

        bool beep = Now >= _beep;
        if (beep) _beep = Now + Math.Clamp(left / 60, .12, 1);
        for (int i = _decoys.Count - 1; i >= 0; i--)
        {
            if (_decoys[i].Value is not { IsValid: true, AbsOrigin: { } origin } fake)
            {
                _decoys.RemoveAt(i);
                continue;
            }
            if (beep) fake.EmitSound("C4.Beep");
            foreach (var player in players)
            {
                if (player.TeamNum != 3 || (player.Buttons & PlayerButtons.Use) == 0 ||
                    player.PlayerPawn.Value is not { IsDefusing: false, AbsOrigin: not null } pawn) continue;
                var eye = Eyes(pawn);
                var to = Point(origin) + Vec.UnitZ * 4;
                var direction = to - eye;
                if (direction.LengthSquared() > 95 * 95 || Vec.Dot(Vec.Normalize(direction), Forward(pawn)) < .7f) continue;
                var trace = Trace.TraceEndShape(Native(eye), Native(to), pawn);
                if (trace.IsAllSolid || trace.Fraction < .97f && trace.HitEntity()?.EntityHandle.Raw != fake.EntityHandle.Raw)
                    continue;
                fake.Remove();
                _decoys.RemoveAt(i);
                AdjustFuse(15);
                Issue(player).FakeUntil = Now + 2;
                context.Evidence.Add(player, "fake");
                context.Bonus(player, 30, "排除假包");
                CaorenCupChat.PrintToChatAll("已拆穿一个假包，真包引信延长 15 秒。");
                break;
            }
        }
    }

    private static void Radar(CPlantedC4 bomb, bool visible, CCSPlayerController[] players)
    {
        var state = bomb.EntitySpottedState;
        state.Spotted = visible;
        foreach (var p in players.Where(p => p.TeamNum == 3))
        {
            int index = p.Slot / 32;
            if (index < 0 || index >= state.SpottedByMask.Length) continue;
            var bit = 1u << (p.Slot % 32);
            if (visible) state.SpottedByMask[index] |= bit;
            else state.SpottedByMask[index] &= ~bit;
        }
        Utilities.SetStateChanged(bomb, "CPlantedC4", "m_entitySpottedState");
    }

    private static void ResetFuse(CPlantedC4 bomb, float remaining)
    {
        bomb.C4Blow = Server.CurrentTime + Math.Max(0, remaining);
        Utilities.SetStateChanged(bomb, "CPlantedC4", "m_flC4Blow");
    }

    private void AdjustFuse(int delta)
    {
        if (_bomb?.Value is not { IsValid: true, BombTicking: true, BombDefused: false } bomb) return;
        bomb.TimerLength = Math.Max(1, bomb.TimerLength + delta);
        Utilities.SetStateChanged(bomb, "CPlantedC4", "m_flTimerLength");
        ResetFuse(bomb, bomb.C4Blow - Server.CurrentTime + delta);
    }

    private void SpawnDecoys(CPlantedC4 real)
    {
        if (real.AbsOrigin == null) return;
        var model = real.CBodyComponent?.SceneNode?.GetSkeletonInstance().ModelState.ModelName;
        if (string.IsNullOrWhiteSpace(model)) return;
        var positions = CCSNavArea.GetAllNavAreas().Where(a => a.Width >= 48 && a.Height >= 48)
            .Select(a => Point(a.Center)).ToList();
        if (positions.Count < 2)
            foreach (var classname in new[] { "info_player_terrorist", "info_player_counterterrorist" })
                positions.AddRange(Utilities.FindAllEntitiesByDesignerName<SpawnPoint>(classname)
                    .Where(s => s.IsValid && s.Enabled && s.AbsOrigin != null).Select(s => Point(s.AbsOrigin!)));
        var occupied = new List<Vec> { Point(real.AbsOrigin) };
        var candidates = positions.ToArray();
        System.Random.Shared.Shuffle(candidates);
        foreach (var site in candidates.Take(128))
        {
            if (occupied.Any(point => Vec.DistanceSquared(point, site) < 96 * 96)) continue;
            var ground = Trace.TraceEndShape(Native(site + Vec.UnitZ * 20), Native(site - Vec.UnitZ * 36), real);
            if (ground.IsAllSolid || ground.Fraction >= 1 || ground.Normal.Z < .8f) continue;
            var at = Point(ground.EndPos) + Vec.UnitZ;
            var headroom = Trace.TraceHullShape(Native(at), Native(at + Vec.UnitZ),
                new(-16, -16, 0), new(16, 16, 72), real, new TraceOptions { InteractsWith = Masks.PlayerSolid });
            if (headroom.IsAllSolid || headroom.Fraction < .99f) continue;
            if (SpawnProp(model) is not { } fake) continue;
            _decoys.Add(new(fake.EntityHandle.Raw));
            fake.Teleport(Native(at), real.AbsRotation, null);
            occupied.Add(site);
            if (_decoys.Count == 2) break;
        }
    }

    private void ClearDecoys()
    {
        foreach (var fake in _decoys)
            if (fake.Value is { IsValid: true } prop) prop.Remove();
        _decoys.Clear();
    }

    private void Ask(bool final)
    {
        _quiz.Ask(Now, final, System.Random.Shared);
        CaorenCupChat.PrintToChatAll($"{(final ? "终极考试" : "抢答")}：{_quiz.Question}，按技能键 1、2、3 作答。");
    }

    internal override void Skill(CCSPlayerController player, int slot)
    {
        if (!_started || _closed || !context.Playing || game != 29 || !Alive(player)) return;
        var id = Key(player);
        var verdict = _quiz.Answer(id, slot, Now);
        if (verdict != BombRules.Quiz.Verdict.Unavailable)
        {
            context.Evidence.Add(player, "answers");
            context.Evidence.Add(player, verdict == BombRules.Quiz.Verdict.Wrong ? "wrong" : "correct");
            context.Evidence.Add(player, "answerTime", Math.Max(0, Now - _quiz.End + (_quiz.Final ? 8 : 6)));
        }
        var pawn = player.PlayerPawn.Value!;
        switch (verdict)
        {
            case BombRules.Quiz.Verdict.Unavailable:
                Message(player, "当前没有可答的题目。");
                return;
            case BombRules.Quiz.Verdict.Wrong:
                SetHealth(pawn, pawn.Health - 20);
                Message(player, "回答错误，扣除 20 生命，最低留 1。");
                return;
            case BombRules.Quiz.Verdict.Correct:
                Message(player, "回答正确，已有玩家抢先答对。");
                return;
            case BombRules.Quiz.Verdict.Streak:
                if (context.Evidence.Row(player) is { } scholar) scholar["quizStreak"] = 3;
                _examWinner = id;
                _examSight = Now + 8;
                foreach (var other in Utilities.GetPlayers().Where(Alive))
                    if (other.TeamNum != player.TeamNum) Outline(other.PlayerPawn.Value!);
                break;
        }
        context.Evidence.Add(player, "quizFirst");
        Issue(player).Protected = Now + 3;
        context.Bonus(player, _quiz.Final ? 100 : 40, _quiz.Final ? "终考第一" : "抢答第一");
        string text = $"{player.PlayerName} 率先答对，获得 3 秒无敌和加速。";
        if (_quiz.Final)
        {
            if (_bomb?.Value is { IsValid: true, BombTicking: true } current &&
                context.Evidence.Row(player) is { } topper)
                context.Evidence.Exam(topper, Now + current.C4Blow - Server.CurrentTime);
            AdjustFuse(BombRules.FuseChange(player.TeamNum));
            text += player.TeamNum == 2 ? "引信缩短 10 秒。" : "引信延长 10 秒。";
        }
        CaorenCupChat.PrintToChatAll(text);
    }

    private void TickScans(CCSPlayerController[] players)
    {
        foreach (var p in players)
        {
            var s = Issue(p);
            if ((p.Buttons & PlayerButtons.Inspect) != 0 || Now < s.Scan.ReadyAt ||
                p.PlayerPawn.Value is not { AbsOrigin: not null } pawn)
            {
                s.Scan.Update(0, Now);
                continue;
            }
            var eye = Eyes(pawn);
            var forward = Forward(pawn);
            float nearest = 801;
            CCSPlayerController? candidate = null;
            foreach (var target in players)
            {
                if (target.TeamNum == p.TeamNum || target.PlayerPawn.Value?.AbsOrigin is not { } at) continue;
                var delta = Point(at) - eye;
                float t = Vec.Dot(delta + 36 * Vec.UnitZ, forward);
                if (t <= 0 || t > 800 || t >= nearest) continue;
                var offset = forward * t - delta;
                if (offset.Z is < 0 or > 74 || offset.X * offset.X + offset.Y * offset.Y > 18 * 18) continue;
                candidate = target;
                nearest = t;
            }
            uint targetKey = candidate == null ? 0 : Key(candidate);
            if (!s.Scan.Update(targetKey, Now) || candidate == null) continue;
            context.Evidence.Add(p, "scans");
            _scanned[targetKey] = (Key(p), Now + 5);
            _exposed[Key(p)] = Now + 5;
            Outline(candidate.PlayerPawn.Value!);
            Outline(pawn);
            Message(p, $"已扫描 {candidate.PlayerName}，双方暴露 5 秒。");
            Message(candidate, $"{p.PlayerName} 发现了你，双方暴露 5 秒。");
        }
    }

    private void CreditScans(uint target, CCSPlayerController killer)
    {
        if (_scanned.Remove(target, out var scan) && scan.Until > Now && scan.Scanner != Key(killer) &&
            Player(scan.Scanner) is { } helper && helper.TeamNum == killer.TeamNum)
            context.Bonus(helper, 30, "扫描助攻");
        _exposed.Remove(target);
    }

    private static CDynamicProp? SpawnProp(string model)
    {
        var prop = Utilities.CreateEntityByName<CDynamicProp>("prop_dynamic");
        if (prop is not { IsValid: true }) return null;
        try
        {
            using var keys = new CEntityKeyValues();
            keys.SetString("model", model);
            keys.SetInt("solid", 0);
            keys.SetUInt("spawnflags", 256);
            prop.DispatchSpawn(keys);
            return prop;
        }
        catch
        {
            if (prop.IsValid) prop.Remove();
            throw;
        }
    }

    private void Outline(CBaseModelEntity entity)
    {
        if (_outlines.ContainsKey(entity.EntityHandle.Raw) ||
            entity.CBodyComponent?.SceneNode?.GetSkeletonInstance().ModelState.ModelName is not { Length: > 0 } model ||
            SpawnProp(model) is not { } copy) return;
        _outlines.Add(entity.EntityHandle.Raw, new(copy.EntityHandle.Raw));
        copy.Render = Color.FromArgb(1, 0, 0, 0);
        copy.Glow.GlowRange = 0;
        copy.Glow.GlowRangeMin = 0;
        copy.Glow.GlowColorOverride = Color.OrangeRed;
        copy.Glow.GlowTeam = -1;
        copy.Glow.GlowType = 3;
        copy.AcceptInput("FollowEntity", entity, copy, "!activator");
    }

    private void TickOutlines()
    {
        if (game == 35)
            foreach (var life in _lives.Values)
                if (life.Revenge != 0 && Player(life.Revenge)?.PlayerPawn.Value is { IsValid: true } target)
                    Outline(target);
        if (_outlines.Count == 0) return;
        foreach (var (raw, handle) in _outlines)
        {
            if (new CHandle<CBaseModelEntity>(raw).Value is { IsValid: true } subject && NeedsOutline(subject))
                continue;
            if (handle.Value is { IsValid: true } prop) prop.Remove();
            _outlines.Remove(raw);
        }
    }

    private bool NeedsOutline(CBaseModelEntity entity)
    {
        if (entity.DesignerName == "planted_c4")
        {
            var bomb = entity.As<CPlantedC4>();
            return bomb.BombTicking && !bomb.BombDefused && bomb.C4Blow - Server.CurrentTime <= 15;
        }
        if (Owner(entity) is not { } p || !Alive(p)) return false;
        var id = Key(p);
        return game switch
        {
            25 => _bomb?.Value is { BombTicking: true } && Now - _planted >= 45,
            29 => Now < _examSight,
            35 => _lives.Values.Any(life => life.Revenge == id),
            40 => _scanned.GetValueOrDefault(id).Until > Now || _exposed.GetValueOrDefault(id) > Now,
            _ => false
        };
    }

    internal override void Transmit(CCheckTransmitInfoList list)
    {
        if (_closed || _outlines.Count == 0) return;
        foreach (var (info, viewer) in list)
        foreach (var (id, handle) in _outlines)
        {
            if (handle.Value is not { IsValid: true } glow) continue;
            var target = new CHandle<CBaseModelEntity>(id).Value;
            bool allowed = Alive(viewer) && target is { IsValid: true } && NeedsOutline(target) &&
                (game == 25 ? viewer!.TeamNum == 3 :
                    Owner(target) is { } subject && viewer!.TeamNum != subject.TeamNum && game switch
                    {
                        29 => Key(viewer) == _examWinner,
                        35 => _lives.GetValueOrDefault(Key(viewer))?.Revenge == Key(subject),
                        40 => true,
                        _ => false
                    });
            if (allowed) info.TransmitEntities.Add(glow);
            else
            {
                info.TransmitEntities.Remove(glow);
                if (!info.TransmitAlways.Equals(default(CFixedBitVecBase))) info.TransmitAlways.Remove(glow.Index);
            }
        }
    }

    private void Beam(Vec from, Vec to, Color color, float duration)
    {
        if (_beams.Count >= 160) _beams.RemoveAll(h => !h.IsValid);
        if (_beams.Count >= 160 || Utilities.CreateEntityByName<CBeam>("beam") is not { IsValid: true } beam) return;
        _beams.Add(new(beam.EntityHandle.Raw));
        beam.Render = color;
        beam.Width = beam.EndWidth = 1.8f;
        beam.Teleport(Native(from));
        beam.EndPos.X = to.X;
        beam.EndPos.Y = to.Y;
        beam.EndPos.Z = to.Z;
        beam.BeamType = BeamType_t.BEAM_POINTS;
        beam.RenderMode = RenderMode_t.kRenderTransAlpha;
        beam.DispatchSpawn();
        beam.Damage = 0;
        beam.TurnedOff = false;
        beam.Collision.SolidType = SolidType_t.SOLID_NONE;
        beam.AddEntityIOEvent("Kill", delay: duration);
    }

    private void FireRing(Vec center)
    {
        var previous = center + Vec.UnitX * 55;
        for (int i = 1; i <= 12; i++)
        {
            float angle = MathF.Tau * i / 12;
            var next = center + new Vec(MathF.Cos(angle), MathF.Sin(angle), 0) * 55;
            Beam(previous, next, Color.LimeGreen, 10);
            previous = next;
        }
    }

    private void ClearIntel()
    {
        if (_pulse && _bomb?.Value is { IsValid: true } bomb)
            Radar(bomb, false, Utilities.GetPlayers().Where(Alive).ToArray());
        ClearDecoys();
        foreach (var prop in _outlines.Values)
            if (prop.Value is { IsValid: true } glow) glow.Remove();
        foreach (var h in _beams)
            if (h.Value is { IsValid: true } beam) beam.Remove();
        _outlines.Clear();
        _beams.Clear();
    }
}
