using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;

namespace CaorenCup.Gamemodes.Chaos;

public sealed partial class ChaosPlugin
{
    private readonly MatchBook _book = new();
    private ChaosAwards _awards = new();
    private int _journalGroup;

    private void SubmitChaos(ChaosContext context, int winner)
    {
        var round = context.Evidence;
        if (round.Closed) return;
        round.Closed = true;
        try
        {
            var star = context.Honor.Finish(winner, Random.Shared);
            string starId = "";
            foreach (var (id, player) in round.Players)
            {
                if (!context.Honor.Rows.TryGetValue(id, out var score)) continue;
                if (ReferenceEquals(star, score)) starId = id;
                player.Assists = score.Assists;
                player.Net = score.Net;
                if (score.Clutch > 0) player["clutch"] = score.Clutch;
            }
            if (round.Objective.Length == 0 && round.Win is "points" or "kills")
            {
                int Total(int side) => round.Players.Values.Where(p => p.Team == side)
                    .Sum(p => round.Win == "points" ? p.Net : p.Kills);
                round.Objective = $"T {Total(2)} : {Total(3)} CT";
            }
            if (round.Objective.Length == 0)
                round.Objective = winner == 2 ? "T 方获胜" : winner == 3 ? "CT 方获胜" : "回合平局";
            round.Elapsed = context.Time;
            var hidden = round.Secrets(winner);
            var moments = hidden.Concat(ChaosBroadcast.Build(round, winner)).ToArray();
            var lines = round.Players.Values.Select(player => new MatchLine(player.Id, player.Name,
                ChaosAwards.Logical(player.Team, context.Swapped), player.Kills, player.Deaths,
                player.Assists, player.Damage, player.Detail(round.Win))).ToArray();
            if (_rotation.LastRound == 1 || _newGroup && !_swapReveal) _journalGroup = _rotation.LastRound;
            var report = new RoundReport(_rotation.LastRound, winner, $"F{round.Game:00}", context.Pick.Game.Name,
                round.Objective, starId, star == null ? "" : context.Honor.Reason(star), lines, moments)
            {
                Group = _journalGroup,
                RuleVersion = ChaosRules.Current.Version + " / " + ChaosRules.Current.Fingerprint,
                ModifierIds = context.Pick.Items.ToArray(),
                Rules = _historyRules,
                Modifiers = $"{context.Pick.Label} · 影响力 {context.Pick.Total}  " +
                    string.Join(" · ", _active.Select(x => x.Name + "：" + x.Description)),
                Swapped = context.Swapped
            };
            int behind = _book.Score(2).CompareTo(_book.Score(3)) switch { -1 => 2, 1 => 3, _ => 0 };
            _book.Submit(report, leader =>
            {
                _awards.Record(report.Number, winner, report.Swapped, behind, starId, round, hidden);
                return _awards.Candidates(leader, _book.FeaturedCount);
            });
        }
        catch (Exception error)
        {
            Logger.LogError(error, "轮盘第 {Round} 回合统计未完成", _rotation.LastRound);
        }
    }
}

internal sealed partial class ChaosEvidence
{
    internal void OriginKill(CCSPlayerController actor, CCSPlayerController target, DamageOrigin origin)
    {
        if (Carnival || Row(actor) is not { } killer || Row(target) is not { } victim) return;
        switch (origin.Kind)
        {
            case "blade":
                BladeKill(killer, victim, origin);
                break;
            case "lightning":
                killer.Special("连锁电击");
                killer.Add("lightning");
                break;
            case "retaliation":
                Retaliation(killer, victim, origin.Original);
                break;
            case "crash":
                killer.Special("击退撞墙");
                break;
        }
    }

    internal void Environment(CCSPlayerController target, int lost, DamageTypes_t kind, string? inflictor, DamageOrigin origin)
    {
        if (lost <= 0 || Row(target) is not { } line) return;
        if (origin.Kind is "lava" or "crash" || (kind & DamageTypes_t.DMG_FALL) != 0 || inflictor == "trigger_hurt")
            line.Add(Carnival ? "carnival.environment" : "environment", lost);
    }
}
