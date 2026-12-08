namespace CaorenCup.Gamemodes.Infection;

internal enum InfectionEquipmentItem { Glock, Usp, Molotov, Deagle, LoanAk }
internal enum InfectionPurification { Unavailable, Purified, AlreadyGuard }
internal enum InfectionBoxEffect { Rejected, Health, Purified, TeamHealth, LoanAk, Deagle, Unavailable }
internal readonly record struct InfectionInfectedKit(InfectionEquipmentItem? Pistol, int Clip, bool Molotov);
internal readonly record struct InfectionGuardLosses(int Initial, int Living)
{
    internal int Lost => Math.Max(0, Initial - Living);
}

// Both bounds are explicit: next(min, maxExclusive). The bottle and pistol use different draws.
internal static class InfectionEquipmentRules
{
    internal static InfectionInfectedKit InfectedKit(Func<int, int, int> next)
    {
        int draw = next(0, 200);
        bool fire = next(0, 20) == 0;
        InfectionEquipmentItem? pistol = draw < 15 ? InfectionEquipmentItem.Glock
            : draw < 20 ? InfectionEquipmentItem.Usp : null;
        return new(pistol, pistol.HasValue ? next(4, 9) : 0, fire);
    }

    internal static int AddHealth(int health, int gain) => (int)Math.Min(int.MaxValue, (long)health + gain);
}

internal interface IInfectionEquipmentLoan
{
    uint Weapon { get; }
    bool PendingReturn => false;
    // Request settlement; the native adapter may need multiple ticks.
    void Close(bool restorePrimary);
}

internal interface IInfectionEquipmentHost
{
    bool IsCurrent(InfectionSpawn life);
    uint? EquipBase(InfectionSpawn life); // existing stage-1 health/knife/CT spawn equipment
    uint? Give(InfectionSpawn life, InfectionEquipmentItem item, int clip);
    void Destroy(uint weapon);
    bool Owns(InfectionSpawn life, uint weapon);
    int Clip(uint weapon);
    IInfectionEquipmentLoan? LoanAk(InfectionSpawn life);
    void Maintain(InfectionSpawn life, uint? loan, uint? limitedPistol);
    void Leave(InfectionSpawn life, bool mapEnding);
    void Heal(InfectionSpawn life, int amount);
    uint? ActiveWeapon(InfectionSpawn life);
    void RefillClip(InfectionSpawn life, uint weapon);
}

// Main-thread only. Handles include CSS serial numbers; box tickets are object identities, not
// entity indices. This module never rolls on a raw pickup or changes the authoritative round.
internal sealed class InfectionEquipment(IInfectionEquipmentHost host, Func<int, int, int> next,
    Func<InfectionSpawn, InfectionPurification> purifyNearby) : IInfectionLoadout
{
    internal sealed class Box { }
    private sealed class Life(InfectionSpawn spawn)
    {
        internal InfectionSpawn Spawn { get; } = spawn;
        internal uint? Knife, Pistol, Bottle;
        internal IInfectionEquipmentLoan? Loan;
        internal bool Leaving;
    }

    private readonly Dictionary<uint, Life> _lives = [];
    private readonly HashSet<Box> _boxes = [];
    private int _initialGuards;
    private InfectionRoundId? _round;
    internal bool Active => _round is not null;

    internal void Open(InfectionRoundState round)
    {
        if (Active || _lives.Count != 0) throw new InvalidOperationException("装备回合尚未清理。");
        _initialGuards = round.InitialGuards;
        _round = round.Identity;
    }

    public void Equip(InfectionSpawn spawn)
    {
        if (!Active || spawn.Side == InfectionSide.Observer || !host.IsCurrent(spawn)) return;
        if (_lives.TryGetValue(spawn.Player, out var old))
        {
            if (!old.Leaving && old.Spawn == spawn) return;
            Leave(spawn.Player);
        }
        var life = new Life(spawn);
        _lives.Add(spawn.Player, life);
        life.Knife = host.EquipBase(spawn);
        if (spawn.Side == InfectionSide.Infected)
        {
            var kit = InfectionEquipmentRules.InfectedKit(next);
            if (kit.Pistol is { } pistol) life.Pistol = host.Give(spawn, pistol, kit.Clip);
            if (kit.Molotov) life.Bottle = host.Give(spawn, InfectionEquipmentItem.Molotov, 0);
        }
        host.Maintain(spawn, null, life.Pistol);
    }

    private Life? Current(uint player) => Active && _lives.TryGetValue(player, out var life) &&
        !life.Leaving && host.IsCurrent(life.Spawn) ? life : null;

    internal InfectionSpawn? CurrentLife(uint player) => Current(player)?.Spawn;
    internal uint? LoanWeapon(uint player) => Current(player)?.Loan is { PendingReturn: false } loan ? loan.Weapon : null;
    internal bool AllowsInfectedWeapon(uint player, uint weapon) => Current(player) is { } life &&
        life.Spawn.Side == InfectionSide.Infected && (life.Knife == weapon || life.Pistol == weapon || life.Bottle == weapon);

    internal InfectionGuardLosses GuardLosses() => new(_initialGuards, LivingGuards().Length);
    internal InfectionSpawn[] LivingGuards() => _lives.Values.Where(l => l.Spawn.Side == InfectionSide.Guard &&
        Current(l.Spawn.Player) == l).Select(l => l.Spawn).ToArray();

    internal Box? RegisterBox()
    {
        if (!Active) return null;
        var box = new Box();
        _boxes.Add(box);
        return box;
    }
    internal void CancelBox(Box box) => _boxes.Remove(box);

    internal InfectionBoxEffect Consume(Box box, uint player)
    {
        if (_round is not { } round || Current(player) is not { } life || !_boxes.Remove(box)) return InfectionBoxEffect.Rejected;
        var spawn = life.Spawn;
        if (spawn.Side == InfectionSide.Infected)
        {
            int clip = next(2, 4);
            // Exactly one secondary. Never replace a carried weapon that we did not issue.
            if (life.Pistol is uint old) { host.Destroy(old); life.Pistol = null; }
            life.Pistol = host.Give(spawn, InfectionEquipmentItem.Deagle, clip);
            return life.Pistol.HasValue ? InfectionBoxEffect.Deagle : InfectionBoxEffect.Unavailable;
        }
        switch (next(0, 3))
        {
            case 0:
                host.Heal(spawn, 50);
                return InfectionBoxEffect.Health;
            case 1:
                var purified = purifyNearby(spawn);
                if (!ReferenceEquals(_round, round)) return InfectionBoxEffect.Unavailable;
                switch (purified)
                {
                    case InfectionPurification.Purified: return InfectionBoxEffect.Purified;
                    case InfectionPurification.AlreadyGuard:
                        foreach (var guard in LivingGuards()) host.Heal(guard, 15);
                        return InfectionBoxEffect.TeamHealth;
                    default: return InfectionBoxEffect.Unavailable;
                }
            default:
                if (life.Loan is not null) return InfectionBoxEffect.Unavailable;
                life.Loan = host.LoanAk(spawn);
                return life.Loan is not null ? InfectionBoxEffect.LoanAk : InfectionBoxEffect.Unavailable;
        }
    }

    // Called only after the authoritative round accepted this death as an effective kill.
    internal void EffectiveKill(uint killer)
    {
        if (Current(killer) is { Spawn.Side: InfectionSide.Guard } life &&
            host.ActiveWeapon(life.Spawn) is uint weapon && weapon != life.Loan?.Weapon)
            host.RefillClip(life.Spawn, weapon);
    }

    internal bool DropLoan(uint player, uint activeWeapon)
    {
        if (Current(player) is not { } life || life.Loan?.Weapon != activeWeapon) return false;
        CloseLoan(life, true);
        return true;
    }

    internal void Pulse()
    {
        if (!Active) return;
        foreach (var life in _lives.Values.ToArray())
        {
            var spawn = life.Spawn;
            if (life.Leaving || !host.IsCurrent(spawn)) { Leave(spawn.Player); continue; }
            if (life.Loan is { } loan && (!host.Owns(spawn, loan.Weapon) || host.Clip(loan.Weapon) <= 0))
                CloseLoan(life, true);
            if (life.Pistol is uint pistol && !host.Owns(spawn, pistol))
            {
                host.Destroy(pistol);
                life.Pistol = null;
            }
            host.Maintain(spawn, life.Loan is { PendingReturn: false } current ? current.Weapon : null, life.Pistol);
        }
    }

    private static void CloseLoan(Life life, bool restore)
    {
        if (life.Loan is not { } loan) return;
        loan.Close(restore);
        life.Loan = null; // native adapter keeps its own ledger until confirmation
    }

    internal void TeamChanged(uint player, InfectionSide side)
    {
        if (_lives.TryGetValue(player, out var life) && life.Spawn.Side != side) Leave(player);
    }

    internal void Leave(uint player) => Leave(player, false, false);
    private void Leave(uint player, bool returnLoan, bool mapEnding)
    {
        if (!_lives.TryGetValue(player, out var life)) return;
        life.Leaving = true;
        var failures = new List<Exception>();
        void Try(Action action) { try { action(); } catch (Exception ex) { failures.Add(ex); } }
        Try(() => CloseLoan(life, returnLoan && host.IsCurrent(life.Spawn)));
        // Stage 1 owns its base knife/rifle; only this phase's grants are ours to delete.
        if (life.Pistol is uint pistol) Try(() => { host.Destroy(pistol); life.Pistol = null; });
        if (life.Bottle is uint bottle) Try(() => { host.Destroy(bottle); life.Bottle = null; });
        Try(() => host.Leave(life.Spawn, mapEnding));
        if (failures.Count > 0) throw new AggregateException("装备玩家清理未完成。", failures);
        _lives.Remove(player);
    }

    internal void Close(bool mapEnding = false)
    {
        _round = null;
        _boxes.Clear();
        _initialGuards = 0;
        var failures = new List<Exception>();
        foreach (uint id in _lives.Keys.ToArray())
            try { Leave(id, !mapEnding, mapEnding); }
            catch (Exception ex) { failures.Add(ex); }
        if (failures.Count > 0) throw new AggregateException("装备回合清理未完成。", failures);
    }
}

// Exact, round-scoped provenance. A confirmed thrown bottle keeps its original owner even if
// that player dies, respawns, disconnects or changes team. Never substitute a current team.
internal sealed class InfectionEquipmentFire
{
    private sealed record Bottle(uint Pawn);
    private sealed record Source(uint Pawn, bool Projectile);
    private readonly Dictionary<uint, Bottle> _grants = [];
    private readonly Dictionary<uint, Source> _sources = [];

    internal void Grant(uint item, uint pawn) => _grants.Add(item, new(pawn));
    internal bool Projectile(uint item, uint projectile, uint originalThrower) =>
        _grants.TryGetValue(item, out var bottle) && bottle.Pawn == originalThrower &&
        _sources.TryAdd(projectile, new(bottle.Pawn, true)) && _grants.Remove(item);
    internal bool Inferno(uint projectile, uint inferno) =>
        _sources.TryGetValue(projectile, out var source) && source.Projectile &&
        _sources.TryAdd(inferno, source with { Projectile = false });
    internal bool IsSource(uint id) => _sources.ContainsKey(id);
    internal static float Scale(float damage) => float.IsFinite(damage) && damage > 0 ? damage * .5f : damage;
    internal void Forget(uint id) { _sources.Remove(id); _grants.Remove(id); }
    internal uint[] LiveSources() => _sources.Keys.ToArray();
    internal void Clear() { _sources.Clear(); _grants.Clear(); }
}
