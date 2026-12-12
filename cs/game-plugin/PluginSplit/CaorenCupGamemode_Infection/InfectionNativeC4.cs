using Stopwatch = System.Diagnostics.Stopwatch;
using System.Numerics;
using CaorenCup.Contracts;
using System.Runtime.InteropServices;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using Vector = CounterStrikeSharp.API.Modules.Utils.Vector;

namespace CaorenCup.Gamemodes.Infection;

// Runs on the game thread. No ticking objective exists before the last second of the warning.
internal sealed class InfectionNativeC4(InfectionC4Map map, ILogger logger)
{
    private const string DesignerName = "planted_c4";
    private const double ConfirmTimeout = 2.0;
    private const double ShockwaveSeconds = 2.0;
    private (InfectionEventSite A, InfectionEventSite B)? _sites;
    private InfectionEventSiteLabel _label;
    private CHandle<CPlantedC4>? _owned;
    private Func<bool>? _current;
    private double _releasedAt;
    private int? _explodedTick;
    private double _explodedAt;
    private readonly InfectionC4Deaths _deaths = new();

    internal bool HasEntity => _owned is not null;
    internal void VerifyMapSites() => CheckSites();

    internal static bool ModeRulesAllow() => ReadBool("mp_ignore_round_win_conditions", true) &&
        ReadBool("mp_give_player_c4", false);

    internal static bool ReleaseRulesAllow() => ModeRulesAllow() &&
        ConVar.Find("host_timescale") is { Type: ConVarType.Float32 } scale && scale.GetPrimitiveValue<float>() == 1f;

    private static bool ReadBool(string name, bool expected) =>
        ConVar.Find(name) is { Type: ConVarType.Bool } cvar && cvar.GetPrimitiveValue<bool>() == expected;

    internal InfectionEventSite Prepare(InfectionEventSiteLabel label)
    {
        var sites = CheckSites();
        _sites = sites;
        _label = label;
        return label switch
        {
            InfectionEventSiteLabel.A => sites.A,
            InfectionEventSiteLabel.B => sites.B,
            _ => throw new InvalidOperationException("天降 C4 没有有效 A/B 点。")
        };
    }

    // False keeps the event and its provenance open across the native think/death callbacks.
    internal bool Blast(Func<bool> isCurrent, Func<double> elapsed)
    {
        if (!isCurrent()) return true;
        if (!ReleaseRulesAllow()) throw new InvalidOperationException("天降 C4 已取消：原生判胜、发包或 1 倍速安全门不符。");
        if (_owned is null)
        {
            var sites = CheckSites();
            if (_sites != sites) throw new InvalidOperationException("天降 C4 已取消：A/B 站点、完整句柄或落点已变。");
            Arm(_label == InfectionEventSiteLabel.A ? sites.A : sites.B, isCurrent, elapsed);
            return false;
        }

        var bomb = ResolveOwned();
        if (bomb is null)
        {
            if (_explodedTick.HasValue) return elapsed() - _explodedAt >= ShockwaveSeconds;
            throw new InvalidOperationException("天降 C4 原生实体在确认爆炸前失效。");
        }
        if (bomb.HasExploded)
        {
            if (_explodedTick is null)
            {
                _explodedTick = Server.TickCount;
                var observedAt = _explodedAt = elapsed();
                logger.LogInformation("{Tag} 天降 C4 原生爆炸已确认：{Site} 点，句柄 {Handle}，tick {Tick}，预告后 {Elapsed:F3}s，距释放 {Delay:F3}s。",
                    CaorenCupChat.Tag, _label, _owned.Raw, _explodedTick, observedAt, observedAt - _releasedAt);
            }
            // The native wave can apply damage after HasExploded is visible (R53/R57).
            return elapsed() - _explodedAt >= ShockwaveSeconds;
        }
        if (elapsed() - _releasedAt >= ConfirmTimeout)
            throw new InvalidOperationException("天降 C4 未能确认原生爆炸，清除自有实体，不重试。");
        return false;
    }

    private void Arm(InfectionEventSite site, Func<bool> isCurrent, Func<double> elapsed)
    {
        var bomb = Utilities.CreateEntityByName<CPlantedC4>(DesignerName);
        if (bomb is not { IsValid: true }) throw new InvalidOperationException("天降 C4 无法创建原生实体。");
        var owned = new CHandle<CPlantedC4>(bomb.EntityHandle.Raw);
        _owned = owned; // Track before the first mutating call, including partial spawn.
        _current = isCurrent;
        bomb.Teleport(position: Vec(site.Floor), velocity: null);
        bomb.DispatchSpawn();
        if (ResolveOwned() is not { } spawned || spawned.OwnerEntity.IsValid || spawned.HasExploded)
            throw new InvalidOperationException("天降 C4 的原生实体未保持有效且中立。");
        spawned.BombSite = site.Index;
        spawned.CannotBeDefused = true;
        spawned.TimerLength = InfectionEventDirector.C4Seconds;
        if (!isCurrent() || InfectionEventNative.IsPaused() || !ReleaseRulesAllow())
            throw new InvalidOperationException("天降 C4 在启动原生计时时已失去当前回合或安全门。");
        var now = Server.CurrentTime;
        _releasedAt = elapsed();
        if (!float.IsFinite(now))
            throw new InvalidOperationException("天降 C4 已取消：原生释放时钟失效。");
        var stamp = Stopwatch.GetTimestamp();
        spawned.C4Blow = now; // R44 release edge: current engine time, not +fuse seconds.
        spawned.BombTicking = true; // Last write; removal still disables ticking first.
        logger.LogInformation("{Tag} 天降 C4 原生释放：{Site} 点，句柄 {Handle}，tick {Tick}，预告后 {Elapsed:F3}s，单调戳 {Stamp}。",
            CaorenCupChat.Tag, site.Label, owned.Raw, Server.TickCount, _releasedAt, stamp);
    }

    private CPlantedC4? ResolveOwned() => _owned is { IsValid: true } owned &&
        owned.Value is { IsValid: true, DesignerName: DesignerName } bomb && bomb.EntityHandle.Raw == owned.Raw ? bomb : null;

    internal void ObserveDamage(int tick, CCSPlayerPawn victim, CTakeDamageInfo info)
    {
        if (_owned is { } owned && _current?.Invoke() == true)
            _deaths.Observe(tick, owned.Raw, info.Inflictor.Raw, victim.EntityHandle.Raw);
    }

    internal bool OwnsDeath(int tick, uint pawn, string weapon, bool hasPlayerAttacker) =>
        _current?.Invoke() == true && _deaths.Consume(tick, pawn, weapon, hasPlayerAttacker);

    internal void Clean()
    {
        _current = null;
        _sites = null;
        _explodedTick = null;
        _deaths.Clear();
        if (ResolveOwned() is { } bomb)
        {
            // UTIL_Remove may be deferred. Disable ticking first even on an armed cancellation.
            bomb.BombTicking = false;
            bomb.Remove();
        }
        _owned = null; // Keep the lease if the native cleanup throws so the director can retry.
    }

    private (InfectionEventSite A, InfectionEventSite B) CheckSites()
    {
        var profile = map.RequireStock(Server.MapName);
        if (!ModeRulesAllow() || Utilities.FindAllEntitiesByDesignerName<CPlantedC4>(DesignerName).Any(b => b.IsValid))
            throw new InvalidOperationException("天降 C4 安全门未通过，或已有原生 C4；不接管现有炸弹。");
        var brushes = new List<InfectionEventBrush>(2);
        foreach (var target in Utilities.FindAllEntitiesByDesignerName<CBombTarget>("func_bomb_target"))
        {
            if (!target.IsValid) continue;
            var skeleton = target.CBodyComponent?.SceneNode?.GetSkeletonInstance();
            if (skeleton is not { Handle: not 0 }) throw new InvalidOperationException("原版爆破区缺少模型。");
            var (min, max) = Bounds(target);
            brushes.Add(new(target.IsBombSiteB ? InfectionEventSiteLabel.B : InfectionEventSiteLabel.A,
                skeleton.ModelState.ModelName, min, max, target.EntityHandle.Raw, target.Index));
        }
        return profile is null ? InfectionEventSites.Resolve(brushes, ClearFloor) :
            InfectionEventSites.ResolveProfile(brushes, profile, ClearFloor);
    }

    private static (Vector3, Vector3) Bounds(CBaseEntity brush)
    {
        var data = new[] { float.NaN, float.NaN, float.NaN, float.NaN, float.NaN, float.NaN };
        var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            var start = pin.AddrOfPinnedObject();
            NativeAPI.GetEntityWorldSpaceAabb(brush.Handle, start, start + 3 * sizeof(float));
            return (new(data[0], data[1], data[2]), new(data[3], data[4], data[5]));
        }
        finally { pin.Free(); }
    }

    private static readonly TraceOptions Solids = new()
    {
        InteractsWith = Contents.Solid | Contents.WorldGeometry | Contents.StaticLevel | Contents.Window |
            Contents.PhysicsProp | Contents.CsgoMoveable | Contents.PlayerClip,
        InteractsExclude = Contents.Trigger | Contents.Player | Contents.Hitbox
    };

    private static Vector3? ClearFloor(Vector3 hint)
    {
        var hit = Trace.TraceEndShape(Vec(hint + 20 * Vector3.UnitZ), Vec(hint - 28 * Vector3.UnitZ), options: Solids);
        var p = new Vector3(hit.EndPos.X, hit.EndPos.Y, hit.EndPos.Z);
        if (hit.IsAllSolid || !(hit.Fraction > 0 && hit.Fraction < 1 && hit.Normal.Z >= .7f && hit.Normal.Z <= 1.01f) ||
            !(Math.Abs(p.Z - hint.Z) <= 16 && Math.Abs(p.X - hint.X) <= .5f && Math.Abs(p.Y - hint.Y) <= .5f)) return null;
        p += Vector3.UnitZ;
        var hull = Trace.TraceHullShape(Vec(p), Vec(p + Vector3.UnitZ), new(-12, -12, 0), new(12, 12, 40), options: Solids);
        return !hull.IsAllSolid && hull.Fraction == 1f ? p : null;
    }

    private static Vector Vec(Vector3 p) => new(p.X, p.Y, p.Z);
}

// One native blast can damage multiple pawns in one tick. Index alone is not identity.
internal sealed class InfectionC4Deaths
{
    private int _tick;
    private readonly HashSet<uint> _pawns = [];

    internal void Observe(int tick, uint source, uint inflictor, uint pawn)
    {
        if (source != inflictor || source is 0 or uint.MaxValue || pawn is 0 or uint.MaxValue) return;
        if (_tick != tick) { _pawns.Clear(); _tick = tick; }
        _pawns.Add(pawn);
    }

    internal bool Consume(int tick, uint pawn, string weapon, bool hasPlayerAttacker) =>
        !hasPlayerAttacker && weapon == "planted_c4" && _tick == tick && _pawns.Remove(pawn);

    internal void Clear() => _pawns.Clear();
}
