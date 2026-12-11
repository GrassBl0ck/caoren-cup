using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class CaorenCupRandomPlugin
{
    private float GeneralAttackAdjustment(string id, float changes = 0)
    {
        changes += _match.WagerDamageAdjustment(id);
        if (_match.Level(id, RandomCatalog.Ant) > 0) changes -= 0.20f;
        if (_match.Level(id, RandomCatalog.QuickScrape) > 0) changes -= 0.50f;
        if (_match.Level(id, RandomCatalog.FirstStrike) > 0) changes += OpeningDamage(id, true);
        if (PartnersBoosted(id)) changes += 0.20f;
        return changes;
    }

    private float GeneralVulnerability(string id, float baseline = 0) =>
        baseline + (_match.Level(id, RandomCatalog.FirstStrike) > 0 ? OpeningDamage(id, false) : 0);

    private static float EffectiveSteadyReduction(float steady, float existing, float timed = 0, float fall = 0) =>
        Math.Min(steady, Math.Max(0, 0.75f - existing - timed - fall));

    private static RandomGrenadeOverview GrenadeOverview(int reserve, int nuke)
    {
        var flash = RandomGrenadeCapacity.Get("weapon_flashbang", reserve, nuke);
        int Cap(string weapon) => RandomGrenadeCapacity.Get(weapon, reserve, nuke).PerType;
        return new(flash.Total, Cap("weapon_smokegrenade"), Cap("weapon_molotov"), Cap("weapon_hegrenade"),
            flash.PerType, Cap("weapon_decoy"));
    }

    public RandomOverviewStats? GetOverviewStats(CCSPlayerController player)
    {
        if (!IsRunning || !Participant(player) || !player.PawnIsAlive ||
            player.PlayerPawn.Value is not { IsValid: true, Health: > 0 } pawn) return null;
        var id = Id(player);
        var state = Passive(player);
        var knifeActive = IsKnife(pawn.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? "");
        var knifeSpeed = MovementSpeed(player, state, 250, knife: true, diagonal: false, sniper: false, Server.CurrentTime,
            switchingToKnife: !knifeActive && _match.Level(id, "knife_sprint") > 0) * state.Tag;
        var baseDamage = RandomAttributes.UpgradedDamage(1, _match.BaseLevels(id).Damage);
        var multiplier = RandomBatchCombatRules.Damage(baseDamage, GeneralAttackAdjustment(id));
        var nearby = NearbyArmy(player);
        var steady = RandomReferenceRules.StableReduction(_match.Level(id, ReferenceBuffs.StableArmor));
        var reduction = nearby + EffectiveSteadyReduction(steady, nearby) - GeneralVulnerability(id);
        var bodyScale = state.OriginalSize is > 0 && state.AppliedSize is { } applied ? applied / state.OriginalSize.Value : 1;
        return new(pawn.MaxHealth, knifeSpeed, multiplier, bodyScale,
            GrenadeOverview(_match.Level(id, RandomCatalog.GrenadeReserve), _match.Level(id, RandomCatalog.Nuke)), reduction);
    }
}
