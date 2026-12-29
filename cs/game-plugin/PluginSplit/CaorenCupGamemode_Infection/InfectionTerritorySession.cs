namespace CaorenCup.Gamemodes.Infection;

internal sealed record InfectionTerritoryTuning(double ExpansionSeconds, float Radius, double WarningSeconds)
{
    internal bool IsValid => ExpansionSeconds is >= 1 and <= 300 && Radius is >= 32 and <= 256 && WarningSeconds is >= 0 and <= 30;
}

// Runtime policy shared by the CSS adapter and offline checks. No delayed engine callbacks.
internal sealed class InfectionTerritorySession
{
    private readonly InfectionTerritoryRound _round;
    private readonly InfectionTerritoryTuning _tuning;
    private readonly Random _random;
    private readonly double _start;
    private double _nextSample;
    private double _nextExpansion;
    private bool _closed;
    private readonly bool _trackAddons;
    private Action<int, InfectionTerritorySide, InfectionTerritorySide>? _paint;
    private InfectionLiveNavigation? _navigation;
    internal InfectionTerritoryMap Map => _round.Map;
    internal InfectionLiveNavigation? Navigation => _closed ? null : _navigation;
    private readonly Dictionary<int, (InfectionTerritorySide First, InfectionTerritorySide Second)> _painted = [];

    internal InfectionTerritorySession(InfectionTerritoryMap map, InfectionTerritoryTuning tuning, double now, Random random)
    {
        _round = new(map, TimeSpan.FromSeconds(tuning.WarningSeconds));
        _tuning = tuning;
        _random = random;
        _start = _nextSample = now;
        _nextExpansion = now + tuning.ExpansionSeconds;
        _trackAddons = InfectionTerritoryAddons.AttachSession(this);
    }

    internal void Observe(double now, Func<IReadOnlyDictionary<string, InfectionTerritoryPresence>> sample,
        Func<InfectionTerritoryPortal, bool> reachable, Action<int, InfectionTerritorySide, InfectionTerritorySide> paint, Action<int> warn, bool force = false)
    {
        if (_closed || (!force && now < _nextSample)) return;
        _nextSample = now + .15;
        // R24 passes the live matcher as a bound method, not a recreated or cached map.
        if (_trackAddons)
        {
            _navigation = reachable.Target as InfectionLiveNavigation;
            _paint = paint;
        }
        var oldRed = _round.Map.Territories.Where(z => IsRed(z.Id)).Select(z => z.Id).ToHashSet();
        var presence = sample();
        if (_closed) return;
        _round.UpdateCoverage(TimeSpan.FromSeconds(now - _start), presence);
        if (now >= _nextExpansion)
        {
            _nextExpansion = now + _tuning.ExpansionSeconds; // No catch-up cascade after a server hitch.
            var options = _round.GetExpansionOptions().ToArray();
            _random.Shuffle(options);
            foreach (var edge in options)
            {
                bool connected = _round.Map.Portals.Any(p => !_closed && Links(p, edge.SourceId, edge.TargetId) && reachable(p));
                if (_closed) return;
                if (connected && _round.TryExpandOne(edge)) break;
            }
        }
        int newlyRed = _round.Map.Territories.Count(z => IsRed(z.Id) && !oldRed.Contains(z.Id));
        if (newlyRed > 0 && _tuning.WarningSeconds > 0) warn(newlyRed);
        Paint(paint);
    }

    internal InfectionPurification Purify(string origin, Func<IEnumerable<string>> nearby) =>
        _paint is { } paint ? Purify(origin, nearby, paint) : InfectionPurification.Unavailable;

    internal InfectionPurification Purify(string origin, Func<IEnumerable<string>> nearby, Action<int, InfectionTerritorySide, InfectionTerritorySide> paint)
    {
        if (_closed || !_round.Map.ById.ContainsKey(origin)) return InfectionPurification.Unavailable;
        var result = _round.Purify(origin, nearby);
        if (result == InfectionPurification.Purified) Paint(paint);
        return _closed ? InfectionPurification.Unavailable : result;
    }

    private void Paint(Action<int, InfectionTerritorySide, InfectionTerritorySide> paint)
    {
        if (_closed) return;
        for (int i = 0; i < _round.Map.Portals.Count; ++i)
        {
            var portal = _round.Map.Portals[i];
            var next = (_round.GetState(portal.FirstTerritoryId).Owner, _round.GetState(portal.SecondTerritoryId).Owner);
            if (_painted.TryGetValue(i, out var prior)
                ? prior != next && (prior.First != prior.Second || next.Item1 != next.Item2)
                : next.Item1 != next.Item2)
            {
                paint(i, next.Item1, next.Item2);
                if (_closed) return;
            }
            _painted[i] = next;
        }
    }

    internal InfectionSpawnSelection SelectSpawn(Func<InfectionSpawnCandidate, InfectionSpawnClearance> clearance)
    {
        if (_closed) return new(InfectionSpawnTier.NativeT, null);
        var frontline = _round.Map.Territories.Where(z => IsRed(z.Id) && z.Neighbors.Any(id => !IsRed(id)))
            .Select(z => z.Id).ToHashSet(StringComparer.Ordinal);
        // A geometry callback may invalidate this session while a candidate is being checked.
        var result = _round.SelectSpawn(frontline,
            point => _closed ? InfectionSpawnClearance.Blocked : clearance(point), _random);
        return _closed ? new(InfectionSpawnTier.NativeT, null) : result;
    }

    internal void Close(Action clear)
    {
        _closed = true;
        _navigation = null;
        _paint = null;
        _painted.Clear();
        clear(); // Also retry previously failed removals; never reopen this session.
    }

    internal InfectionTerritoryState? StateAt(string? id) =>
        !_closed && id is not null && Map.ById.ContainsKey(id) ? _round.GetState(id) : null;

    private bool IsRed(string id) => _round.GetState(id).Owner == InfectionTerritorySide.T;
    private static bool Links(InfectionTerritoryPortal p, string first, string second) =>
        (p.FirstTerritoryId == first && p.SecondTerritoryId == second) || (p.FirstTerritoryId == second && p.SecondTerritoryId == first);
}

internal sealed class InfectionSpawnProtection
{
    private readonly Dictionary<uint, (double Until, System.Numerics.Vector3 Origin)> _leases = [];
    internal InfectionSpawnProtection() => InfectionTerritoryAddons.AttachProtection(this);

    internal void Grant(uint pawn, double now, System.Numerics.Vector3 position, float homeProximity)
        => _leases[pawn] = (now + 2 + 2 * Math.Clamp(homeProximity, 0, 1), position);
    internal bool Check(uint pawn, double now, System.Numerics.Vector3 position, bool movedOrAttacked)
    {
        if (!_leases.TryGetValue(pawn, out var lease)) return false;
        if (!movedOrAttacked && now < lease.Until && System.Numerics.Vector3.DistanceSquared(position, lease.Origin) < 16) return true;
        _leases.Remove(pawn);
        return false;
    }
    internal int Remaining(uint pawn, double now) => _leases.TryGetValue(pawn, out var lease)
        ? Math.Max(0, (int)Math.Ceiling(lease.Until - now)) : 0;
    internal void Revoke(uint pawn) => _leases.Remove(pawn);
    internal void Retain(IReadOnlySet<uint> live) { foreach (var pawn in _leases.Keys.ToArray()) if (!live.Contains(pawn)) Revoke(pawn); }
    internal void Clear() => _leases.Clear();
}

// Keep the most recent outside value as the baseline. Only restore a field we still own.
internal sealed class InfectionSpeedCaps
{
    private readonly Dictionary<uint, (float Before, float Applied)> _leases = [];
    internal IEnumerable<uint> Owned => _leases.Keys;
    internal void Apply(uint pawn, float current, float cap, Action<float> write)
    {
        if (!float.IsFinite(current)) return;
        bool ownsCurrent = _leases.TryGetValue(pawn, out var lease) && current == lease.Applied;
        var baseline = ownsCurrent ? lease.Before : current;
        var target = Math.Min(baseline, cap);
        if (target != baseline)
            _leases[pawn] = (baseline, target);
        if (current != target)
            write(target);
        if (target == baseline)
            _leases.Remove(pawn);
    }
    internal void Release(uint pawn, float current, Action<float> write)
    {
        if (_leases.TryGetValue(pawn, out var lease) && current == lease.Applied && current != lease.Before)
            write(lease.Before);
        _leases.Remove(pawn);
    }
}

internal readonly record struct InfectionHomeRules(string Territory, float BufferDepth, float ProtectionRange);

internal static class InfectionMapGate
{
    internal static bool Allows(InfectionTerritoryMap map, string currentMap, string? navigationSha256,
        Func<InfectionTerritoryMap, bool> liveMatches) =>
        InfectionStockMaps.IsKnown(currentMap) && currentMap == map.Revision.Map && navigationSha256 is not null &&
        string.Equals(map.Revision.NavigationSha256, navigationSha256, StringComparison.OrdinalIgnoreCase) && liveMatches(map);
}
