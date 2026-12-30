using Vector = CounterStrikeSharp.API.Modules.Utils.Vector;
using System.Numerics;
using System.Security.Cryptography;
using CaotaiCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaotaiCup.Gamemodes.Infection;

internal sealed class InfectionTerritoryEngine(string moduleDirectory, InfectionTerritoryTuning tuning,
    Action<string, Exception?> log, InfectionMapPreparation preparation) : IInfectionRoundEffects
{
    private const float MinimumGuardDistance = 224;
    private const PlayerButtons MoveOrAttack = PlayerButtons.Forward | PlayerButtons.Back | PlayerButtons.Moveleft |
        PlayerButtons.Moveright | PlayerButtons.Jump | PlayerButtons.Attack | PlayerButtons.Attack2;
    private readonly InfectionCurtainEntities _curtains = new((edge, ex) => log($"光幕 {edge} 操作失败", ex));
    private readonly InfectionSpawnProtection _protection = new();
    private readonly InfectionSpeedCaps _speed = new();
    private readonly Dictionary<uint, uint> _pawnsByPlayer = [];
    private InfectionTerritorySession? _session;
    private InfectionTerritoryMap? _map;
    private InfectionLiveNavigation? _nav;
    private bool _open;

    public void Open(double now)
    {
        _open = true;
        try
        {
            var (map, nav) = preparation.Bind(moduleDirectory, Server.MapName);
            _session = new(map, tuning, now, Random.Shared);
            _map = map;
            _nav = nav;
        }
        catch (Exception ex) { DisableDynamic(ex); }
    }

    public void Pulse(double now, IReadOnlyList<InfectionPlayer> live)
    {
        if (!_open) return;
        var ids = new HashSet<uint>();
        var guardsInBuffer = new HashSet<uint>();
        foreach (var entry in live)
        {
            if (Pawn(entry) is not { AbsOrigin: { } origin } pawn) continue;
            uint id = pawn.EntityHandle.Raw;
            ids.Add(id);
            if (entry.Side == InfectionSide.Infected)
            {
                var p = InfectionNative.Controller(entry.Id);
                _protection.Check(id, now, InfectionLiveNavigation.To3(origin), p is not null && (p.Buttons & MoveOrAttack) != 0);
            }
            else if (Depth(pawn) is > 0 and var depth)
            {
                guardsInBuffer.Add(id);
                _speed.Apply(id, pawn.VelocityModifier, 1 - .45f * depth, v => SetSpeed(pawn, v));
            }
        }
        _protection.Retain(ids);
        foreach (var id in _speed.Owned.Where(id => !guardsInBuffer.Contains(id)).ToArray()) ReleaseSpeed(id);
        Observe(now, live);
    }

    public void Spawned(InfectionPlayer entry, bool repeat, double now, Func<IReadOnlyList<InfectionPlayer>> live)
    {
        if (!_open || entry.Side != InfectionSide.Infected || Pawn(entry) is not { } pawn) return;
        PlayerLeft(entry.Id);
        Vector? landingTarget = null;
        if (repeat && _nav is { } nav && _session is { } round)
        {
            try
            {
                // Do not let the transient original T spawn count toward coverage before relocation.
                Observe(now, live().Where(p => p.Id != entry.Id).ToArray(), force: true);
                if (_session == round)
                {
                    // Include *all* living bodies in the collision check (even a non-roster body).
                    var bodies = Utilities.GetPlayers().Where(p => p.IsValid && p.PawnIsAlive)
                        .Select(p => (p.Team, Pawn: p.PlayerPawn.Value)).Where(x => x.Pawn is { IsValid: true }).ToArray();
                    var everyone = bodies.Select(p => p.Pawn!).ToArray();
                    var guards = bodies.Where(p => p.Team == CsTeam.CounterTerrorist).Select(p => p.Pawn!).ToArray();
                    var positions = new Dictionary<InfectionSpawnCandidate, Vector>();
                    var choice = round.SelectSpawn(point =>
                    {
                        if (!nav.FileAreas.TryGetValue((uint)point.AreaId, out var area) ||
                            InfectionSpawnTrace.LocateClearSpawn(pawn, area, InfectionLiveNavigation.ToNative(InfectionLiveNavigation.To3(point.NavFloorCenter)),
                                everyone, guards, MinimumGuardDistance) is not { } landing || !nav.IsLanding(point, landing))
                            return InfectionSpawnClearance.Blocked;
                        positions.Add(point, landing);
                        return InfectionSpawnClearance.Clear;
                    });
                    if (choice.Candidate is { } candidate) landingTarget = positions[candidate];
                }
            }
            catch (Exception ex) { DisableDynamic(ex); }
        }
        if (!_open || Pawn(entry) is null) return;
        if (landingTarget is not null)
        {
            RelocateOrKeepNative(pawn, landingTarget);
            if (!_open || Pawn(entry) is null) return;
        }
        var origin = pawn.AbsOrigin;
        if (origin is null) return;
        float bonus = 0;
        try { bonus = _nav?.HomeProximity(pawn) ?? 0; }
        catch (Exception ex) { DisableDynamic(ex); }
        uint id = pawn.EntityHandle.Raw;
        _pawnsByPlayer[entry.Id] = id;
        _protection.Grant(id, now, InfectionLiveNavigation.To3(origin), bonus);
    }

    private void RelocateOrKeepNative(CCSPlayerPawn pawn, Vector target)
    {
        // A reject before Teleport leaves the original, independently selected T point untouched.
        if (pawn.AbsOrigin is not { } origin) return;
        var old = new Vector(origin.X, origin.Y, origin.Z);
        try { TeleportChecked(pawn, target); }
        catch (Exception error)
        {
            // If even restoration fails, let the plugin stop rather than continue with an unknown spawn.
            try { TeleportChecked(pawn, old); }
            catch (Exception rollback) { throw new AggregateException("候选复活定位失败，无法恢复原生 T 点。", error, rollback); }
            DisableDynamic(error);
        }
    }

    private static void TeleportChecked(CCSPlayerPawn pawn, Vector target)
    {
        pawn.Teleport(target, velocity: new Vector(0, 0, 0));
        if (pawn.AbsOrigin is not { } actual || !(System.Numerics.Vector3.DistanceSquared(
                InfectionLiveNavigation.To3(actual), InfectionLiveNavigation.To3(target)) <= 4))
            throw new InvalidOperationException("感染者未到达预期复活点。");
    }

    public void PlayerLeft(uint player)
    {
        if (_pawnsByPlayer.Remove(player, out var pawn)) _protection.Revoke(pawn);
    }

    internal void AttackedOrMoved(uint player, PlayerButtons input)
    {
        if (_open && (input & MoveOrAttack) != 0 && _pawnsByPlayer.TryGetValue(player, out var pawn)) _protection.Revoke(pawn);
    }

    internal HookResult OnDamage(CCSPlayerPawn victim, CTakeDamageInfo info, InfectionRuntime runtime, double now)
    {
        if (!_open || !runtime.TeamsLocked) return HookResult.Continue;
        CCSPlayerPawn? attacker = null;
        InfectionPlayer? source = null;
        if (info.Attacker.Value is { IsValid: true } entity)
        {
            if (entity.DesignerName == "player") attacker = entity.As<CCSPlayerPawn>();
            else if (entity.DesignerName == "cs_player_controller") attacker = entity.As<CCSPlayerController>().PlayerPawn.Value;
            source = attacker is not null ? Participant(attacker, runtime) : null;
            if (source is { Side: InfectionSide.Infected } t && attacker!.EntityHandle.Raw != victim.EntityHandle.Raw)
                AttackedOrMoved(t.Id, PlayerButtons.Attack);
        }
        if (Participant(victim, runtime) is { Side: InfectionSide.Infected } target && victim.AbsOrigin is { } feet &&
            _protection.Check(victim.EntityHandle.Raw, now, InfectionLiveNavigation.To3(feet),
                InfectionNative.Controller(target.Id) is { } player && (player.Buttons & MoveOrAttack) != 0)) return HookResult.Handled;
        if (source is { Side: InfectionSide.Guard } && attacker is not null && Depth(attacker) is > 0 and var depth)
            info.Damage *= 1 - .55f * depth;
        return HookResult.Continue;
    }

    public void Close()
    {
        _open = false;
        _protection.Clear();
        _pawnsByPlayer.Clear();
        var session = _session;
        _session = null;
        _nav = null;
        _map = null;
        var failures = new List<Exception>();
        Try(() => { if (session is not null) session.Close(_curtains.ClearAll); else _curtains.ClearAll(); });
        foreach (var pawn in _speed.Owned.ToArray()) Try(() => ReleaseSpeed(pawn));
        if (failures.Count > 0) throw new AggregateException("生化领地清理未完成。", failures);
        void Try(Action action) { try { action(); } catch (Exception ex) { failures.Add(ex); } }
    }

    private void Observe(double now, IReadOnlyList<InfectionPlayer> live, bool force = false)
    {
        if (_nav is not { } nav || _session is not { } session || _map is not { } map) return;
        try
        {
            session.Observe(now, () => nav.Sample(live.Select(p => (Pawn: Pawn(p), p.Side))
                .Where(p => p.Pawn is not null).Select(p => (p.Pawn!, p.Side == InfectionSide.Guard
                    ? InfectionTerritoryPresence.CT : InfectionTerritoryPresence.T)), radius: 0), nav.CanUse,
                (index, firstSide, secondSide) =>
                {
                    var portal = map.Portals[index];
                    var faces = firstSide != secondSide && nav.CanUse(portal) && nav.TryCrossing(portal, out var a, out var b)
                        ? InfectionCurtainGeometry.MakeFaces(a, b, firstSide, secondSide) : [];
                    _curtains.Set(index, faces);
                }, count => CaotaiCupChat.PrintToChatAll($"{count} 处领地被感染，{tuning.WarningSeconds:0.##} 秒后开放感染者候选复活点。"), force);
        }
        catch (Exception ex) { DisableDynamic(ex); }
    }

    private void DisableDynamic(Exception failure)
    {
        var session = _session;
        _session = null;
        _nav = null;
        _map = null;
        log("本回合停用动态领地及候选复活，保留原版出生点", failure);
        try { if (session is not null) session.Close(_curtains.ClearAll); else _curtains.ClearAll(); }
        catch (Exception ex) { log("领地光幕仍需在回合清理时重试", ex); }
        foreach (var pawn in _speed.Owned.ToArray()) ReleaseSpeed(pawn);
    }

    private float Depth(CCSPlayerPawn pawn)
    {
        try { return _nav?.GuardDepth(pawn) ?? 0; }
        catch (Exception ex) { DisableDynamic(ex); return 0; }
    }

    private static InfectionPlayer? Participant(CCSPlayerPawn pawn, InfectionRuntime runtime) =>
        pawn.Controller.Value is { IsValid: true } controller && runtime.IsLivePawn(controller.EntityHandle.Raw, pawn.EntityHandle.Raw, out var entry)
            ? entry : null;

    private static CCSPlayerPawn? Pawn(InfectionPlayer entry) =>
        entry.AlivePawn is uint pawnId && InfectionNative.Controller(entry.Id) is { PawnIsAlive: true } p &&
        p.PlayerPawn.Value is { IsValid: true } pawn && pawn.EntityHandle.Raw == pawnId ? pawn : null;

    private static void SetSpeed(CCSPlayerPawn pawn, float value)
    {
        pawn.VelocityModifier = value;
        Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_flVelocityModifier");
    }

    private void ReleaseSpeed(uint id)
    {
        var pawn = new CHandle<CCSPlayerPawn>(id).Value;
        _speed.Release(id, pawn is { IsValid: true } ? pawn.VelocityModifier : float.NaN, value => SetSpeed(pawn!, value));
    }
}

// Cache only the validated, immutable managed graph. The source bytes are
// compared on every use. Live navigation handles belong to the current round.
internal sealed class InfectionMapPreparation
{
    internal sealed record Profile(byte[] Source, InfectionTerritoryMap Map, InfectionHomeRules Home, int AreaCount)
    {
        internal IReadOnlyDictionary<uint, Vector3[]>? Polygons { get; set; }
    }
    private Profile? _profile;

    internal void Clear() => _profile = null;

    private static Profile Parse(byte[] source)
    {
        using var config = new MemoryStream(source, writable: false);
        var map = InfectionTerritoryMap.LoadOfflineCandidate(config);
        config.Position = 0;
        using var doc = System.Text.Json.JsonDocument.Parse(config);
        var root = doc.RootElement;
        int areaCount = root.GetProperty("partition").GetProperty("playerAreas").GetInt32();
        var buffer = root.GetProperty("tHomeBuffer");
        var home = new InfectionHomeRules(buffer.GetProperty("territoryId").GetString() ?? "",
            buffer.GetProperty("fullDepthUnits").GetSingle(), buffer.GetProperty("protectionRangeUnits").GetSingle());
        if (!map.ById.TryGetValue(home.Territory, out var homeZone) || homeZone.PermanentSide != InfectionTerritorySide.T ||
            homeZone.Neighbors.Count == 0 || !(home.BufferDepth is >= 32 and <= 512 && home.ProtectionRange is >= 32 and <= 512))
            throw new InvalidDataException("T 家缓冲带配置无效。");
        return new(source, map, home, areaCount);
    }

    internal Profile ReadProfile(byte[] source)
    {
        if (_profile == null || !source.AsSpan().SequenceEqual(_profile.Source))
            _profile = Parse(source);
        return _profile;
    }

    internal (InfectionTerritoryMap Map, InfectionLiveNavigation Navigation) Bind(string moduleDirectory, string mapName)
    {
        var file = InfectionStockMaps.ReadTerritoryPath(moduleDirectory, mapName);
        var profile = ReadProfile(File.ReadAllBytes(file));
        var (_, map, home, areaCount) = profile;
        var bytes = InfectionNavigationFile.Read(Server.GameDirectory, mapName)
            ?? throw new InvalidDataException($"{mapName} 的导航文件缺失或存在冲突。");
        var navHash = Convert.ToHexString(SHA256.HashData(bytes));
        var fileAreas = InfectionNavigationCompatibility.Bind(map, mapName, navHash, areaCount,
            InfectionSpawnTrace.ReadCurrentMap, areas => InfectionLiveNavigation.Matches(map, areas))
            ?? throw new InvalidDataException($"{mapName} 的导航文件指纹或引擎拓扑与领地配置不符。");
        // Parse only the very bytes verified above. A different profile or a
        // changed hash must never reuse geometry from a previous map.
        var polygons = profile.Polygons ??= InfectionNavigationPolygons.Read(bytes, areaCount);
        return (map, new InfectionLiveNavigation(map, home, fileAreas, polygons));
    }
}
