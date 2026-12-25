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
        public int AppliedHalvings { get; private set; }

        public int Advance(int current, int nextBonus, float now)
        {
            AppliedHalvings = 0;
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
                if (Maximum > 1) AppliedHalvings++;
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
        var t = new SmallTeam();
        var ct = new SmallTeam();
        foreach (var player in live)
        {
            switch (player.TeamNum)
            {
                case 2: t.Add(player); break;
                case 3: ct.Add(player); break;
            }
        }
        if (t.Count == 1 && ct.Count == 1 && t.First is { } terrorist && ct.First is { } counter)
        {
            var first = Id(terrorist);
            var second = Id(counter);
            if (_western.Enter(first, second, _match.Level(first, RandomCatalog.DuelDomain) > 0,
                _match.Level(second, RandomCatalog.DuelDomain) > 0, now))
            {
                if (_western.Boosted(first, now))
                {
                    var restored = Heal(terrorist.PlayerPawn.Value!, 50);
                    RecordCardFact(first, RandomCatalog.DuelDomain, "duelRestored", restored);
                }
                if (_western.Boosted(second, now))
                {
                    var restored = Heal(counter.PlayerPawn.Value!, 50);
                    RecordCardFact(second, RandomCatalog.DuelDomain, "duelRestored", restored);
                }
            }
            if (_western.Scan(now))
            {
                ShowDuelEcho(terrorist, counter);
                ShowDuelEcho(counter, terrorist);
            }
        }
        else _western.Leave();

        TryPartner(t);
        TryPartner(ct);
        TickThirdIntel(live, now);
    }

    // Only a solo survivor or the last pair on a team can trigger these effects.
    private struct SmallTeam
    {
        public int Count;
        public CCSPlayerController? First;
        public CCSPlayerController? Second;

        public void Add(CCSPlayerController player)
        {
            if (Count == 0) First = player;
            else if (Count == 1) Second = player;
            Count++;
        }
    }

    private void TryPartner(SmallTeam team)
    {
        if (team.Count != 2 || team.First is not { } first || team.Second is not { } second ||
            _partnerTeams.Contains(first.TeamNum)) return;
        var a = Id(first);
        var b = Id(second);
        if (_match.Level(a, RandomCatalog.BestPartners) == 0 &&
            _match.Level(b, RandomCatalog.BestPartners) == 0) return;
        _partnerTeams.Add(first.TeamNum);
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
        if (special.AppliedHalvings > 0)
            RecordCardFact(id, RandomCatalog.HalfLife, "healthHalvings", special.AppliedHalvings);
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
