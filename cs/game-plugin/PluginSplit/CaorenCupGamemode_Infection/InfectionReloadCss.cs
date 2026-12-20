using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using CounterStrikeSharp.API.Modules.Utils;
using static CaorenCup.Gamemodes.Infection.InfectionReloadWindow;

namespace CaorenCup.Gamemodes.Infection;

// Call native methods here only inside the host's R85 world guard. The observer
// is plugin-lifetime; neither a map transition nor a mode stop re-registers it.
internal sealed class InfectionReloadCss(Func<uint, bool> transferOwns, Action<string>? smoke = null)
{
    private const PlayerButtons Attacks = PlayerButtons.Attack | PlayerButtons.Attack2;
    private const PlayerButtons Interrupts = Attacks | PlayerButtons.Cancel | PlayerButtons.Weapon1 | PlayerButtons.Weapon2;
    private readonly record struct Key(uint Actor, uint Pawn, uint Gun, nint Services);
    private readonly record struct Target(Key Key, CCSPlayerController Actor, CCSPlayerPawn Pawn,
        CCSWeaponBase Gun, CCSPlayer_WeaponServices Ws, bool Shell, bool Auto);
    private readonly record struct Frame(bool Reloading, int Clip, WeaponGameplayAnimState Anim, float Stamp, float Rate, int FireCmd, int Reserve, Gates Gates);
    private readonly record struct Before(Key Key, Frame Frame, bool Attack);
    private sealed class Cycle(Key key, InfectionRoundId round, float factor, bool shell, int clip, int loss)
    {
        internal readonly Key Key = key;
        internal readonly InfectionRoundId Round = round;
        internal readonly float Factor = factor;
        internal readonly int Clip = clip;
        internal readonly int Loss = loss;
        internal bool Shell = shell;
        internal bool OwnRate;
        internal bool Completed;
        internal Lease? Lease;
        internal float Rate => 1f / Factor;
    }

    private readonly InfectionReloadFence _fence = new();
    private readonly Dictionary<uint, Before> _before = [];
    private readonly Dictionary<uint, Cycle> _active = [];
    private readonly HashSet<uint> _exited = [];
    private readonly Dictionary<Key, int> _shotThisFrame = []; // smoke only
    private static CCSPlayerController? Controller(uint actor) => new CHandle<CCSPlayerController>(actor).Value;
#if INFECTION_RELOAD_SMOKE
    internal static Action<string>? IsolatedTrace() => Console.WriteLine;
#else
    internal static Action<string>? IsolatedTrace() => null;
#endif
    private bool _drain;
    internal bool Quiescent => _active.Count == 0;
    private bool HasSmoke => smoke is not null;

    // Bind once from Load. CSS owns these listeners; no native reads at registration.
    // A closed R85 gate only invalidates managed data. A valid but frozen/paused
    // round drains once; an unpaired frame never acquires a lease.
    internal void Attach(BasePlugin plugin, Func<bool> inWorld, Func<CCSGameRules?> tryRules,
        Func<InfectionRuntime?> getRuntime, Action<Action> guard)
    {
        smoke?.Invoke($"[草台杯] INFRELOAD_BUILD mvid={typeof(InfectionReloadCss).Assembly.ManifestModule.ModuleVersionId:D}");
        Action beforeThink = () => ObserveFrame(getRuntime(), inWorld, tryRules, post: false);
        Action afterThink = () => ObserveFrame(getRuntime(), inWorld, tryRules, post: true);
        plugin.RegisterListener<Listeners.OnServerPreEntityThink>(() => guard(beforeThink));
        plugin.RegisterListener<Listeners.OnServerPostEntityThink>(() => guard(afterThink));
        plugin.RegisterListener<Listeners.OnPlayerButtonsChanged>((p, down, up) => guard(() =>
        {
            if ((!Quiescent || HasSmoke) && inWorld()) ButtonsChanged(p, down, up);
        }));
        plugin.RegisterEventHandler<EventItemEquip>((e, _) =>
        {
            guard(() => { if (!Quiescent && inWorld()) Equipped(e.Userid); });
            return HookResult.Continue;
        });
        if (HasSmoke) plugin.RegisterEventHandler<EventWeaponFire>((e, _) =>
        {
            guard(() => { if (inWorld() && getRuntime() is { Active: true } runtime) Fired(e, runtime); });
            return HookResult.Continue;
        }, HookMode.Post);
    }

    internal void ObserveFrame(InfectionRuntime? runtime, Func<bool> inWorld, Func<CCSGameRules?> tryRules, bool post)
    {
        // The world check resolves cs_gamerules. A stopped mode only needs it
        // while a previous reload still owns native fields that must be restored.
        if ((Quiescent && runtime is not { Active: true }) || !inWorld())
        {
            Suspend();
            return;
        }
        if (runtime is not { Active: true } || runtime.Round is not { } round ||
            tryRules() is not { WarmupPeriod: false, FreezePeriod: false, GamePaused: false,
                MatchWaitingForResume: false, TechnicalTimeOut: false, CTTimeOutActive: false,
                TerroristTimeOutActive: false } || !round.IsOpenAt(Server.EngineTime))
        {
            DrainWorld("round_unavailable_or_paused");
            return;
        }
        if (post) PostWorldThink(runtime, round);
        else PreWorldThink(runtime, round);
    }

    // These three notification methods do not resolve an entity or read a clock.
    internal void Suspend() { _drain = true; _fence.Clear(); _before.Clear(); _shotThisFrame.Clear(); }
    internal void PlayerExited(uint actor) { _before.Remove(actor); if (_active.ContainsKey(actor)) _exited.Add(actor); }
    internal void ForgetMap()
    {
        var lost = _active.Count;
        Suspend();
        _active.Clear();
        _exited.Clear();
        _drain = false;
        if (lost != 0) smoke?.Invoke($"[草台杯] INFRELOAD_MAP_RESET discarded_cycles={lost}");
    }

    // Call in a confirmed safe old/current world only, including settle-on-resume.
    private void DrainWorld(string reason)
    {
        Suspend();
        foreach (var (actor, cycle) in _active.ToArray()) Retire(actor, cycle, reason);
        _exited.Clear();
        _drain = false;
    }

    // Called by the existing, guarded equipment adapter before a native park/return.
    // No inventory mutation here; the transfer only asks us to retire its old lease.
    internal void BeforeTransfer(uint actor, uint raw)
    {
        if (_before.TryGetValue(actor, out var b) && b.Key.Gun == raw) _before.Remove(actor);
        if (_active.TryGetValue(actor, out var cycle) && cycle.Key.Gun == raw)
            Retire(actor, cycle, "equipment_transfer", departing: true);
    }

    private void Equipped(CCSPlayerController? player)
    {
        uint actor = Raw(player);
        if (!_active.TryGetValue(actor, out var cycle) || Resolve(player)?.Key == cycle.Key) return;
        _before.Remove(actor);
        Retire(actor, cycle, "item_equip");
    }

    private void PreWorldThink(InfectionRuntime runtime, InfectionRoundState round)
    {
        if (_drain) DrainWorld("suspended");
        int tick = Server.TickCount;
        float time = Server.CurrentTime, interval = Server.TickInterval;
        _before.Clear();
        _shotThisFrame.Clear();
        _fence.Open(tick, round.Identity);
        foreach (var (actor, cycle) in _active.ToArray())
        {
            var t = Resolve(Controller(actor));
            if (t is not { } target || !Eligible(runtime, target) || cycle.Key != target.Key ||
                _exited.Contains(actor) || !ReferenceEquals(cycle.Round, round.Identity))
            {
                Retire(actor, cycle, "target_or_round_changed_pre", departing: _exited.Contains(actor));
                continue;
            }
            var frame = Read(target);
            if (!frame.Reloading)
            {
                Finish(actor, cycle, target, frame, tick, time);
                continue;
            }
            if (cycle.Completed) { Retire(actor, cycle, "uncaptured_new_reload"); continue; }
            if (cycle.Lease is not { } lease) continue;
            if ((cycle.OwnRate && frame.Rate != cycle.Rate) || frame.Gates != lease.Owned)
            {
                Retire(actor, cycle, "field_changed_pre");
                continue;
            }
            double left = frame.Gates.FirstUnlock(tick, time, interval);
            if (!cycle.Shell && left <= 2 && frame.Clip <= cycle.Clip)
            {
                Retire(actor, cycle, "no_native_fill_before_unlock");
                continue;
            }
            if (cycle.OwnRate && (left <= 2 || InterruptPressed(target.Actor.Buttons, cycle.Shell)))
                ClearRate(cycle, target.Gun, "pre_boundary_or_interrupt");
        }
        _exited.Clear();
        // At factor 1 there is no production snapshot to keep unless a cycle is
        // settling. Smoke still measures the read-only native control.
        if (round.GuardReloadDurationFactor == 1f && !HasSmoke && Quiescent) return;
        foreach (var p in Utilities.GetPlayers())
            if (Resolve(p) is { } t && Eligible(runtime, t))
                _before[t.Key.Actor] = new(t.Key, Read(t), (p.Buttons & PlayerButtons.Attack) != 0);
    }

    private void PostWorldThink(InfectionRuntime runtime, InfectionRoundState round)
    {
        int tick = Server.TickCount;
        if (!_fence.Consume(tick, round.Identity)) { DrainWorld("unpaired_world_frame"); return; }
        float time = Server.CurrentTime, interval = Server.TickInterval;
        foreach (var (actor, b) in _before.ToArray())
        {
            _active.TryGetValue(actor, out var cycle);
            var t = Resolve(Controller(actor));
            if (t is not { } target || target.Key != b.Key || !Eligible(runtime, target) || _exited.Contains(actor))
            {
                if (cycle is not null) Retire(actor, cycle, "target_changed_post", departing: _exited.Contains(actor));
                continue;
            }
            var f = Read(target);
            bool fired = f.FireCmd != b.Frame.FireCmd || HasSmoke && _shotThisFrame.TryGetValue(target.Key, out int shotTick) && shotTick == tick;
            if (fired) Trace(target.Key, "SHOT_POST", $"primary_left={f.Gates.Primary.Left(tick):R} pawn_left={f.Gates.PawnLeft(time, interval):R} rate={f.Rate:R}");
            if (HasSmoke && (b.Frame.Reloading || f.Reloading)) Trace(target.Key, "FRAME",
                $"weapon={target.Gun.DesignerName} clip={f.Clip} reserve={f.Reserve} reload={Bit(f.Reloading)} pre_attack={Bit(b.Attack)} attack={Bit((target.Actor.Buttons & PlayerButtons.Attack) != 0)} pre_rate={b.Frame.Rate:R} rate={f.Rate:R}");
            if (!b.Frame.Reloading && f.Reloading)
            {
                if (cycle is not null) Retire(actor, cycle, "new_native_reload");
                cycle = new(target.Key, round.Identity, round.GuardReloadDurationFactor, target.Shell, b.Frame.Clip, round.InitialGuards - round.LivingGuards);
                _active[actor] = cycle;
                StageLease(cycle, target, b.Frame, Read(target), tick, time, interval, start: true);
                // A control without diagnostics need not keep an empty lease.
                if (!HasSmoke && cycle.Lease is null && !cycle.Shell) _active.Remove(actor);
                continue;
            }
            if (cycle is null || cycle.Completed) continue;
            int delta = f.Clip - b.Frame.Clip;
            if (delta > 0 && HasSmoke && b.Frame.Reloading)
                Trace(target.Key, "FILL", $"clip_before={b.Frame.Clip} clip={f.Clip} reserve_before={b.Frame.Reserve} reserve={f.Reserve} delta={delta} max={target.Gun.VData?.MaxClip1 ?? 0} kind={(delta == 1 ? "one" : "bulk")} same_tick_fire={Bit(fired)}");
            if (delta > 1) cycle.Shell = false; // VData is a hint, not proof of a per-shell path.
            if (!f.Reloading)
            {
                if (!cycle.Completed && (f.FireCmd != b.Frame.FireCmd || delta < 0))
                    Retire(actor, cycle, "native_interrupt");
                else Finish(actor, cycle, target, f, tick, time);
                if (HasSmoke) Trace(target.Key, "END", $"clip={f.Clip} max={target.Gun.VData?.MaxClip1 ?? 0} rate={target.Gun.WeaponActionPlaybackRate:R}");
                continue;
            }
            bool reloadAnim = f.Anim is WeaponGameplayAnimState.WPN_ANIMSTATE_RELOAD or WeaponGameplayAnimState.WPN_ANIMSTATE_RELOAD_OUTRO;
            if (InfectionReloadWindow.Stage(b.Frame.Reloading, f.Reloading, cycle.Shell, reloadAnim, delta, b.Frame.Stamp, f.Stamp))
                StageLease(cycle, target, b.Frame, f, tick, time, interval, start: false);
            if (cycle.Lease is { } lease && ((cycle.OwnRate && target.Gun.WeaponActionPlaybackRate != cycle.Rate) ||
                    ReadGates(target.Gun, target.Ws) != lease.Owned))
                Retire(actor, cycle, "native_or_external_stage_change");
        }
        // Invalidation can occur from within native think after Pre captured the actor.
        foreach (uint actor in _exited)
            if (_active.TryGetValue(actor, out var old)) Retire(actor, old, "player_exit", departing: true);
        _exited.Clear();
        _before.Clear();
    }

    // Public entity-prethink signal; do not consume or enqueue inputs. A sampled
    // press is only authority to RELEASE a rate, never to start a reload.
    private void ButtonsChanged(CCSPlayerController player, PlayerButtons pressed, PlayerButtons released)
    {
        if ((pressed & Interrupts) != 0 && _active.GetValueOrDefault(Raw(player)) is { OwnRate: true } c &&
            Resolve(player) is { } t && t.Key == c.Key && InterruptPressed(pressed, c.Shell))
            ClearRate(c, t.Gun, "entity_input_interrupt");
        if (HasSmoke && ((pressed | released) & PlayerButtons.Attack) != 0 && Resolve(player) is { } input)
            Trace(input.Key, "INPUT", $"press={Bit((pressed & PlayerButtons.Attack) != 0)} release={Bit((released & PlayerButtons.Attack) != 0)} rate={input.Gun.WeaponActionPlaybackRate:R}");
    }

    // Smoke only: actual weapon_fire, not a generated event or an arm trigger.
    private void Fired(EventWeaponFire e, InfectionRuntime runtime)
    {
        if (!HasSmoke || Resolve(e.Userid) is not { } t || !Eligible(runtime, t) ||
            (e.Weapon != t.Gun.DesignerName && "weapon_" + e.Weapon != t.Gun.DesignerName)) return;
        var f = Read(t);
        var b = _before.GetValueOrDefault(t.Key.Actor);
        bool paired = b.Key == t.Key;
        _shotThisFrame[t.Key] = Server.TickCount;
        var gate = paired ? b.Frame.Gates.PrimaryUnlock(Server.TickCount, Server.CurrentTime, Server.TickInterval) : double.NaN;
        Trace(t.Key, "FIRE", $"weapon={t.Gun.DesignerName} event=weapon_fire cmd={t.Pawn.LastWeaponFireUsercmd} clip={f.Clip} reload={Bit(f.Reloading)} attack={Bit((t.Actor.Buttons & PlayerButtons.Attack) != 0)} pre_rate={(paired ? b.Frame.Rate : float.NaN):R} rate={f.Rate:R} pre_unlock_left={gate:R}");
    }

    private void StageLease(Cycle c, Target t, Frame b, Frame f, int tick, float time, float interval, bool start)
    {
        Lease? lease = f.Rate == (c.OwnRate ? c.Rate : 1f) && !InterruptPressed(t.Actor.Buttons, c.Shell) && f.FireCmd == b.FireCmd &&
            (start ? f.Clip == b.Clip : f.Clip >= b.Clip)
            ? TryLease(b.Gates, f.Gates, tick, time, interval, c.Factor, c.Lease) : null;
        if (lease is { } p)
        {
            c.Lease = p;
            WriteGates(t.Gun, t.Ws, f.Gates, p.Owned);
            c.OwnRate = true;
            WriteRate(t.Gun, c.Rate);
        }
        if (HasSmoke) Trace(t.Key, "EDGE", $"start={Bit(start)} weapon={t.Gun.DesignerName} factor={c.Factor:R} loss={c.Loss} shell_hint={Bit(t.Shell)} auto={Bit(t.Auto)} initial={b.Clip} reserve={b.Reserve} max={t.Gun.VData?.MaxClip1 ?? 0} interval={interval:R} now={time:R} old_reload={Bit(b.Reloading)} new_reload={Bit(f.Reloading)} applied={Bit(lease.HasValue)} before={Text(b.Gates)} native={Text(f.Gates)} gates={Text(ReadGates(t.Gun, t.Ws))} rate={t.Gun.WeaponActionPlaybackRate:R}");
    }

    private void Finish(uint actor, Cycle c, Target t, Frame f, int tick, float time)
    {
        ClearRate(c, t.Gun, "native_complete");
        c.Completed = true;
        // Do not open a still-future lock just because the native animation ended.
        if (c.Lease?.HasLiveOwnership(f.Gates, tick, time) != true) _active.Remove(actor);
    }

    private void Retire(uint actor, Cycle c, string why, bool departing = false)
    {
        if (c.Lease is { } lease)
        {
            var g = new CHandle<CCSWeaponBase>(c.Key.Gun).Value;
            if (Raw(g) != c.Key.Gun) g = null;
            var pawn = new CHandle<CCSPlayerPawn>(c.Key.Pawn).Value;
            var ws = Raw(pawn) == c.Key.Pawn && pawn!.WeaponServices is { } services && services.Handle == c.Key.Services
                ? services.As<CCSPlayer_WeaponServices>() : null;
            uint owner = Raw(g?.OwnerEntity.Value);
            bool compatible = g is not null && (owner == c.Key.Pawn || owner == 0);
            bool sameActive = !departing && owner == c.Key.Pawn && pawn?.Health > 0 && ws?.ActiveWeapon.Raw == c.Key.Gun;
            // Rate is our instance-only transient. Remove it even if the same entity was picked up;
            // never write gun attack gates through a new owner or resolve across a map boundary.
            if (g is not null) ClearRate(c, g, why);
            var gun = compatible ? g : null;
            var current = ReadGates(gun, ws);
            var next = lease.Undo(current, Server.TickCount, Server.CurrentTime, sameActive, !c.Completed && gun?.InReload == true);
            WriteGates(gun, ws, current, next);
            if (HasSmoke) Trace(c.Key, "RELEASE", $"why={why} same_active={Bit(sameActive)} can_write_gun={Bit(compatible)} old={Text(current)} after={Text(next)}");
        }
        _active.Remove(actor);
    }

    private void ClearRate(Cycle c, CCSWeaponBase g, string why)
    {
        if (!c.OwnRate) return;
        if (g.WeaponActionPlaybackRate == c.Rate) WriteRate(g, 1f);
        c.OwnRate = false;
        if (HasSmoke) Trace(c.Key, "RATE_RELEASE", $"why={why} rate={g.WeaponActionPlaybackRate:R}");
    }

    private bool Eligible(InfectionRuntime runtime, Target t) => !transferOwns(t.Key.Gun) &&
        runtime.IsLivePawn(t.Key.Actor, t.Key.Pawn, out var player) && player.Side == InfectionSide.Guard;
    private static bool InterruptPressed(PlayerButtons bits, bool shell) =>
        (bits & (shell ? Interrupts : Interrupts & ~PlayerButtons.Attack)) != 0;
    private static Target? Resolve(CCSPlayerController? p)
    {
        if (p is not { IsValid: true, IsBot: false, IsHLTV: false, Team: CsTeam.CounterTerrorist, PawnIsAlive: true, Connected: PlayerConnectedState.Connected } ||
            p.PlayerPawn.Value is not { IsValid: true, Health: > 0, TeamNum: (byte)CsTeam.CounterTerrorist } pawn || pawn.WeaponServices is not { } s ||
            s.ActiveWeapon.Value is not { IsValid: true } weapon || weapon.OwnerEntity.Raw != Raw(pawn) ||
            !s.MyWeapons.Any(h => h.Raw == Raw(weapon))) return null;
        var g = weapon.As<CCSWeaponBase>();
        // No DesignerName whitelist. C4, utility, knife and inventory-only weapons are not firearms.
        if (g.VData is not { MaxClip1: > 0, GearSlot: gear_slot_t.GEAR_SLOT_RIFLE or gear_slot_t.GEAR_SLOT_PISTOL } v) return null;
        return new(new(Raw(p), Raw(pawn), Raw(g), s.Handle), p, pawn, g, s.As<CCSPlayer_WeaponServices>(), v.ReloadsSingleShells, v.IsFullAuto);
    }

    private static uint Raw(CEntityInstance? e) => e is { IsValid: true } ? e.EntityHandle.Raw : 0;
    private static int Bit(bool b) => b ? 1 : 0;
    private Frame Read(Target t) => new(t.Gun.InReload, t.Gun.Clip1, t.Gun.WeaponGameplayAnimState,
        t.Gun.WeaponGameplayAnimStateTimestamp, t.Gun.WeaponActionPlaybackRate, t.Pawn.LastWeaponFireUsercmd, HasSmoke && t.Gun.ReserveAmmo.Length > 0 ? t.Gun.ReserveAmmo[0] : -1, ReadGates(t.Gun, t.Ws));
    private static Gates ReadGates(CCSWeaponBase? g, CCSPlayer_WeaponServices? ws) => new(
        g is null ? default : new(g.NextPrimaryAttackTick, g.NextPrimaryAttackTickRatio),
        g is null ? default : new(g.NextSecondaryAttackTick, g.NextSecondaryAttackTickRatio), ws?.NextAttack ?? 0f);
    private static void WriteRate(CCSWeaponBase g, float rate)
    {
        g.WeaponActionPlaybackRate = rate;
        Utilities.SetStateChanged(g, "CCSWeaponBase", "m_flWeaponActionPlaybackRate");
    }
    private static void WriteGates(CCSWeaponBase? g, CCSPlayer_WeaponServices? ws, Gates a, Gates b)
    {
        if (g is not null && a.Primary != b.Primary)
        {
            g.NextPrimaryAttackTick = b.Primary.Tick;
            g.NextPrimaryAttackTickRatio = b.Primary.Fraction;
            Utilities.SetStateChanged(g, "CBasePlayerWeapon", "m_nNextPrimaryAttackTick");
            Utilities.SetStateChanged(g, "CBasePlayerWeapon", "m_flNextPrimaryAttackTickRatio");
        }
        if (g is not null && a.Secondary != b.Secondary)
        {
            g.NextSecondaryAttackTick = b.Secondary.Tick;
            g.NextSecondaryAttackTickRatio = b.Secondary.Fraction;
            Utilities.SetStateChanged(g, "CBasePlayerWeapon", "m_nNextSecondaryAttackTick");
            Utilities.SetStateChanged(g, "CBasePlayerWeapon", "m_flNextSecondaryAttackTickRatio");
        }
        if (ws is not null && a.Pawn != b.Pawn) ws.NextAttack = b.Pawn;
    }

    private static string Text(Gates g) => FormattableString.Invariant($"{g.Primary.Tick}:{g.Primary.Fraction:R},{g.Secondary.Tick}:{g.Secondary.Fraction:R},{g.Pawn:R}");
    private void Trace(Key k, string label, FormattableString detail) => smoke?.Invoke(
        FormattableString.Invariant($"[草台杯] INFRELOAD_V1 {label} tick={Server.TickCount} actor={k.Actor:x8} pawn={k.Pawn:x8} raw={k.Gun:x8} ") + detail.ToString(System.Globalization.CultureInfo.InvariantCulture));
}
