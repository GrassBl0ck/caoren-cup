#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace CaorenCup.Gamemodes.Infection;

[Flags]
public enum InfectionTerritoryPresence { None = 0, T = 1, CT = 2, Contested = T | CT }

public enum InfectionRedSpawnState { NotRed, Warning, Open }

public readonly record struct InfectionTerritoryState(
    InfectionTerritorySide Owner, InfectionTerritoryPresence Presence, InfectionRedSpawnState RedSpawnState,
    TimeSpan WarningRemaining, TimeSpan GuardOnlyProgress,
    InfectionTerritorySide? CaptureTarget = null, TimeSpan CaptureProgress = default);

public readonly record struct InfectionExpansionEdge(string SourceId, string TargetId);

[Flags]
public enum InfectionSpawnClearance
{
    Unchecked = 0,
    Clear = 1,
    Occupied = 2,
    TooClose = 4,
    VisibleToGuard = 8,
    Blocked = 16
}

public enum InfectionSpawnTier { Frontline, Rear, NativeT }

// NativeT delegates to the engine's native T spawn path; it never returns an offline origin.
public readonly record struct InfectionSpawnSelection(InfectionSpawnTier Tier, InfectionSpawnCandidate? Candidate);

/// <summary>A single round on the caller's game thread. No engine calls, callbacks scheduled, or wall clock reads.</summary>
public sealed class InfectionTerritoryRound
{
    public static readonly TimeSpan CaptureDuration = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan GuardCaptureDuration = CaptureDuration;

    private sealed class Zone(InfectionTerritoryDefinition definition)
    {
        public InfectionTerritoryDefinition Definition { get; } = definition;
        public InfectionTerritorySide Owner = definition.InitialSide;
        public InfectionTerritoryPresence Presence;
        public TimeSpan? CaptureSince;
        public TimeSpan RedSince;
    }

    private readonly Dictionary<string, Zone> _byId;
    private readonly Zone[] _zones;
    private readonly TimeSpan _redWarning;

    public InfectionTerritoryRound(InfectionTerritoryMap map, TimeSpan redWarning)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentOutOfRangeException.ThrowIfLessThan(redWarning, TimeSpan.Zero);
        Map = map;
        _redWarning = redWarning;
        _zones = map.Territories.Select(definition => new Zone(definition)).ToArray();
        _byId = _zones.ToDictionary(z => z.Definition.Id, StringComparer.Ordinal);
    }

    public InfectionTerritoryMap Map { get; }
    public TimeSpan Elapsed { get; private set; }

    public void ResetRound()
    {
        Elapsed = TimeSpan.Zero;
        foreach (var zone in _zones)
        {
            zone.Owner = zone.Definition.InitialSide;
            zone.Presence = InfectionTerritoryPresence.None;
            zone.CaptureSince = null;
            zone.RedSince = TimeSpan.Zero;
        }
    }

    /// <summary>
    /// Advances round time with a complete living-player coverage snapshot (omitted IDs are empty).
    /// Feed snapshots on coverage changes and regularly while the round is live. The current snapshot
    /// takes precedence at an exact boundary: an exit or contest observed at one second cancels capture.
    /// </summary>
    public void UpdateCoverage(TimeSpan elapsed, IReadOnlyDictionary<string, InfectionTerritoryPresence> presence)
    {
        ArgumentNullException.ThrowIfNull(presence);
        ArgumentOutOfRangeException.ThrowIfLessThan(elapsed, Elapsed);
        foreach (var (id, value) in presence)
        {
            if (!_byId.ContainsKey(id) || (value & ~InfectionTerritoryPresence.Contested) != 0)
                throw new ArgumentException($"Invalid territory coverage for '{id}'.", nameof(presence));
        }

        Elapsed = elapsed;
        foreach (var zone in _zones)
        {
            zone.Presence = presence.GetValueOrDefault(zone.Definition.Id);
            if (zone.Definition.PermanentSide.HasValue)
                continue;

            var challenger = SoleOccupant(zone.Presence);
            if (challenger is not { } side || side == zone.Owner)
            {
                zone.CaptureSince = null;
                continue;
            }

            if (zone.Owner != InfectionTerritorySide.Neutral)
            {
                zone.CaptureSince ??= Elapsed;
                if (Elapsed - zone.CaptureSince.Value < CaptureDuration) continue;
            }

            ChangeOwner(zone, side);
        }
    }

    public InfectionTerritoryState GetState(string territoryId)
    {
        var zone = _byId[territoryId];
        var warning = WarningRemaining(zone);
        var spawnState = zone.Owner != InfectionTerritorySide.T ? InfectionRedSpawnState.NotRed :
            warning > TimeSpan.Zero ? InfectionRedSpawnState.Warning : InfectionRedSpawnState.Open;
        var captureTarget = zone.CaptureSince.HasValue ? SoleOccupant(zone.Presence) : null;
        var progress = zone.CaptureSince is { } since ? Elapsed - since : TimeSpan.Zero;
        return new InfectionTerritoryState(zone.Owner, zone.Presence, spawnState, warning,
            captureTarget == InfectionTerritorySide.CT ? progress : TimeSpan.Zero, captureTarget, progress);
    }

    /// <summary>Returns eligible edges at the last observation. The caller decides schedule and edge priority.</summary>
    public IReadOnlyList<InfectionExpansionEdge> GetExpansionOptions()
    {
        var options = new List<InfectionExpansionEdge>();
        foreach (var zone in _zones)
        {
            if (zone.Owner != InfectionTerritorySide.T)
                continue;
            foreach (var neighbor in zone.Definition.Neighbors)
            {
                if (CanExpandInto(_byId[neighbor]))
                    options.Add(new InfectionExpansionEdge(zone.Definition.Id, neighbor));
            }
        }
        return options;
    }

    /// <summary>Uses the latest coverage snapshot, applies at most one edge, and never expands recursively.</summary>
    public bool TryExpandOne(InfectionExpansionEdge edge)
    {
        if (edge.SourceId is null || edge.TargetId is null ||
            !_byId.TryGetValue(edge.SourceId, out var source) || !_byId.TryGetValue(edge.TargetId, out var target) ||
            source.Owner != InfectionTerritorySide.T || !CanExpandInto(target) ||
            !source.Definition.Neighbors.Contains(edge.TargetId, StringComparer.Ordinal))
            return false;

        ChangeOwner(target, InfectionTerritorySide.T);
        if (target.Presence == InfectionTerritoryPresence.CT) target.CaptureSince = Elapsed;
        return true;
    }

    /// <summary>
    /// Within each tier, each cleared point (not each zone) has equal weight. Permanent T home is rear only.
    /// Supply a current frontline classification and a synchronous clearance check that does not modify this round.
    /// Only an explicit Clear accepts a candidate. Runtime placement/ground trace is the engine's responsibility.
    /// </summary>
    public InfectionSpawnSelection SelectSpawn(IReadOnlySet<string> frontlineIds,
        Func<InfectionSpawnCandidate, InfectionSpawnClearance> checkClearance, Random random)
    {
        ArgumentNullException.ThrowIfNull(frontlineIds);
        ArgumentNullException.ThrowIfNull(checkClearance);
        ArgumentNullException.ThrowIfNull(random);
        foreach (var id in frontlineIds)
        {
            if (id is null || !_byId.ContainsKey(id))
                throw new ArgumentException($"Unknown frontline territory '{id}'.", nameof(frontlineIds));
        }

        var front = Choose(frontline: true);
        if (front is not null)
            return new InfectionSpawnSelection(InfectionSpawnTier.Frontline, front);
        var rear = Choose(frontline: false);
        return rear is not null
            ? new InfectionSpawnSelection(InfectionSpawnTier.Rear, rear)
            : new InfectionSpawnSelection(InfectionSpawnTier.NativeT, null);

        InfectionSpawnCandidate? Choose(bool frontline)
        {
            var eligible = new List<InfectionSpawnCandidate>();
            foreach (var zone in _zones)
            {
                if (zone.Owner != InfectionTerritorySide.T || WarningRemaining(zone) > TimeSpan.Zero)
                    continue;
                var definition = zone.Definition;
                var isFrontline = definition.PermanentSide is null && frontlineIds.Contains(definition.Id);
                if (isFrontline != frontline)
                    continue;
                foreach (var point in definition.SpawnCandidates)
                {
                    if (checkClearance(point) == InfectionSpawnClearance.Clear)
                        eligible.Add(point);
                }
            }
            return eligible.Count == 0 ? null : eligible[random.Next(eligible.Count)];
        }
    }

    internal InfectionPurification Purify(string origin, Func<IEnumerable<string>> nearby)
    {
        if (!_byId.TryGetValue(origin, out var center)) return InfectionPurification.Unavailable;
        // Pickup rewards follow the center's ownership, not a neighboring red region.
        if (center.Owner == InfectionTerritorySide.CT) return InfectionPurification.AlreadyGuard;
        if (center.Owner == InfectionTerritorySide.Neutral) return InfectionPurification.Unavailable;
        bool changed = false;
        foreach (var id in nearby().Prepend(origin).Distinct(StringComparer.Ordinal))
        {
            if (!_byId.TryGetValue(id, out var zone) || zone.Definition.PermanentSide is not null ||
                zone.Owner != InfectionTerritorySide.T) continue;
            ChangeOwner(zone, InfectionTerritorySide.CT);
            changed = true;
        }
        return changed ? InfectionPurification.Purified : InfectionPurification.Unavailable;
    }

    private static bool CanExpandInto(Zone target) => target.Owner != InfectionTerritorySide.T &&
        target.Definition.PermanentSide is null && target.Presence != InfectionTerritoryPresence.Contested &&
        target.CaptureSince is null;

    private TimeSpan WarningRemaining(Zone zone)
    {
        if (zone.Owner != InfectionTerritorySide.T || zone.Definition.PermanentSide == InfectionTerritorySide.T)
            return TimeSpan.Zero;
        var age = Elapsed - zone.RedSince;
        return age < _redWarning ? _redWarning - age : TimeSpan.Zero;
    }

    private static InfectionTerritorySide? SoleOccupant(InfectionTerritoryPresence presence) => presence switch
    {
        InfectionTerritoryPresence.T => InfectionTerritorySide.T,
        InfectionTerritoryPresence.CT => InfectionTerritorySide.CT,
        _ => null,
    };

    private void ChangeOwner(Zone zone, InfectionTerritorySide side)
    {
        zone.Owner = side;
        zone.RedSince = side == InfectionTerritorySide.T ? Elapsed : TimeSpan.Zero;
        zone.CaptureSince = null;
    }
}
