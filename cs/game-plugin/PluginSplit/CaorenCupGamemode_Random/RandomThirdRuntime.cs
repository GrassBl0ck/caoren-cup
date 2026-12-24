using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class CaorenCupRandomPlugin
{
    internal sealed class RoundHealth(string key, int maximum, int bonus, float next)
    {
        public readonly string Key = key;
        public int Maximum = maximum;
        private int _previousBonus = bonus;
        public float Next = next;
        private bool _initialized;

        public int Advance(int current, int nextBonus, float now)
        {
            var health = _initialized ? current : Maximum;
            _initialized = true;
            if (Key != RandomCatalog.HalfLife) return health;

            // Reapplying the entire bonus would recreate the portion already halved.
            var increase = nextBonus - _previousBonus;
            _previousBonus = nextBonus;
            Maximum = Math.Max(1, Maximum + increase);
            health = Math.Min(Maximum, health + Math.Max(0, increase));
            while (now >= Next)
            {
                Maximum = RandomThirdRules.HalveUp(Maximum);
                health = RandomThirdRules.HalveUp(health);
                Next += 5;
            }
            return health;
        }
    }

    private readonly Dictionary<string, RoundHealth> _roundHealth = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _partners = new(StringComparer.Ordinal);
    private readonly HashSet<byte> _partnerTeams = [];
    private readonly Dictionary<string, LegacyBonus> _legacy = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _overheal = new(StringComparer.Ordinal);
    private readonly DuelWindow _western = new();

    private bool OldEra(CCSPlayerController player) => _match.Level(Id(player), RandomCatalog.OldEra) > 0 &&
        Rules() is { WarmupPeriod: false, FreezePeriod: false };

    private bool PartnersBoosted(string id) => _partners.ContainsKey(id);
    private LegacyBonus Legacy(string id) => _legacy.GetValueOrDefault(id);
    private bool DuelBoosted(string id, double now) => _western.Boosted(id, now);

    private float NearbyArmy(CCSPlayerController player)
    {
        var level = _match.Level(Id(player), RandomCatalog.ArmyTogether);
        if (level == 0 || player.PlayerPawn.Value?.AbsOrigin is not { } origin) return 0;
        return RandomThirdRules.ArmyReduction(Utilities.GetPlayers().Count(other =>
            Participant(other) && other.PawnIsAlive && other.Slot != player.Slot &&
            other.TeamNum == player.TeamNum && Distance(origin, other.PlayerPawn.Value?.AbsOrigin) <= 300), level);
    }

    private void TickThirdBatch(CCSPlayerController[] live, bool combat, float now)
    {
        if (!combat) return;
        var t = live.Where(player => player.TeamNum == 2).ToArray();
        var ct = live.Where(player => player.TeamNum == 3).ToArray();
        if (t.Length == 1 && ct.Length == 1)
        {
            var first = Id(t[0]);
            var second = Id(ct[0]);
            if (_western.Enter(first, second, _match.Level(first, RandomCatalog.DuelDomain) > 0,
                _match.Level(second, RandomCatalog.DuelDomain) > 0, now))
            {
                if (_western.Boosted(first, now)) Heal(t[0].PlayerPawn.Value!, 50);
                if (_western.Boosted(second, now)) Heal(ct[0].PlayerPawn.Value!, 50);
            }
            if (_western.Scan(now))
            {
                ShowDuelEcho(t[0], ct[0]);
                ShowDuelEcho(ct[0], t[0]);
            }
        }
        else _western.Leave();

        TryPartner(t);
        TryPartner(ct);
        TickThirdIntel(live, now);
    }

    private void TryPartner(CCSPlayerController[] team)
    {
        if (team.Length != 2 || _partnerTeams.Contains(team[0].TeamNum)) return;
        var a = Id(team[0]);
        var b = Id(team[1]);
        if (_match.Level(a, RandomCatalog.BestPartners) == 0 &&
            _match.Level(b, RandomCatalog.BestPartners) == 0) return;
        _partnerTeams.Add(team[0].TeamNum);
        _partners[a] = b;
        _partners[b] = a;
    }

    private bool ApplySpecialHealth(CCSPlayerController player, CCSPlayerPawn pawn, PassiveState passive, string id, int bonus)
    {
        var now = Server.CurrentTime;
        var key = _match.Level(id, RandomCatalog.OldEra) > 0 ? RandomCatalog.OldEra :
            _match.Level(id, RandomCatalog.HalfLife) > 0 ? RandomCatalog.HalfLife : null;
        if (key is null || Rules() is not { WarmupPeriod: false, FreezePeriod: false }) return false;
        if (!_roundHealth.TryGetValue(id, out var special) || special.Key != key)
            _roundHealth[id] = special = new(key,
                key == RandomCatalog.OldEra ? RandomThirdRules.OldEraHealth : RandomThirdRules.HalfLifeHealth, bonus, now + 5);
        var health = special.Advance(pawn.Health, bonus, now);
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
        _western.Reset();
        _roundHealth.Clear();
        _partners.Clear();
        _partnerTeams.Clear();
        _legacy.Clear();
        _overheal.Clear();
        ResetCombatState();
        ResetThirdIntel();
    }
}
