using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Gamemodes.Random;

internal readonly record struct OverdriveWindow(float Until, float MaxUntil)
{
    internal float PenaltyUntil => Until + 7;
    internal static OverdriveWindow Start(float now) => new(now + 8, now + 14);
    internal OverdriveWindow Extend(float now) =>
        now < Until ? this with { Until = Math.Min(Until + 2, MaxUntil) } : this;
}

internal sealed class BountyRound
{
    private readonly HashSet<string> _active = new(StringComparer.Ordinal);
    private readonly HashSet<string> _winners = new(StringComparer.Ordinal);
    private float _expires;
    internal float Expires => _expires;
    internal bool Any => _active.Count != 0;
    internal bool Won(string id) => _winners.Contains(id);
    internal bool Open(string id, float now) => now < _expires && _active.Contains(id);
    internal void Begin(IEnumerable<string> holders, float now)
    {
        Clear();
        _active.UnionWith(holders);
        _expires = now + 30;
    }

    internal string[] Expire(float now)
    {
        if (now < _expires || !Any) return [];
        var expired = _active.ToArray();
        _active.Clear();
        return expired;
    }

    internal bool Finish(string target, string? winner, float now)
    {
        if (!_active.Remove(target)) return false;
        return now < _expires && winner != null && _winners.Add(winner);
    }

    internal void Clear()
    {
        _active.Clear();
        _winners.Clear();
    }
}

public sealed partial class CaorenCupRandomPlugin
{
    private readonly BountyRound _wagers = new();

    private void StartBounties()
    {
        var holders = Utilities.GetPlayers().Where(p => Participant(p) && p.PawnIsAlive &&
            _match.Level(Id(p), RandomCatalog.Wager) > 0).ToArray();
        _wagers.Begin(holders.Select(Id), Server.CurrentTime);
        foreach (var p in holders)
            CaorenCupChat.PrintToChatAll($"公开悬赏：{p.PlayerName}，持续 30 秒。目标率先直接击杀可自领，直接击杀目标可夺奖。");
    }

    private void ResolveBounties(CCSPlayerController victim, CCSPlayerController? killer)
    {
        float now = Server.CurrentTime;
        void Finish(string target)
        {
            var won = _wagers.Finish(target, killer == null ? null : Id(killer), now);
            _match.ExpireWager(target);
            if (Capturing && won && PlayingHuman(killer))
            {
                _match.Combat(target, "wagerTotal");
                _match.Combat(target, "triggers", card: RandomCatalog.Wager);
                if (Id(killer!) == target) _match.Combat(target, "wagerWon");
            }
            if (!won || killer?.PlayerPawn.Value is not { IsValid: true, Health: > 0 } pawn) return;
            ApplyPawnAttributes(killer);
            Heal(pawn, int.MaxValue, RandomCatalog.Wager);
            FillClip(killer);
            CaorenCupChat.PrintToChatAll($"公开悬赏：{killer.PlayerName} 领取奖励，本回合生命上限提高并补满生命和当前弹匣。");
        }

        foreach (var expired in _wagers.Expire(now)) _match.ExpireWager(expired);
        if (_wagers.Open(Id(victim), now)) Finish(Id(victim));
        if (killer == null) return;
        if (_wagers.Open(Id(killer), now)) Finish(Id(killer));
        var pawnId = killer.PlayerPawn.Raw;
        if (_referenceOverdrive.TryGetValue(pawnId, out var window))
            _referenceOverdrive[pawnId] = window.Extend(now);
    }
}
