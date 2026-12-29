using System.Numerics;
using CaorenCup.Contracts.MatchRuntime;

namespace Caoren.AbilityMode;

// Owned by a single loaded adapter. Both entry points run synchronously on the
// game thread. No work is queued for a later tick or carried across unload.
internal sealed class IstaruWarmup
{
    private static readonly TimeSpan Reserve = TimeSpan.FromMilliseconds(500);
    private string? _attemptedMatch;
    internal bool Pending { get; private set; } = true;

    internal bool CanStart(string matchId) => Pending && _attemptedMatch != matchId;

    internal static TimeSpan? HostedTime(AbilityMatchState state, MatchRuntimeSnapshot match, DateTimeOffset now)
    {
        if (state.Lifecycle != AbilityRuntimeLifecycle.Armed || state.CurrentRoundKey != null
            || match.Stage != MatchStage.Warmup || match.CurrentRoundKey != null || match.CompletedRounds != 0
            || match.MatchId != state.MatchId || match.Revision != state.Revision
            || match.WarmupEndsAtUnixMs is not { } end || end < 0 || end > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
            return null;
        return TimeSpan.FromMilliseconds(end - now.ToUnixTimeMilliseconds());
    }

    internal void Run(string matchId, TimeSpan remaining)
    {
        if (!CanStart(matchId)) return;
        // Don't poll a short or failed warmup every frame. A later match may retry.
        _attemptedMatch = matchId;
        if (remaining <= Reserve) return;
        try
        {
            Rehearse();
            Pending = false;
        }
        catch (Exception error)
        {
            // A cold cast is preferable to delaying the match or retrying on a live frame.
            Console.Error.WriteLine($"[草台杯] 回溯预热未完成：{error.Message}");
        }
    }

    // All state, including clock, history, movement modifiers and rollback
    // delegates, belongs to this call. No engine handles or live seats enter here.
    internal static AbilityRewindPlan Rehearse()
    {
        var round = new AbilityRewindRound("warmup", 1, 1, "warmup:1");
        var captured = DateTimeOffset.UnixEpoch;
        var now = captured.AddSeconds(15);
        string[] ids = ["istaru", "medic", "tank", "balance", "commander",
                        "witch", "assassin", "glass_cannon", "snow_golem", "capitalist"];
        var catalog = AbilityDefinitionCatalog.CreateProduction();
        var roles = new AbilityRoleCoordinator(AbilityRoleRegistry.Create(null), new MovementModifierService(), () => now);
        var seats = ids.Select((id, index) => new AbilitySeatState(new AbilitySyncSeat
        {
            PlayerId = id, SteamId = "warmup:" + id, AbilityId = id,
            RosterTeam = index < 5 ? "A" : "B", InitialSide = index < 5 ? "CT" : "T"
        }, catalog.Get(id))).ToArray();
        roles.BindSeats(seats);
        foreach (var seat in seats) seat.BeginLife(round.RoundKey);
        roles.Witch.ObserveHit(seats[5], seats[1], 1, null, captured);
        seats[1].RoundTemporaryState[MedicRoleHandler.RecentDamageStateKey] = captured.ToString("O");

        var players = new List<AbilityRewindPlayer>(seats.Length);
        var weapons = new List<AbilityRewindWeapon>();
        for (var i = 0; i < seats.Length; i++)
        {
            var seat = seats[i];
            var role = new AbilityRewindRole(5, false, false, seat.LifeSequence, seat.CurrentLifeKey,
                new Dictionary<string, string>(seat.CrossRoundState), new Dictionary<string, string>(seat.RoundTemporaryState),
                new Dictionary<string, TimeSpan>());
            uint weapon = (uint)(i + 1);
            players.Add(new(seat.SeatId, seat.AbilityId, true, new Vector3(64 * i, 0, 0), Vector3.Zero, Vector3.Zero,
                90, 50, false, false, 3000, role, weapon, new(100, 0, 0, 0, 0, 0, true, 0), seat.CurrentSteamId));
            weapons.Add(new(weapon, "weapon_ak47", seat.SeatId, 19, 60, Reserves: [60]));
        }

        var history = new AbilityRewindHistory();
        var bomb = new AbilityRewindWeapon(20, "weapon_c4", null, 0, 0, IsC4: true, LoosePosition: Vector3.One);
        history.Record(new(round, 0, 60, players, weapons, CapturedAt: captured, LooseBomb: bomb,
            SnowKicks: [new(seats[1].CurrentLifeKey!, seats[8].SeatId, TimeSpan.FromSeconds(1))]));
        var saved = history.Find(round, 15_000) ?? throw new InvalidOperationException("缺少预热快照。");

        // Exercise a purchase, a revival, a missing item and an extra item.
        players[0] = players[0] with { Role = players[0].Role with { Purchased = true, PurchaseCount = 1 } };
        players[1] = players[1] with { Alive = false, Health = 0 };
        weapons.RemoveAt(1);
        weapons.Add(new(21, "weapon_hegrenade", ids[2], 1, 0));
        var currentIds = weapons.Select(weapon => weapon.EntityId).ToHashSet();
        if (!currentIds.Contains(bomb.EntityId)) weapons.Add(bomb);
        var inventory = CounterStrikeAbilityRuntimeAdapter.IndexIstaruWeapons(weapons);
        var plan = AbilityRewindPlanner.Build(round, saved, ids[0], players, weapons, false, 80, 16000, now)
            ?? throw new InvalidOperationException("预热快照无效。");

        var before = players.ToDictionary(player => player.SeatId, StringComparer.Ordinal);
        var occupied = CounterStrikeAbilityRuntimeAdapter.ReserveIstaruLandings(plan, before);
        // Force the first desired landing to collide so the fallback search also runs.
        occupied[ids[1]] = players[0].Position;
        var transaction = new IstaruRewindTransaction();
        foreach (var target in plan.Players)
        {
            var desired = target.Desired;
            var previous = before[desired.SeatId];
            var seat = roles.GetPlayer(desired.SeatId)!.Seat;
            occupied.Remove(seat.SeatId);
            var position = AbilityLandingSearch.Find(desired.Position, point =>
                occupied.Values.Any(p => CounterStrikeAbilityRuntimeAdapter.IntersectsIstaruPlayer(p, point)) ? null : point) ?? previous.Position;
            occupied.Add(seat.SeatId, position);
            transaction.Apply("role-ledger",
                () => CounterStrikeAbilityRuntimeAdapter.RestoreIstaruRoleState(roles, seat, desired, position, now, target.Protection),
                () => CounterStrikeAbilityRuntimeAdapter.RestoreIstaruRoleState(roles, seat, previous, previous.Position, now, TimeSpan.Zero));
        }
        if (transaction.Rollback().Count != 0) throw new InvalidOperationException("预热账本回滚失败。");
        foreach (var id in plan.RemoveWeapons)
        {
            var extra = inventory[id];
            transaction.Apply("remove", () => inventory.Remove(id), () => inventory.Add(id, extra));
        }
        foreach (var weapon in plan.Weapons) inventory[weapon.Desired.EntityId] = weapon.Desired;
        VerifyInventory(plan, inventory);
        transaction.Commit();
        roles.SnowGolem.RestoreRewindKicks(plan.SnowKicks, now);
        history.Clear();
        return plan;
    }

    // Exercise the same keyed and read-only value enumerators as weapon restore
    // and readback, without ever resolving an entity handle.
    private static void VerifyInventory(AbilityRewindPlan plan, IReadOnlyDictionary<uint, AbilityRewindWeapon> inventory)
    {
        if (inventory.Count != plan.Weapons.Count || inventory.Values.Count(item => item.IsC4) != 1)
            throw new InvalidOperationException("预热库存或 C4 数量不一致。");
        foreach (var (id, weapon) in inventory)
        {
            if (id != weapon.EntityId || weapon.OwnerSeatId is { } owner
                && !plan.Players.Any(player => player.Desired.SeatId == owner && player.Desired.Alive))
                throw new InvalidOperationException("预热武器归属不一致。");
        }
        foreach (var target in plan.Players)
        {
            if (target.Desired.ActiveWeapon is { } id && (!inventory.TryGetValue(id, out var weapon)
                || weapon.OwnerSeatId != target.Desired.SeatId))
                throw new InvalidOperationException("预热持枪状态不一致。");
        }
    }
}
