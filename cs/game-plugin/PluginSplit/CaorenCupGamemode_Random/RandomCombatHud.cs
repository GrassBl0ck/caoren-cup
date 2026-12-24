using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using System.Globalization;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class RandomMatch
{
    // Inspection never invokes Get/PrepareRound or advances the shop's random stream.
    internal RandomPlayerView? HudView(string playerId)
    {
        lock (_gate)
        {
            if (!Running || !RoundOpen || !_players.TryGetValue(playerId, out var player) ||
                player.Round != Round) return null;
            return new(player.Revision, Round, player.Coupons, false, false, false, "", [], Owned(player))
            {
                ActiveBindings = ActiveBindings(player)
            };
        }
    }
}

public sealed partial class CaorenCupRandomPlugin : IRandomCombatHud
{
    private readonly Dictionary<(uint Pawn, string Key), (float Until, string Reason)> _hudFailures = [];

    public RandomCombatSnapshot? ReadCombatHud(CCSPlayerController player)
    {
        if (!Participant(player) || !player.PawnIsAlive || player.PlayerPawn.Value is not { Health: > 0 } pawn ||
            !IsRunning || !_match.RoundOpen) return null;
        var id = Id(player);
        var view = _match.HudView(id);
        if (view == null) return null;
        view = view with { SkillKeys = RandomSkillKeyDirectory.Read(player.SteamID) };
        float now = Server.CurrentTime;
        var values = new Dictionary<string, RandomHudReadout>(StringComparer.Ordinal);
        foreach (var card in view.Owned)
        {
            if (card.Active || PassiveHud(player, card, id, now) is not { } readout) continue;
            values[card.Key] = readout;
        }
        foreach (var binding in view.ActiveBindings)
        {
            var key = binding.Card.Key;
            var readout = ActiveHud(player, binding.Card, id, now);
            if (_hudFailures.TryGetValue((player.PlayerPawn.Raw, key), out var failure) && failure.Until > now)
                readout = readout with { Feedback = failure.Reason };
            values[key] = readout;
        }
        return new(view, values, pawn.Health);
    }

    private static string HudSeconds(float seconds) =>
        seconds <= 10 ? (MathF.Ceiling(seconds * 10) / 10).ToString("0.0", CultureInfo.InvariantCulture)
            : MathF.Ceiling(seconds).ToString(CultureInfo.InvariantCulture);

    private RandomHudReadout? PassiveHud(CCSPlayerController player, RandomBuffView card, string id, float now)
    {
        var raw = player.PlayerPawn.Raw;
        switch (card.Key)
        {
            case RandomCatalog.Tank:
            case RandomCatalog.Light:
            case ReferenceBuffs.ChickenGrowth:
                return new($"{_match.Growth(id, card.Key)}/{(card.Key == ReferenceBuffs.ChickenGrowth ? 8 : 5)}");
            case "extra_jump":
                return new($"{Math.Max(0, card.Level - _match.ExtraJumpsUsed(id))}/{card.Level}");
            case ReferenceBuffs.Rocket:
                _rocketFuel.TryGetValue(id, out var fuel);
                var fraction = Math.Clamp((fuel?.Remaining ?? 1.5f) / 1.5f, 0, 1);
                return new($"{MathF.Ceiling(fraction * 100)}%", fraction == 0 ? RandomHudState.Exhausted :
                    fuel?.Thrusting == true ? RandomHudState.Active : RandomHudState.Normal, fraction);
            case RandomCatalog.Wager:
                return new(_wagers.Open(id, now) ? HudSeconds(_wagers.Expires - now) + "s" : "待启",
                    _wagers.Open(id, now) ? RandomHudState.Danger : RandomHudState.Normal);
            case RandomCatalog.BestPartners:
                return PartnersBoosted(id) ? new("搭档", RandomHudState.Active) : new("待命");
            case RandomCatalog.TeamRescue:
                return new($"{Legacy(id).Stacks}/4");
            case ReferenceBuffs.StableArmor:
                var shield = _shields.TryGetValue(id, out var entry) ? entry.Shield.Remaining :
                    RandomReferenceRules.ShieldCapacity(card.Level);
                return new(shield.ToString(CultureInfo.InvariantCulture), shield == 0 ? RandomHudState.Disabled : RandomHudState.Normal);
            case RandomCatalog.KnifeAccel:
                return new(_knifeBoost.TryGetValue(raw, out var swing) && swing.Until > now ? $"{swing.Stacks}/5" : "0/5");
            case "time_resist":
                return new($"{MathF.Round(RandomAttributes.TimeDamageReduction(card.Level, _combatSeconds.GetValueOrDefault(id)) * 100)}%");
            case ReferenceBuffs.Respawn:
                return _referenceRespawnCooldown.GetValueOrDefault(id) > now
                    ? new(HudSeconds(_referenceRespawnCooldown[id] - now) + "s", RandomHudState.Cooldown) : new("可用");
            case "death_insurance":
                return _match.Usage(id, card.Key).Used != 0 ? new("耗尽", RandomHudState.Exhausted) : new("可用");
            default:
                return null;
        }
    }

    private RandomHudReadout ActiveHud(CCSPlayerController player, RandomBuffView card, string id, float now)
    {
        uint raw = player.PlayerPawn.Raw;
        var key = card.Key;
        int level = card.Level;
        var usage = _match.Usage(id, key);
        var (limit, baseCooldown) = RandomReferenceRules.ActiveUse(key, level);
        var cooldown = RandomReferenceRules.ActiveCooldown(baseCooldown, _match.Level(id, ReferenceBuffs.Cooldown));
        RandomHudReadout Timer(float until, float span, RandomHudState state = RandomHudState.Active)
        {
            float remaining = Math.Max(0, until - now);
            float ratio = Math.Clamp(remaining / Math.Max(.01f, span), 0, 1);
            return new(HudSeconds(remaining), state, state == RandomHudState.Cooldown ? 1 - ratio : ratio, Until: until);
        }

        switch (key)
        {
            case ReferenceBuffs.SilentSteps when _referenceSilence.TryGetValue(raw, out var quiet) && quiet.Until > now:
                return Timer(quiet.Until, RandomReferenceRules.Tier(level, 8, 10, 15));
            case RandomCatalog.BlackHole when _blackHoles.TryGetValue(raw, out var hole) && hole.Expires > now:
                return Timer(hole.Expires, 40);
            case ReferenceBuffs.Shadow when ReferenceCloaked(player):
                return Timer(_referenceCloak[raw].Until, RandomReferenceRules.Tier(level, 4, 6, 10));
            case ReferenceBuffs.EarthWall when _referenceWallPrepared.GetValueOrDefault(raw) > now:
                return Timer(_referenceWallPrepared[raw], 8) with { Counter = "放置" };
            case "lifesteal" when _drain.TryGetValue(id, out var drain) && drain.Pawn == raw && drain.Until > now:
                return Timer(drain.Until, 6);
            case ReferenceBuffs.Overdrive when _referenceOverdrive.TryGetValue(raw, out var boost) && boost.PenaltyUntil > now:
                return boost.Until > now ? Timer(boost.Until, boost.Until - boost.MaxUntil + 14) :
                    Timer(boost.PenaltyUntil, 7, RandomHudState.Danger) with { Counter = "虚弱" };
            case "smoke_train" when _trains.FirstOrDefault(t => t.Pawn == raw && t.End > now) is { } train:
                return Timer(train.End, 4);
            case "arsenal" when _stations.FirstOrDefault(s => s.Team == player.TeamNum && s.End > now) is { } station:
                return Timer(station.End, RandomOrdnance.Station(level).Duration);
            case ReferenceBuffs.ChickenCharge when
                _referenceCharges.FirstOrDefault(c => c.Source.Raw == player.EntityHandle.Raw && c.Until > now) is { } chicken:
                return Timer(chicken.Until, 16);
            case ReferenceBuffs.Insight when _scans.FirstOrDefault(s => s.Team == player.TeamNum) is { } scan:
                return Timer(scan.Next + (scan.Remaining - 1) * 2 + scan.Lifetime, 1 + level * 2 + scan.Lifetime)
                    with { Counter = $"余{scan.Remaining}次" };
        }
        if (_match.Trading || ReviveProtected(player) || _blackHoles.ContainsKey(raw) ||
            (key == ReferenceBuffs.Overdrive && (_match.Level(id, RandomCatalog.HalfLife) > 0 ||
                _match.Level(id, RandomCatalog.OldEra) > 0)) ||
            key == RandomCatalog.QuickDash && player.PlayerPawn.Value?.MoveType != MoveType_t.MOVETYPE_WALK)
            return new("禁", RandomHudState.Disabled);
        if (usage.Pending > 0) return new("执行", RandomHudState.Active);
        if (key == RandomCatalog.QuickDash)
        {
            var dash = DashStatus(id, now);
            return new(dash.ReadyAt > now ? HudSeconds(dash.ReadyAt - now) : "",
                dash.ReadyAt > now ? RandomHudState.Cooldown :
                    dash.Charges < 2 ? RandomHudState.Charging : RandomHudState.Ready,
                dash.Charges < 2 ? Math.Clamp(1 - (dash.NextChargeAt - now) / 3, 0, 1) : 0,
                $"{dash.Charges}/2", Until: dash.NextChargeAt);
        }
        if (usage.NextAllowed > now && cooldown > 0)
            return Timer((float)usage.NextAllowed, (float)cooldown, RandomHudState.Cooldown);
        if (usage.Used >= limit) return new("／", RandomHudState.Exhausted);
        return new("", RandomHudState.Ready, Counter: limit == int.MaxValue ? "" : $"{limit - usage.Used}/{limit}");
    }

    private void RecordHudResult(CCSPlayerController player, string key, GameModeResult result)
    {
        if (!Participant(player) || !_match.RoundOpen || RandomCatalog.Find(key) is not { Active: true } card) return;
        var target = (player.PlayerPawn.Raw, card.Key);
        if (result.Success)
        {
            _hudFailures.Remove(target);
            return;
        }
        var reason = result.Message switch
        {
            var text when text.Contains("空间") || text.Contains("放置") => "空间不足",
            var text when text.Contains("冷却") => "冷却中",
            var text when text.Contains("保护") => "复活保护",
            var text when text.Contains("次数") => "次数不足",
            var text when text.Contains("更新") => "请重试",
            _ => "暂时禁用"
        };
        _hudFailures[target] = (Server.CurrentTime + 1, reason);
    }
}
