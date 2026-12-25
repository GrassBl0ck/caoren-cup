using System.Numerics;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Gamemodes.Infection;

// Keep R24 as the only owner of territory, native fallback and spawn leases. The two
// synchronous construction scopes expose just the instances created by this engine.
internal sealed class InfectionTerritoryAddons : IInfectionRoundEffects
{
    [ThreadStatic] private static Action<InfectionSpawnProtection>? _captureProtection;
    [ThreadStatic] private static Action<InfectionTerritorySession>? _captureSession;
    private readonly InfectionTerritoryEngine _engine;
    private readonly InfectionSpawnProtection _protection;
    private readonly InfectionTerritoryTuning _tuning;
    private readonly Action<string, Exception?> _log;
    private InfectionTerritorySession? _session;
    private readonly Dictionary<int, (uint Pawn, double NextSample, string? Zone)> _hudLocations = [];

    internal InfectionTerritoryAddons(string moduleDirectory, InfectionTerritoryTuning tuning, Action<string, Exception?> log,
        InfectionMapPreparation preparation)
    {
        _tuning = tuning;
        _log = log;
        var previous = _captureProtection;
        InfectionSpawnProtection? protection = null;
        try
        {
            _captureProtection = value => protection = value;
            _engine = new(moduleDirectory, tuning, log, preparation);
        }
        finally { _captureProtection = previous; }
        _protection = protection ?? throw new InvalidOperationException("没有接到领地出生保护状态。");
    }

    internal static void AttachProtection(InfectionSpawnProtection protection) => _captureProtection?.Invoke(protection);
    internal static bool AttachSession(InfectionTerritorySession session)
    {
        if (_captureSession is not { } capture) return false;
        capture(session);
        return true;
    }

    public void Open(double now)
    {
        _session = null;
        var previous = _captureSession;
        try
        {
            _captureSession = value => _session = value;
            _engine.Open(now);
        }
        finally { _captureSession = previous; }
    }

    public void Pulse(double now, IReadOnlyList<InfectionPlayer> live) => _engine.Pulse(now, live);
    public void Spawned(InfectionPlayer entry, bool repeat, double now, Func<IReadOnlyList<InfectionPlayer>> live)
        => _engine.Spawned(entry, repeat, now, live);
    public void PlayerLeft(uint player) => _engine.PlayerLeft(player);
    public void Close()
    {
        _session = null;
        _hudLocations.Clear();
        _engine.Close();
    }

    internal void AttackedOrMoved(uint player, PlayerButtons input) => _engine.AttackedOrMoved(player, input);
    internal HookResult OnDamage(CCSPlayerPawn victim, CTakeDamageInfo info, InfectionRuntime runtime, double now)
        => _engine.OnDamage(victim, info, runtime, now);
    // Caller has already checked that this exact pawn is alive in the authoritative round.
    internal int ProtectionSeconds(uint pawn, double now) => _protection.Remaining(pawn, now);

    internal InfectionTerritoryState? HudTerritory(int slot, CCSPlayerPawn pawn, double now)
    {
        if (_session is not { Navigation: { } navigation } session) return null;
        var handle = pawn.EntityHandle.Raw;
        if (!_hudLocations.TryGetValue(slot, out var location) || location.Pawn != handle || now >= location.NextSample)
        {
            location = (handle, now + InfectionHudSession.RefreshInterval, navigation.TerritoryAt(pawn));
            _hudLocations[slot] = location;
        }
        // Read ownership even when the player's position hasn't changed.
        return session.StateAt(location.Zone);
    }

    internal Vector3? FindBoxLanding(Func<Vector3, bool> vacant)
    {
        if (_session is not { Navigation: { } nav } session) return null;
        try
        {
            var candidates = session.Map.Territories.SelectMany(zone => zone.SpawnCandidates).ToArray();
            Random.Shared.Shuffle(candidates);
            foreach (var point in candidates)
            {
                var hint = InfectionLiveNavigation.To3(point.NavFloorCenter);
                if (!vacant(hint) || InfectionObjectTrace.LocateClearGround(hint) is not { } floor ||
                    !nav.IsLanding(point, floor)) continue;
                var landing = InfectionLiveNavigation.To3(floor);
                if (vacant(landing)) return landing;
            }
        }
        catch (Exception ex) { _log("本次补给落点查询失败；保留 R24 领地与原版复活", ex); }
        return null;
    }

    internal InfectionPurification PurifyNearby(InfectionSpawn spawn)
    {
        if (spawn.Side != InfectionSide.Guard || _session is not { Navigation: { } nav } session ||
            InfectionNative.Controller(spawn.Player) is not { PawnIsAlive: true, PlayerPawn.Value: { IsValid: true, Health: > 0 } pawn } ||
            pawn.EntityHandle.Raw != spawn.Pawn) return InfectionPurification.Unavailable;
        try
        {
            (CCSPlayerPawn, InfectionTerritoryPresence)[] body = [(pawn, InfectionTerritoryPresence.CT)];
            // A zero-radius R24 sample gives the pawn's floor zone, with the same obstruction checks.
            var center = nav.Sample(body, 0);
            if (center.Count != 1) return InfectionPurification.Unavailable;
            return session.Purify(center.Keys.Single(), () => nav.Sample(body, _tuning.Radius).Keys);
        }
        catch (Exception ex)
        {
            _log("本次领地净化查询失败；不替换奖励", ex);
            return InfectionPurification.Unavailable;
        }
    }
}
