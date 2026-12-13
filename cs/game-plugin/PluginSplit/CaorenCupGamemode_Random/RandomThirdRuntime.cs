using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class CaorenCupRandomPlugin
{
    private sealed class RoundHealth(string key, int maximum, float next)
    {
        public readonly string Key = key;
        public int Maximum = maximum;
        public float Next = next;
        public bool Initialized, PartnersAdded;
    }

    private readonly Dictionary<string, RoundHealth> _roundHealth = new(StringComparer.Ordinal);
    private readonly HashSet<string> _partnerBoosts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _partnerHealed = new(StringComparer.Ordinal);
    private readonly HashSet<string> _duelRestored = new(StringComparer.Ordinal);
    private readonly HashSet<string> _unsealing = new(StringComparer.Ordinal);
    private string? _currentSealed;

    private bool OldEra(CCSPlayerController player) => _match.Level(Id(player), RandomCatalog.OldEra) > 0 &&
        Rules() is { WarmupPeriod: false, FreezePeriod: false };

    private bool PartnersBoosted(string id) => _partnerBoosts.Contains(id) &&
        _match.Level(id, RandomCatalog.BestPartners) > 0;

    private float NearbyArmy(CCSPlayerController player)
    {
        if (_match.Level(Id(player), RandomCatalog.ArmyTogether) == 0 ||
            player.PlayerPawn.Value?.AbsOrigin is not { } origin) return 0;
        return RandomThirdRules.ArmyReduction(Utilities.GetPlayers().Count(other =>
            Participant(other) && other.PawnIsAlive && other.Slot != player.Slot &&
            other.TeamNum == player.TeamNum && Distance(origin, other.PlayerPawn.Value?.AbsOrigin) <= 200));
    }

    private void TickThirdBatch(CCSPlayerController[] live, bool combat, float now)
    {
        if (!combat) return;
        var t = live.Where(player => player.TeamNum == 2).ToArray();
        var ct = live.Where(player => player.TeamNum == 3).ToArray();
        var newlySealed = t.Length == 1 && ct.Length == 1 ? _match.SetDuelDomain(Id(t[0]), Id(ct[0])) : _match.SetDuelDomain(null, null);
        if (_currentSealed is { } previous && !_match.IsSealed(previous))
        {
            _unsealing.Add(previous);
            _currentSealed = null;
        }
        if (newlySealed is not null)
        {
            _currentSealed = newlySealed;
            var victim = live.First(player => Id(player) == newlySealed);
            DisableDuelEffects(victim);
            SyncVisualReservations();
            ApplyPawnAttributes(victim);
            if (_duelRestored.Add(newlySealed)) RefillDuelOpponent(victim.PlayerPawn.Value!);
        }
        foreach (var team in new[] { t, ct })
            if (team.Length == 2 && team.All(player => _match.Level(Id(player), RandomCatalog.BestPartners) > 0))
                foreach (var player in team) _partnerBoosts.Add(Id(player));
        TickThirdIntel(live, now);
    }

    private void DisableDuelEffects(CCSPlayerController player)
    {
        var id = Id(player);
        _reloads.Remove(id);
        _bloodRecovery.Remove(player.PlayerPawn.Raw);
        _tigaWhite.Remove(id);
        _pearlThrows.Remove(player.PlayerPawn.Raw);
        foreach (var pending in _pearls.Where(item => item.Value.Cast.Owner == id).ToArray()) _pearls.Remove(pending.Key);
        if (_blackHoles.TryGetValue(player.PlayerPawn.Raw, out var hole)) EndBlackHole(player.PlayerPawn.Raw, hole);
        foreach (var (raw, projectile) in _generatedProjectiles.Where(item => item.Value.Owner == id).ToArray())
        {
            if (projectile.Handle.Value is { IsValid: true } entity) entity.Remove();
            _generatedProjectiles.Remove(raw);
        }
        if (_passives.TryGetValue(id, out var state))
        {
            state.Insurance = default;
            state.KnifeUntil = state.SmokeUntil = state.ForwardSince = 0;
            state.InSmoke = false;
        }
    }

    private static void RefillDuelOpponent(CCSPlayerPawn pawn)
    {
        WriteRoundHealth(pawn, pawn.MaxHealth, RandomThirdRules.DuelHealth);
        if (pawn.ArmorValue != 100)
        {
            pawn.ArmorValue = 100;
            Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_ArmorValue");
        }
        if (pawn.WeaponServices is not { } services) return;
        foreach (var handle in services.MyWeapons)
        {
            if (handle.Value is not { IsValid: true } weapon || !CaorenCup.Contracts.CaorenCupDamageSources.IsGun(weapon.DesignerName) ||
                weapon.As<CCSWeaponBase>().VData is not { Handle: not 0 } data) continue;
            _ = CaorenCup.Contracts.CaorenCupWeaponAmmo.AddClip(weapon, data.MaxClip1);
            weapon.ReserveAmmo[0] = Math.Max(0, data.PrimaryReserveAmmoMax);
            Utilities.SetStateChanged(weapon, "CBasePlayerWeapon", "m_pReserveAmmo");
        }
    }

    private bool ApplySpecialHealth(CCSPlayerController player, CCSPlayerPawn pawn, PassiveState passive, string id, bool partners)
    {
        var now = Server.CurrentTime;
        if (_match.IsSealed(id))
        {
            SetPassiveHealth(pawn, passive, RandomAttributes.MaxHealth(PlayerBaseHealth(id, passive), false, 0), false);
            return true;
        }
        var combat = Rules() is { WarmupPeriod: false, FreezePeriod: false };
        var key = !combat ? null : _match.Level(id, RandomCatalog.OldEra) > 0 ? RandomCatalog.OldEra :
            _match.Level(id, RandomCatalog.HalfLife) > 0 ? RandomCatalog.HalfLife : null;
        if (key is null) return false;
        if (!_roundHealth.TryGetValue(id, out var special) || special.Key != key)
            _roundHealth[id] = special = new(key,
                key == RandomCatalog.OldEra ? RandomThirdRules.OldEraHealth : RandomThirdRules.HalfLifeHealth, now + 5);
        var health = special.Initialized ? pawn.Health : special.Maximum;
        special.Initialized = true;
        if (partners && !special.PartnersAdded)
        {
            special.Maximum += 50;
            health += 50;
            special.PartnersAdded = true;
            _partnerHealed.Add(id);
        }
        if (key == RandomCatalog.HalfLife)
            while (now >= special.Next)
            {
                special.Maximum = RandomThirdRules.HalveUp(special.Maximum);
                health = RandomThirdRules.HalveUp(health);
                special.Next += 5;
            }
        _unsealing.Remove(id);
        passive.AppliedMaxHealth = special.Maximum;
        WriteRoundHealth(pawn, special.Maximum, health);
        if (key == RandomCatalog.OldEra &&
            pawn.WeaponServices?.As<CCSPlayer_WeaponServices>() is { } weapons &&
            weapons.ActiveWeapon.Value is { DesignerName: var name } && !IsKnife(name) && name != "weapon_c4" &&
            weapons.NextAttack < now + 0.10f)
        {
            weapons.NextAttack = now + 0.15f;
            Utilities.SetStateChanged(pawn, "CBasePlayerPawn", "m_pWeaponServices");
        }
        return true;
    }

    private static void WriteRoundHealth(CCSPlayerPawn pawn, int maximum, int current)
    {
        var health = Math.Clamp(current, 1, maximum);
        if (pawn.MaxHealth != maximum)
        {
            pawn.MaxHealth = maximum;
            Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iMaxHealth");
        }
        if (pawn.Health != health)
        {
            pawn.Health = health;
            Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
        }
    }

    private static void SetPassiveHealth(CCSPlayerPawn pawn, PassiveState passive, int maximum, bool grantIncrease)
    {
        var increase = grantIncrease ? Math.Max(0, maximum - passive.AppliedMaxHealth) : 0;
        passive.AppliedMaxHealth = maximum;
        WriteRoundHealth(pawn, maximum, pawn.Health + increase);
    }

    private void ResetThirdBatch()
    {
        _currentSealed = null;
        _unsealing.Clear();
        _duelRestored.Clear();
        _roundHealth.Clear();
        _partnerBoosts.Clear();
        _partnerHealed.Clear();
        ResetThirdIntel();
    }
}
