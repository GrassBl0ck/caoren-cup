using System.Numerics;
using CaorenCup.Contracts;

namespace CaorenCup.Effects;

internal readonly record struct Participant(VisualPlayer Id, int Team, bool Alive)
{
    internal bool Matches(VisualPlayer subject) =>
        Team is 2 or 3 && Id.Slot == subject.Slot && Id.Controller == subject.Controller &&
        (subject.Pawn == 0 ? !Alive : Alive && Id.Pawn == subject.Pawn);
}

internal interface IEffectsWorld
{
    uint Create(VisualEffect effect, string asset);
    bool Update(uint handle, VisualEffect effect);
    void Remove(uint handle);
}

// CheckTransmit may remove permissions, never force entities into a client's visibility set.
internal readonly record struct Permission(VisualPlayer? Owner, int Team, bool Public, bool CheckSight = false)
{
    // Only a visible actor's control or invulnerability can affect another player's next decision.
    internal static bool NeedsSight(VisualEffect e) =>
        e is { Channel: VisualChannel.World, Audience: VisualAudience.Scene, Player: { Pawn: > 0 } who }
        && e.Entity == who.Pawn && e.Position is null && !e.PublicWorld &&
        (e.Mode, e.Key, e.State) is ("random", "black_hole", "vortex")
            or ("random", "primary", "ram" or "jet" or "drain" or "surge" or "shield")
            or ("random", "death_insurance", "shield") or ("random", "root_bomb", "root")
            or ("chaos", "H05" or "H14" or "E07", "shield");

    internal bool Allows(Participant viewer, bool sightConfirmed = false)
    {
        if (viewer.Team is not (2 or 3)) return false;
        if (Owner is { Pawn: 0 } waiting) return viewer.Matches(waiting);
        return viewer.Alive && (Public || Team == viewer.Team || Owner == viewer.Id || CheckSight && sightConfirmed);
    }
}

internal sealed class EffectsDispatcher(
    Func<float> clock, Func<int, Participant?> lookup, IEffectsWorld world,
    Action<int> notify) : ICaorenCupVisualEffects, IWarmupParticipant
{
    public WarmupPlan Preparation { get; } = new([Rehearse], typeof(EffectsDispatcher), typeof(ParticleWorld), typeof(CaorenCupEffectsPlugin));

    internal static void Rehearse()
    {
        var actor = new VisualPlayer(1, 11, 21);
        // Do not call BeginRound: its serial is shared by all dispatchers.
        var preview = new EffectsDispatcher(() => 1, _ => new Participant(actor, 2, true),
            new PreviewWorld(), _ => { }) { _mode = "random", _round = 1 };
        var effect = new VisualEffect("random", 1, "primary", "shield", "preview",
            VisualPhase.Start, VisualAudience.Self, 5, actor);
        preview.Emit(effect);
        preview.Tick();
        preview.Snapshot(actor);
        preview.Emit(effect with { Phase = VisualPhase.End });
    }

    private sealed class PreviewWorld : IEffectsWorld
    {
        public uint Create(VisualEffect effect, string asset) => 0;
        public bool Update(uint handle, VisualEffect effect) => false;
        public void Remove(uint handle) { }
    }

    internal const int Budget = 64;
    internal const float MergeWindow = 0.1f;
    private static long _nextRound = DateTime.UtcNow.Ticks;
    private string? _mode;
    private long _round;
    private readonly record struct Id(string Key, string Instance, VisualPlayer? Player, VisualChannel Channel);
    private sealed record Active(VisualEffect Effect, int Team, uint Handle, string? Asset,
        int FailedStarts = 0, float RetryAt = 0);
    private readonly record struct Pulse(string Key, string State, VisualPlayer? Player,
        VisualChannel Channel, uint Entity, VisualPoint? Location);
    private readonly Dictionary<Id, Active> _active = [];
    private readonly Dictionary<uint, Active> _world = [];
    // A loop can outlive a temporary shortage of entities. Its original identity and
    // expiry stay in _active so End, death and a new round can still cancel it.
    private readonly HashSet<Id> _waiting = [];
    private readonly Dictionary<Pulse, float> _recent = [];
    private readonly HashSet<Id> _ended = [];
    private readonly Dictionary<int, Participant?> _tickPlayers = [];
    private readonly HashSet<int> _deathPending = [];
    private ulong _changed;

    internal int WorldCount => _world.Count;
    internal int Peak { get; private set; }
    internal int Merged { get; private set; }
    internal int Dropped { get; private set; }
    internal int Evicted { get; private set; }
    internal int Failures { get; private set; }

    public long BeginRound(string mode)
    {
        if (mode is not ("random" or "chaos")) return 0;
        Reset();
        _mode = mode;
        return _round = Interlocked.Increment(ref _nextRound);
    }

    public long CurrentRound(string mode) => mode == _mode ? _round : 0;

    public void EndRound(string mode, long round)
    {
        if (round != 0 && CurrentRound(mode) == round) Reset();
    }

    internal void Reset()
    {
        _round = 0;
        _mode = null;
        foreach (var item in _active.Values) Release(item);
        _active.Clear();
        _waiting.Clear();
        _ended.Clear();
        _recent.Clear();
        _deathPending.Clear();
        _tickPlayers.Clear();
        Flush();
    }

    private void Invalidate(VisualEffect effect)
    {
        if (effect.Channel != VisualChannel.Hud) return;
        if (effect.Audience == VisualAudience.Team) _changed = ulong.MaxValue;
        else if (effect.Player is { } player) _changed |= 1UL << player.Slot;
    }

    private void Flush()
    {
        var mask = _changed;
        _changed = 0;
        while (mask != 0)
        {
            int slot = BitOperations.TrailingZeroCount(mask);
            mask &= mask - 1;
            notify(slot);
        }
    }

    private void Release(Active item)
    {
        if (item.Handle != 0)
        {
            _world.Remove(item.Handle);
            try { world.Remove(item.Handle); }
            catch (Exception) { Failures++; }
        }
        Invalidate(item.Effect);
    }

    private void Finish(Id id, Active item)
    {
        _active.Remove(id);
        _waiting.Remove(id);
        if (item.Effect.Phase != VisualPhase.Pulse) _ended.Add(id);
        Release(item);
    }

    // Game modes can publish "wait" from a pre-death hook before PawnIsAlive flips.
    // Keep the request for one tick, but never expose it while the controller is alive.
    internal void Died(int slot)
    {
        foreach (var (id, item) in _active)
            if (id.Player is { } player && player.Slot == slot && player.Pawn != 0) Finish(id, item);
        Flush();
    }

    internal void ViewerChanged(int slot)
    {
        if (_active.Values.Any(item => item.Effect is { Channel: VisualChannel.Hud, Audience: VisualAudience.Team }))
            notify(slot);
    }

    internal void Disconnect(int slot)
    {
        foreach (var (id, item) in _active)
            if (id.Player?.Slot == slot) Finish(id, item);
        Flush();
    }

    private Participant? Read(int slot, bool cache = false)
    {
        if (slot is < 0 or >= 64) return null;
        if (cache && _tickPlayers.TryGetValue(slot, out var cached)) return cached;
        Participant? player;
        try { player = lookup(slot); }
        catch (Exception) { player = null; Failures++; }
        if (cache) _tickPlayers[slot] = player;
        return player;
    }

    private bool Valid(Active item, float now, bool cache = false)
    {
        if (item.Effect.ExpiresAt <= now) return false;
        return item.Effect.Player is not { } owner ||
            Read(owner.Slot, cache) is { } player && player.Team == item.Team && player.Matches(owner);
    }

    private static Permission Audience(Active item) => new(item.Effect.Player,
        item.Effect.Audience == VisualAudience.Team ? item.Team : 0, item.Effect.PublicWorld,
        Permission.NeedsSight(item.Effect));

    public IReadOnlyList<VisualEffect> Snapshot(VisualPlayer viewer)
    {
        if (_active.Count == 0 || Read(viewer.Slot) is not { } player || player.Id != viewer) return [];
        var now = clock();
        List<VisualEffect>? result = null;
        foreach (var item in _active.Values)
        {
            if (item.Effect.Channel != VisualChannel.Hud || !Audience(item).Allows(player)) continue;
            if (item.Effect.Audience == VisualAudience.Team ? !Valid(item, now)
                : item.Team != player.Team || item.Effect.ExpiresAt <= now) continue;
            (result ??= []).Add(item.Effect);
        }
        return result ?? [];
    }

    // Called once per transmit batch, not once per particle per viewer.
    internal void CollectPermissions(Dictionary<uint, Permission> allowed)
    {
        allowed.Clear();
        _tickPlayers.Clear();
        var now = clock();
        foreach (var (handle, item) in _world)
            if (Valid(item, now, true)) allowed[handle] = Audience(item);
    }

    internal void Tick()
    {
        if (_active.Count == 0 && _recent.Count == 0 && _deathPending.Count == 0) return;
        foreach (var slot in _deathPending) _changed |= 1UL << slot;
        _deathPending.Clear();
        var now = clock();
        _tickPlayers.Clear();
        foreach (var (id, item) in _active)
        {
            if (!Valid(item, now, true) || item.Handle != 0 && !Update(item.Handle, item.Effect))
                Finish(id, item);
        }
        if (_waiting.Count > 0 && _world.Count < Budget) ResumeLoops(now);
        foreach (var (pulse, window) in _recent)
            if (window <= now) _recent.Remove(pulse);
        Flush();
    }

    private bool Update(uint handle, VisualEffect effect)
    {
        try { return world.Update(handle, effect); }
        catch (Exception) { Failures++; return false; }
    }

    private static bool Finite(VisualPoint? point) => point is not { } p ||
        float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);

    private bool Accept(VisualEffect e, float now, out int team)
    {
        team = 0;
        if (!float.IsFinite(e.ExpiresAt) || e.ExpiresAt <= now || !float.IsFinite(e.Value) ||
            !Finite(e.Position) || !Finite(e.Direction) || !Enum.IsDefined(e.Audience) ||
            !Enum.IsDefined(e.Channel) || !Enum.IsDefined(e.Phase) || string.IsNullOrWhiteSpace(e.State))
            return false;
        if (e.Key == "head_only" && (e.Audience != VisualAudience.Attacker || e.State != "blocked")) return false;
        if (e.Audience == VisualAudience.Attacker &&
            (!e.VisibilityConfirmed || e.Channel != VisualChannel.Hud || e.Key is "W05" or "W06"))
            return false;
        if (e.Key == "shadow_cloak" && e.Audience != VisualAudience.Self) return false;
        if (e.Channel == VisualChannel.Hud && e.Audience == VisualAudience.Scene) return false;
        if (e.Channel == VisualChannel.World && e.Entity == 0 && e.Position is null) return false;
        if (e.Channel == VisualChannel.World && e.Audience != VisualAudience.Scene) return false;
        if (e.PublicWorld && !EffectAssets.PublicObject(e)) return false;
        if (e.Player is not { } owner) return e.PublicWorld;
        if (owner.Controller is 0 or uint.MaxValue || owner.Pawn == uint.MaxValue ||
            owner.Pawn == 0 && (e.Channel != VisualChannel.Hud || e.State != "wait" ||
                e.Audience != VisualAudience.Self || e.Key is not ("death_return" or "H07"))) return false;
        if (Read(owner.Slot) is not { } player || player.Team is not (2 or 3)) return false;
        if (!player.Matches(owner))
        {
            if (owner.Pawn != 0 || player.Id.Controller != owner.Controller || !player.Alive) return false;
            _deathPending.Add(owner.Slot);
        }
        team = player.Team;
        return true;
    }

    private static Pulse Group(VisualEffect e)
    {
        return new(e.Key, e.State, e.Player, e.Channel, e.Entity,
            e.Player is null && e.Entity == 0 ? e.Position : null);
    }

    private bool Defer(Id id, Active item)
    {
        if (_waiting.Count >= Budget || item.Effect.Phase == VisualPhase.Pulse ||
            item.Asset == null || EffectAssets.Lifetime(item.Asset) != null) return false;
        _active[id] = item with { Handle = 0 };
        _waiting.Add(id);
        return true;
    }

    private uint Create(VisualEffect effect, string asset)
    {
        try { return world.Create(effect, asset); }
        catch (Exception) { return 0; }
    }

    private void ResumeLoops(float now)
    {
        // Called after expiry/identity cleanup. Limit new spawns even after a burst ends.
        int attempts = Math.Min(4, Budget - _world.Count);
        foreach (var id in _waiting)
        {
            var item = _active[id];
            if (now < item.RetryAt) continue;
            if (attempts-- == 0) break;
            uint handle = Create(item.Effect, item.Asset!);
            if (handle == 0)
            {
                Failures++;
                if (item.FailedStarts >= 2) Finish(id, item);
                else _active[id] = item with { FailedStarts = item.FailedStarts + 1, RetryAt = now + .1f };
                continue;
            }
            _waiting.Remove(id);
            _world[handle] = _active[id] = item with { Handle = handle, FailedStarts = 0, RetryAt = 0 };
        }
        Peak = Math.Max(Peak, WorldCount);
    }

    private bool Reserve(bool critical)
    {
        if (_world.Count < Budget) return true;
        if (critical)
        {
            foreach (var (id, item) in _active)
            {
                if (item.Handle == 0 || item.Effect.Critical) continue;
                if (Defer(id, item)) Release(item);
                else Finish(id, item);
                Evicted++;
                return true;
            }
        }
        return false;
    }

    public bool Emit(VisualEffect effect)
    {
        if (_round == 0 || effect.Round != _round || effect.Mode != _mode ||
            string.IsNullOrWhiteSpace(effect.Key) || string.IsNullOrWhiteSpace(effect.Instance)) return false;
        var id = new Id(effect.Key, effect.Instance, effect.Player, effect.Channel);
        _active.TryGetValue(id, out var old);
        if (effect.Phase == VisualPhase.End)
        {
            if (old is not null) Finish(id, old);
            else _ended.Add(id);
            Flush();
            return old is not null;
        }
        var now = clock();
        if (_ended.Contains(id) || effect.Phase == VisualPhase.Refresh && old is null) return false;
        if (effect.Phase == VisualPhase.Refresh && effect.ExpiresAt <= now && old != null && old.Effect.ExpiresAt > now)
            return false;
        if (!Accept(effect, now, out int team) || old != null && old.Team != team)
        {
            if (old != null && effect.Phase == VisualPhase.Refresh)
            {
                Finish(id, old);
                Flush();
            }
            return false;
        }
        var group = Group(effect);
        if (effect.Phase == VisualPhase.Pulse && _recent.TryGetValue(group, out var until) && until > now)
        {
            Merged++;
            return true;
        }

        var asset = effect.Channel == VisualChannel.World ? EffectAssets.Resolve(effect) : null;
        if (asset != null && EffectAssets.Lifetime(asset) is { } lifetime)
            effect = effect with { ExpiresAt = Math.Min(effect.ExpiresAt, now + lifetime) };
        uint handle = 0;
        if (old is not null)
        {
            if (effect.Phase == VisualPhase.Refresh && _waiting.Contains(id) && old.Asset == asset)
            {
                // Position updates must not reset the backoff or revive a dropped pulse.
                _active[id] = old with { Effect = effect };
                return true;
            }
            if (old.Handle != 0 && old.Asset == asset && effect.Phase != VisualPhase.Pulse &&
                Update(old.Handle, effect)) handle = old.Handle;
            else Release(old);
            _active.Remove(id);
            _waiting.Remove(id);
        }
        if (effect.Channel == VisualChannel.World && handle == 0)
        {
            if (asset is null) return false;
            if (!Reserve(effect.Critical))
            {
                if (Defer(id, new(effect, team, 0, asset))) return true;
                Dropped++;
                return false;
            }
            handle = Create(effect, asset);
            if (handle == 0)
            {
                Failures++;
                Defer(id, new(effect, team, 0, asset, FailedStarts: 1, RetryAt: now + .1f));
                return false;
            }
        }

        var current = new Active(effect, team, handle, asset);
        _active[id] = current;
        if (handle != 0) _world[handle] = current;
        Peak = Math.Max(Peak, WorldCount);
        if (effect.Phase == VisualPhase.Pulse)
            _recent[group] = now + MergeWindow;
        Invalidate(effect);
        Flush();
        return true;
    }
}
