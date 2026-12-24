using CaorenCup.Contracts;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class CaorenCupRandomPlugin
{
    public CaorenCupPlayerEffects? GetEffects(CCSPlayerController player)
    {
        if (!IsRunning || !_match.RoundOpen || !Participant(player)) return null;
        TrackIdentity(player);
        var id = Id(player);
        var weapon = player.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value?.DesignerName;
        var sniper = IsSniper(weapon) ? _match.Level(id, RandomCatalog.Sniper) : 0;
        var (movement, sniperPenalty) = RandomOrdnance.Accuracy(_match.Level(id, "mobile_accuracy"), sniper);
        var jumps = _blackHoles.ContainsKey(player.PlayerPawn.Raw) ? 0 : _match.Level(id, "extra_jump");
        return new(id, _match.Round, jumps, _match.ExtraJumpsUsed(id),
            FireSpeedPercent: RandomOrdnance.FireSpeed(weapon, _match.Level(id, "fast_trigger")),
            MovePenaltyMultiplier: movement,
            RecoilMultiplier: RandomOrdnance.Recoil(_match.Level(id, "recoil_control")))
            { SniperPenaltyMultiplier = sniperPenalty };
    }

    public void ReportExtraJumpsUsed(CCSPlayerController player, int used)
    {
        if (Participant(player)) _match.SetExtraJumpsUsed(Id(player), used);
    }
}
