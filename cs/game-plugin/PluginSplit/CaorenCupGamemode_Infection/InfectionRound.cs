namespace CaorenCup.Gamemodes.Infection;

internal enum InfectionSide { Observer, Guard, Infected }
internal enum InfectionResult { GuardsByTime, Infected, Void }
internal enum InfectionKillCause { Other, Combat, Event }

internal sealed record InfectionTuning(int GuardPercent = 25,
    double RespawnSeconds = 2, int InfectedHealth = 180)
{
    internal int GuardCount(int players) => Math.Clamp(players * GuardPercent / 100, 1, (players - 1) / 2);
    internal bool IsValid => GuardPercent is >= 1 and <= 49 &&
        RespawnSeconds is >= 0.1 and <= 30 && InfectedHealth is >= 1 and <= 1000;
}

// The engine delivers callbacks one by one even for simultaneous deaths. A tick is committed
// only after it closes; attack credit uses the attacker's faction at that tick's first event.
internal sealed class InfectionRound(IEnumerable<uint> guards, IEnumerable<uint> infected, double start)
{
    internal const int DurationSeconds = 300;
    private readonly Dictionary<uint, InfectionSide> _sides = guards.Select(id => (id, InfectionSide.Guard))
        .Concat(infected.Select(id => (id, InfectionSide.Infected))).ToDictionary(p => p.id, p => p.Item2);
    private readonly HashSet<uint> _dead = [];
    private readonly HashSet<uint> _batchGuards = [];
    private int? _tick;
    private bool _expired;
    private InfectionResult? _lastGuardExit;
    private int _guardCount = guards.Count();

    private double _now;
    internal InfectionRoundId Identity { get; } = new(start + DurationSeconds);
    internal double Deadline => Identity.Deadline;
    internal int Kills { get; private set; }
    internal int LivingGuards => _guardCount;
    internal InfectionResult? Result { get; private set; }
    internal bool CanRespawn => Result is null && _lastGuardExit is null && !_expired;
    internal InfectionSide Side(uint id) => _sides.GetValueOrDefault(id);
    internal bool IsDead(uint id) => _dead.Contains(id);

    internal void Advance(int tick, double now)
    {
        if (Result is not null) return;
        if (_tick != tick)
        {
            if (_tick.HasValue)
            {
                Result = _lastGuardExit ?? (_expired ? InfectionResult.GuardsByTime : null);
                if (Result is not null) return;
            }
            _tick = tick;
            _batchGuards.Clear();
            foreach (var (id, side) in _sides)
                if (side == InfectionSide.Guard) _batchGuards.Add(id);
        }
        _now = now;
        _expired |= now >= Deadline;
    }

    internal bool Death(uint victim, uint? attacker, InfectionKillCause cause)
    {
        var side = Side(victim);
        if (Result is not null || side == InfectionSide.Observer || !_dead.Add(victim)) return false;
        if (side == InfectionSide.Guard)
        {
            _sides[victim] = InfectionSide.Infected;
            if (--_guardCount == 0) _lastGuardExit = InfectionResult.Infected;
        }
        else if (cause == InfectionKillCause.Combat && attacker is uint killer && killer != victim &&
                 _batchGuards.Contains(killer))
        {
            Kills++;
            Identity.ReduceTimeForKill();
            _expired |= _now >= Deadline;
        }
        return true;
    }

    internal void Disconnect(uint id)
    {
        if (Result is not null || !_sides.Remove(id, out var side)) return;
        _dead.Remove(id);
        if (side == InfectionSide.Guard && --_guardCount == 0) _lastGuardExit = InfectionResult.Void;
    }

    internal void Respawned(uint id) => _dead.Remove(id);
}

// Native player_death reports bare CS weapon names (or weapon_* in some modes). Environment,
// entity I/O and custom events are not combat. Phase 3 can submit Event explicitly.
internal static class InfectionCombat
{
    private static readonly HashSet<string> Weapons = new(StringComparer.OrdinalIgnoreCase)
    {
        "ak47", "aug", "awp", "bizon", "cz75a", "deagle", "elite", "famas", "fiveseven", "g3sg1", "galilar",
        "glock", "hkp2000", "m249", "m4a1", "m4a1_silencer", "mac10", "mag7", "mp5sd", "mp7", "mp9",
        "negev", "nova", "p250", "p90", "revolver", "sawedoff", "scar20", "sg556", "ssg08", "tec9",
        "ump45", "usp_silencer", "xm1014", "hegrenade", "inferno", "molotov", "incgrenade", "taser", "bayonet"
    };

    internal static InfectionKillCause Classify(string? weapon)
    {
        var name = weapon ?? string.Empty;
        if (name.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase)) name = name[7..];
        return name.StartsWith("knife", StringComparison.OrdinalIgnoreCase) || Weapons.Contains(name)
            ? InfectionKillCause.Combat : InfectionKillCause.Other;
    }
}
