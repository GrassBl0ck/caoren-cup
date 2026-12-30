using CaotaiCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;

namespace CaotaiCup.Features;

internal static class PersonalTaggingEffects
{
    internal static HookResult OnPlayerHurt(EventPlayerHurt @event, GameEventInfo info)
    {
        var hurtPlayer = @event.Userid;
        if (hurtPlayer == null || !hurtPlayer.IsValid || !hurtPlayer.PawnIsAlive) return HookResult.Continue;

        var personal = CaotaiCupPlayerEffectsAccess.Get(hurtPlayer);
        var attacker = @event.Attacker;
        if (personal is null || personal.TagReduction <= 0 || attacker is not { IsValid: true } ||
            attacker.TeamNum == hurtPlayer.TeamNum || attacker.TeamNum is not (2 or 3) ||
            !CaotaiCupDamageSources.IsGun(@event.Weapon)) return HookResult.Continue;

        var pawnHandle = hurtPlayer.PlayerPawn.Raw;
        var round = personal.Round;
        Server.NextFrame(() =>
        {
            if (!hurtPlayer.IsValid || !hurtPlayer.PawnIsAlive || hurtPlayer.PlayerPawn.Raw != pawnHandle) return;
            var current = CaotaiCupPlayerEffectsAccess.Get(hurtPlayer);
            if (current is null || current.Identity != personal.Identity || current.Round != round) return;
            CaotaiCupPlayerEffectsAccess.TryGet()?.ApplyTagging(hurtPlayer,
                value => value + (1 - value) * current.TagReduction);
        });
        return HookResult.Continue;
    }
}
