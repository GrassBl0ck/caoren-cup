using System.Numerics;
using System.Runtime.InteropServices;
using Caoren;
using Caoren.AbilityMode;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class IstaruRewindTests
{
    private static readonly AbilityRewindRound Round = new("match", 2, 3, "round-7");

    [Fact]
    public void Native_rewind_profiles_pin_all_seven_entries_to_the_supported_platform_image()
    {
        const string windowsHash = "45FDDE774C52DD04A1A65D669BD47D909FB993996C31577A60EEEE07F8601C28";
        const string linuxHash = "03A9BF867F1582024E13F59810229F51BBC1158EA57DE05421ACF61980310A84";
        const string currentHash = "DD8056DE261EA692F7B7B9FFF26A0591EE13DB3CD126FC851321DFD86AD29942";
        var css = new Version(1, 0, 381, 0);
        var linux = Assert.IsType<CounterStrikeIstaruNative.Profile>(
            CounterStrikeIstaruNative.SelectProfile(OSPlatform.Linux, Architecture.X64, css, linuxHash));
        var windows = Assert.IsType<CounterStrikeIstaruNative.Profile>(
            CounterStrikeIstaruNative.SelectProfile(OSPlatform.Windows, Architecture.X64, css, windowsHash));

        Assert.NotEqual(windows.ImageSha256, linux.ImageSha256);
        const string windowsUpdatedHash = "C30C577958C46DACB8558A0187494E40AD1E1131B0B77EA561DE143E12A98026";
        var updated = Assert.IsType<CounterStrikeIstaruNative.Profile>(
            CounterStrikeIstaruNative.SelectProfile(OSPlatform.Windows, Architecture.X64, css, windowsUpdatedHash));
        Assert.Equal(windowsUpdatedHash, updated.ImageSha256);
        Assert.Equal(0xb73ce0, updated.Pawn.Offset);
        Assert.Equal(0xd0a080, updated.Eyes.Offset);
        Assert.Equal(windows.Pickup, updated.Pickup);
        Assert.Equal(windows.Drop, updated.Drop);
        Assert.Equal(windows.Select, updated.Select);
        Assert.NotEqual(windows.Equip.Signature, updated.Equip.Signature);
        Assert.NotEqual(windows.Clock.Signature, updated.Clock.Signature);
        Assert.Null(CounterStrikeIstaruNative.SelectProfile(OSPlatform.Linux, Architecture.X64, css, windowsUpdatedHash));
        Assert.Equal(new[] { 0x164c170, 0x15eff90, 0x15efd20, 0x15ebb90, 0x15df710, 0x1368350, 0x187eaa0 },
            new[] { linux.Pawn.Offset, linux.Pickup.Offset, linux.Equip.Offset, linux.Drop.Offset,
                linux.Select.Offset, linux.Clock.Offset, linux.Eyes.Offset });
        Assert.Null(CounterStrikeIstaruNative.SelectProfile(OSPlatform.Linux, Architecture.Arm64, css, linuxHash));
        Assert.Null(CounterStrikeIstaruNative.SelectProfile(OSPlatform.Linux, Architecture.X64, new(1, 0, 374, 0), linuxHash));
        Assert.Null(CounterStrikeIstaruNative.SelectProfile(OSPlatform.OSX, Architecture.X64, css, linuxHash));
        var current = Assert.IsType<CounterStrikeIstaruNative.Profile>(
            CounterStrikeIstaruNative.SelectProfile(OSPlatform.Linux, Architecture.X64, css, currentHash));
        Assert.Equal(currentHash, current.ImageSha256);
        Assert.Null(CounterStrikeIstaruNative.SelectProfile(OSPlatform.Linux, Architecture.X64, css, windowsHash));
        Assert.Null(CounterStrikeIstaruNative.SelectProfile(OSPlatform.Linux, Architecture.X64, css, new string('0', 64)));
        Assert.Equal(0x187eae0, current.Eyes.Offset);
        Assert.NotEqual(linux.Select.Signature, current.Select.Signature);
        Assert.NotEqual(linux.Clock.Signature, current.Clock.Signature);
        Assert.Equal(linux.Pickup, current.Pickup);
    }

    [Fact]
    public void Managed_rewind_preparation_covers_the_cast_and_stops_on_unload()
    {
        var methods = new HashSet<string>();
        CounterStrikeAbilityRuntimeAdapter.PrepareRewindMethods(CancellationToken.None, handle =>
        {
            var method = System.Reflection.MethodBase.GetMethodFromHandle(handle)!;
            Assert.Equal(typeof(AbilityRewindPlanner).Assembly, method.Module.Assembly);
            methods.Add(method.Name);
        });
        Assert.Contains("ApplyIstaruRewind", methods);
        Assert.Contains(nameof(AbilityRewindPlanner.Build), methods);
        Assert.DoesNotContain("OnTick", methods);

        using var stop = new CancellationTokenSource();
        var count = 0;
        CounterStrikeAbilityRuntimeAdapter.PrepareRewindMethods(stop.Token, _ =>
        {
            count++;
            stop.Cancel();
        });
        Assert.Equal(1, count);
    }

    [Fact]
    public void The_initial_round_cap_ignores_freeze_time_and_later_native_clock_writes()
    {
        var clock = new AbilityRewindClock();
        const float tickInterval = 1f / 64;
        clock.Observe(Round, 10, tickInterval, playing: false, nativeRoundSeconds: 999);
        Assert.Null(clock.InitialRoundSeconds);
        clock.Observe(Round, 11, tickInterval, playing: true, nativeRoundSeconds: 80);
        clock.Observe(Round, 1000, tickInterval, playing: true, nativeRoundSeconds: 104);
        Assert.Equal(80, clock.InitialRoundSeconds);

        var nextRound = Round with { RoundKey = "round-8" };
        clock.Observe(nextRound, 1001, tickInterval, playing: false, nativeRoundSeconds: 999);
        Assert.Null(clock.InitialRoundSeconds);
        clock.Observe(nextRound, 1002, tickInterval, playing: true, nativeRoundSeconds: 150);
        Assert.Equal(150, clock.InitialRoundSeconds);
    }

    [Fact]
    public void Capture_clock_counts_only_contiguous_active_ticks_and_resets_on_native_restart_or_new_epoch()
    {
        var clock = new AbilityRewindClock();
        const float tickInterval = 1f / 64;
        Assert.Equal((0L, true), clock.Observe(Round, 256, tickInterval, playing: false));
        Assert.Equal((0L, false), clock.Observe(Round, 320, tickInterval, playing: true));
        Assert.Equal((1000L, false), clock.Observe(Round, 384, tickInterval, playing: true));
        Assert.Equal((1000L, false), clock.Observe(Round, 385, tickInterval, playing: false));
        Assert.Equal((1000L, false), clock.Observe(Round, 1280, tickInterval, playing: false));
        Assert.Equal((1000L, false), clock.Observe(Round, 1281, tickInterval, playing: true));
        Assert.Equal((2000L, false), clock.Observe(Round, 1345, tickInterval, playing: true));
        Assert.Equal((0L, true), clock.Observe(Round, 1, tickInterval, playing: true));
        Assert.Equal((1000L, false), clock.Observe(Round, 65, tickInterval, playing: true));
        Assert.Equal((0L, true), clock.Observe(Round with { Epoch = 4 }, 90, tickInterval, playing: true));
    }

    [Fact]
    public void Passive_can_use_roster_teammate_or_formal_side_when_caster_is_disconnected()
    {
        Assert.True(AbilityRewindRules.ResolveRosterSide("A", [("B", false)], null));
        Assert.False(AbilityRewindRules.ResolveRosterSide("A", [("B", true)], true));
        Assert.False(AbilityRewindRules.ResolveRosterSide("B", [], true));
        Assert.Null(AbilityRewindRules.ResolveRosterSide("A", [("A", true), ("B", true)], null));
        Assert.Null(AbilityRewindRules.ResolveRosterSide("A", [], null));
    }

    [Fact]
    public void Prestart_uses_the_upcoming_side_before_the_engine_moves_players()
    {
        Assert.False(AbilityRewindRules.ResolveRosterSide("A", [("A", true), ("B", false)], false, switchObservedSides: true));
        Assert.True(AbilityRewindRules.ResolveRosterSide("B", [("A", true)], false, switchObservedSides: true));
        Assert.False(AbilityRewindRules.ResolveRosterSide("A", [], false, switchObservedSides: true));
        Assert.Null(AbilityRewindRules.ResolveRosterSide("A", [("A", true), ("B", true)], false, switchObservedSides: true));
    }

    [Fact]
    public void Clock_reapplies_both_values_after_swap_without_undoing_an_external_change()
    {
        var values = new Dictionary<string, float>
        {
            [IstaruRoundTimeLease.RoundTime] = 1.92f, [IstaruRoundTimeLease.BombTime] = 40,
        };
        var lease = new IstaruRoundTimeLease(name => values[name], (name, value) => values[name] = value);
        Assert.True(lease.TryApply(isCounterTerrorist: true));
        Assert.Equal(80 / 60f, values[IstaruRoundTimeLease.RoundTime]);
        Assert.Equal(48, values[IstaruRoundTimeLease.BombTime]);
        Assert.True(lease.TryApply(isCounterTerrorist: false));
        Assert.Equal(150 / 60f, values[IstaruRoundTimeLease.RoundTime]);
        Assert.Equal(34, values[IstaruRoundTimeLease.BombTime]);
        values[IstaruRoundTimeLease.BombTime] = 55;
        Assert.True(lease.Release());
        Assert.Equal(1.92f, values[IstaruRoundTimeLease.RoundTime]);
        Assert.Equal(55, values[IstaruRoundTimeLease.BombTime]);
        Assert.True(lease.Release());
    }

    [Fact]
    public void Clock_rolls_back_the_first_write_when_the_second_one_fails()
    {
        var values = new Dictionary<string, float>
        {
            [IstaruRoundTimeLease.RoundTime] = 1.92f, [IstaruRoundTimeLease.BombTime] = 40,
        };
        var lease = new IstaruRoundTimeLease(name => values[name], (name, value) =>
        {
            if (name == IstaruRoundTimeLease.BombTime && value == 48) throw new InvalidOperationException();
            values[name] = value;
        });
        Assert.False(lease.TryApply(isCounterTerrorist: true));
        Assert.Equal(1.92f, values[IstaruRoundTimeLease.RoundTime]);
        Assert.Equal(40, values[IstaruRoundTimeLease.BombTime]);
        Assert.True(lease.Release());
    }

    [Fact]
    public void History_requires_fifteen_seconds_of_the_same_round_and_freezes_seat_state()
    {
        var history = new AbilityRewindHistory();
        var mutable = new Dictionary<string, string> { ["charge-ledger"] = "before" };
        var initial = Player("caster", "istaru", true, 1600, charge: 14);
        initial = initial with { Role = initial.Role with { CrossRound = mutable } };
        Assert.True(history.Record(Frame(1000, [initial], [])));
        Assert.False(history.Record(Frame(1100, [initial], [])));
        mutable["charge-ledger"] = "after";
        for (var i = 1250; i <= 16000; i += 250) history.Record(Frame(i, [initial], []));
        Assert.Null(history.Find(Round, 15999));
        var sample = Assert.IsType<AbilityRewindFrame>(history.Find(Round, 16000));
        Assert.Equal(1000, sample.GameplayMilliseconds);
        Assert.Equal("before", sample.Players[0].Role.CrossRound["charge-ledger"]);
        Assert.Null(history.Find(Round with { Epoch = 4 }, 16000));
        Assert.True(history.Record(Frame(9000, [initial], []) with { Round = Round with { RoundKey = "round-8" } }));
        Assert.Null(history.Find(Round, 17000));
        Assert.Null(history.Find(Round with { RoundKey = "round-8" }, 17000));
    }

    [Fact]
    public void Item_ammo_and_current_round_death_keys_are_copied_into_the_restore_plan()
    {
        var player = Player("caster", "istaru", true, 1000, charge: 14);
        var reserves = new[] { 34, 20 };
        var deathKeys = new[] { "round-7:enemy:1" };
        var history = new AbilityRewindHistory();
        var sample = Frame(1000, [player], [new(2, "weapon_flashbang", "caster", 0, 34, Reserves: reserves, GrenadeUnits: 2)])
            with { SettledLives = deathKeys };
        Assert.True(history.Record(sample));
        reserves[0] = 0;
        deathKeys[0] = "changed";
        var past = Assert.IsType<AbilityRewindFrame>(history.Find(Round, 16000));
        var plan = Assert.IsType<AbilityRewindPlan>(AbilityRewindPlanner.Build(Round, past, "caster", [player], [], false, 80, 16000));
        Assert.Equal([34, 20], plan.Weapons.Single().Desired.Reserves);
        Assert.Equal(2, plan.Weapons.Single().Desired.GrenadeUnits);
        Assert.Equal(["round-7:enemy:1"], plan.SettledLives);
    }

    [Fact]
    public void Plan_preserves_caster_purchase_restores_other_seats_and_never_duplicates_equipment_or_planted_C4()
    {
        var oldCaster = Player("caster", "istaru", true, 2400, charge: 8, previousPurchases: 1) with { ActiveWeapon = 20 };
        oldCaster = oldCaster with
        {
            Role = oldCaster.Role with
            {
                CrossRound = new Dictionary<string, string>
                {
                    [SeatEconomyLedger.BalanceStateKey] = "2400",
                    [SeatEconomyLedger.MaximumStateKey] = "12000",
                },
            },
        };
        var oldEnemy = Player("enemy", "tank", true, 3100, charge: 2) with { ActiveWeapon = 10 };
        var oldAlly = Player("ally", "medic", false, 900, charge: 1);
        var old = Frame(1000, [oldCaster, oldEnemy, oldAlly], [
            new(10, "weapon_ak47", "enemy", 9, 40), new(11, "weapon_glock", "enemy", 10, 20),
            new(20, "weapon_c4", "caster", 0, 0, IsC4: true),
        ]);
        var plan = Assert.IsType<AbilityRewindPlan>(AbilityRewindPlanner.Build(Round, old, "caster", [
            Player("caster", "istaru", true, 1000, charge: 14, purchased: true, previousPurchases: 1),
            Player("enemy", "tank", false, 500, charge: 8, purchased: true, used: true),
            Player("ally", "medic", true, 1200, charge: 4),
        ], [new(10, "weapon_ak47", "ally", 25, 90), new(33, "weapon_p250", "caster", 11, 26),
            new(34, "weapon_usp_silencer", null, 12, 24)], plantedC4: true, initialRoundSeconds: 80, maximumMoney: 16000));
        Assert.Equal(80, plan.RoundSecondsLeft);
        Assert.Equal([33u], plan.RemoveWeapons);
        var preserved = plan.Weapons.Single(weapon => weapon.Desired.EntityId == 10);
        Assert.False(preserved.Recreate);
        Assert.Equal("enemy", preserved.Desired.OwnerSeatId);
        Assert.Equal(9, preserved.Desired.Clip);
        Assert.True(plan.Weapons.Single(weapon => weapon.Desired.EntityId == 11).Recreate);
        Assert.DoesNotContain(plan.Weapons, weapon => weapon.Desired.IsC4);
        var caster = plan.Players.Single(player => player.Desired.SeatId == "caster");
        Assert.Equal(900, caster.Desired.Money);
        Assert.Equal("900", caster.Desired.Role.CrossRound[SeatEconomyLedger.BalanceStateKey]);
        Assert.Equal("16000", caster.Desired.Role.CrossRound[SeatEconomyLedger.MaximumStateKey]);
        Assert.Equal("2400", oldCaster.Role.CrossRound[SeatEconomyLedger.BalanceStateKey]);
        Assert.Equal(14, caster.Desired.Role.Charge);
        Assert.True(caster.Desired.Role.Purchased);
        Assert.Equal(2, caster.Desired.Role.PurchaseCount);
        Assert.Null(caster.Desired.ActiveWeapon);
        var enemy = plan.Players.Single(player => player.Desired.SeatId == "enemy");
        Assert.True(enemy.Desired.Alive);
        Assert.Equal(3100, enemy.Desired.Money);
        Assert.Equal(2, enemy.Desired.Role.Charge);
        Assert.False(enemy.Desired.Role.Purchased);
        Assert.Equal(0, enemy.Desired.Role.PurchaseCount);
        Assert.False(enemy.Desired.Role.Used);
        Assert.Equal(TimeSpan.FromMilliseconds(750), caster.Protection);
        Assert.Equal(caster.Protection, enemy.Protection);
        Assert.Equal(TimeSpan.Zero, plan.Players.Single(player => !player.Desired.Alive).Protection);
    }

    [Fact]
    public void Planner_rejects_a_changed_round_wrong_weapon_owner_or_reused_entity_id()
    {
        var players = new[] { Player("caster", "istaru", true, 500, charge: 14) };
        var saved = Frame(1000, players, [new(1, "weapon_ak47", "caster", 15, 60)]);
        Assert.Null(AbilityRewindPlanner.Build(Round with { Epoch = 4 }, saved, "caster", players, [], false, 80, 16000));
        var substitute = players[0] with { ParticipantId = "replacement" };
        Assert.Null(AbilityRewindPlanner.Build(Round, saved, "caster", [substitute], [], false, 80, 16000));
        Assert.Null(AbilityRewindPlanner.Build(Round, saved with { CarriedWeapons = [new(1, "weapon_ak47", "missing", 1, 2)] },
            "caster", players, [], false, 80, 16000));
        Assert.Null(AbilityRewindPlanner.Build(Round, saved, "caster", players, [new(1, "weapon_glock", null, 5, 0)], false, 80, 16000));
        Assert.Equal((80, 48), AbilityRewindRules.RoundClock(isCounterTerrorist: true));
        Assert.Equal((150, 34), AbilityRewindRules.RoundClock(isCounterTerrorist: false));
    }

    [Fact]
    public void Rewind_restarts_saved_medic_balance_and_witch_clocks_at_their_remaining_intervals()
    {
        var origin = DateTimeOffset.UnixEpoch.AddSeconds(100);
        var capturedAt = origin.AddMilliseconds(250);
        var restoredAt = capturedAt.AddSeconds(15);
        var target = Seat("ally", "tank", "A");
        target.BeginLife(Round.RoundKey);
        var medic = new MedicRoleHandler();
        var ally = Seat("medic", "medic", "A");
        var witch = new WitchRoleHandler();
        var enemy = Seat("witch", "witch", "B");
        var balance = new BalanceRoleHandler();
        Assert.True(medic.RecordActualHealthLoss(target, origin, 20));
        Assert.True(medic.ResolveFriendlyShot(ally, target, origin, true, 60, 100).Triggered);
        Assert.True(witch.ObserveHit(enemy, target, 1, null, origin));
        balance.GrantTemporaryHealth(new AbilityRolePlayer(target), 40, origin);
        target.RoundTemporaryState["unrelated"] = origin.ToString("O");
        var caster = Player("caster", "istaru", true, 500, charge: 14);
        var savedTarget = Player("ally", "tank", true, 1000, charge: 2);
        savedTarget = savedTarget with
        {
            Role = savedTarget.Role with
            {
                LifeKey = target.CurrentLifeKey,
                Temporary = new Dictionary<string, string>(target.RoundTemporaryState),
            },
        };
        var frame = Frame(1000, [caster, savedTarget], []) with { CapturedAt = capturedAt };

        var plan = Assert.IsType<AbilityRewindPlan>(AbilityRewindPlanner.Build(
            Round, frame, "caster", [caster, savedTarget], [], false, 80, 16000, restoredAt));
        var temporary = plan.Players.Single(player => player.Desired.SeatId == target.SeatId).Desired.Role.Temporary;
        Assert.Equal(origin.AddMilliseconds(500).ToString("O"), savedTarget.Role.Temporary[MedicRoleHandler.CooldownStateKey]);
        Assert.Equal(origin.ToString("O"), temporary["unrelated"]);
        target.RoundTemporaryState.Clear();
        foreach (var (key, value) in temporary) target.RoundTemporaryState.Add(key, value);

        Assert.False(medic.ResolveFriendlyShot(ally, target, restoredAt.AddMilliseconds(249), true, 60, 100).Triggered);
        Assert.Equal(5, medic.ResolveFriendlyShot(ally, target, restoredAt.AddMilliseconds(250), true, 60, 100).Healing);
        Assert.Empty(witch.TakeDueTicks(target, restoredAt.AddMilliseconds(749)));
        Assert.Equal(new WitchPoisonTick(enemy.SeatId, 2),
            Assert.Single(witch.TakeDueTicks(target, restoredAt.AddMilliseconds(750))));
        var rolePlayer = new AbilityRolePlayer(target);
        Assert.True(balance.RestoreTemporaryHealth(rolePlayer));
        balance.TickDecay(rolePlayer, restoredAt.AddMilliseconds(749));
        Assert.Equal(40, rolePlayer.TemporaryHealth);
        balance.TickDecay(rolePlayer, restoredAt.AddMilliseconds(750));
        Assert.Equal(39, rolePlayer.TemporaryHealth);
    }

    [Fact]
    public void Planner_rejects_an_unplanted_bomb_with_no_saved_ownership_instead_of_removing_it()
    {
        var caster = Player("caster", "istaru", true, 500, charge: 14);
        var previous = Frame(1000, [caster], []);
        var bomb = new AbilityRewindWeapon(22, "weapon_c4", "caster", 0, 0, IsC4: true);

        Assert.Null(AbilityRewindPlanner.Build(Round, previous, "caster", [caster], [bomb], false, 80, 16000));
        Assert.Null(AbilityRewindPlanner.Build(Round, previous, "caster", [caster],
            [bomb with { OwnerSeatId = null, LoosePosition = Vector3.One }], false, 80, 16000));
    }

    [Fact]
    public void Plan_keeps_the_same_unplanted_bomb_when_it_moves_between_ground_and_inventory()
    {
        var caster = Player("caster", "istaru", true, 500, charge: 14);
        var carried = new AbilityRewindWeapon(22, "weapon_c4", "caster", 0, 0, IsC4: true);
        var loose = carried with { OwnerSeatId = null, LoosePosition = new Vector3(11, 12, 13) };
        var earlierLoose = Frame(1000, [caster], []) with { LooseBomb = loose };
        var earlierCarried = Frame(1000, [caster with { ActiveWeapon = 22 }], [carried]);

        var toGround = Assert.IsType<AbilityRewindPlan>(AbilityRewindPlanner.Build(
            Round, earlierLoose, "caster", [caster], [carried], false, 80, 16000));
        Assert.Equal(new AbilityRewindWeaponPlan(loose, false), Assert.Single(toGround.Weapons));
        Assert.Empty(toGround.RemoveWeapons);
        var toCarrier = Assert.IsType<AbilityRewindPlan>(AbilityRewindPlanner.Build(
            Round, earlierCarried, "caster", [caster], [loose], false, 80, 16000));
        Assert.Equal(new AbilityRewindWeaponPlan(carried, false), Assert.Single(toCarrier.Weapons));
        Assert.Equal(22u, Assert.Single(toCarrier.Players).Desired.ActiveWeapon);
        var planted = Assert.IsType<AbilityRewindPlan>(AbilityRewindPlanner.Build(
            Round, earlierLoose, "caster", [caster], [], true, 80, 16000));
        Assert.Empty(planted.Weapons);
        Assert.Null(AbilityRewindPlanner.Build(Round, earlierLoose, "caster", [caster],
            [carried with { EntityId = 99 }], false, 80, 16000));
    }

    [Fact]
    public void A_previously_selected_bomb_does_not_disarm_a_player_after_it_is_planted()
    {
        var caster = Player("caster", "istaru", true, 800, 14);
        var bomb = new AbilityRewindWeapon(11, "weapon_c4", "caster", 0, 0, IsC4: true);
        var sidearm = new AbilityRewindWeapon(56, "weapon_glock", "caster", 20, 120);
        var plan = Assert.IsType<AbilityRewindPlan>(AbilityRewindPlanner.Build(Round,
            Frame(250, [caster with { ActiveWeapon = 11 }], [bomb, sidearm]), "caster",
            [caster with { ActiveWeapon = 56 }], [sidearm], plantedC4: true, 150, 16000));

        Assert.Equal(56u, Assert.Single(plan.Players).Desired.ActiveWeapon);
        Assert.Equal(56u, Assert.Single(plan.Weapons).Desired.EntityId);
    }

    [Fact]
    public void Snow_golem_environment_credit_keeps_only_the_time_remaining_at_the_snapshot()
    {
        var handler = new SnowGolemRoleHandler();
        var caster = Seat("snow", "snow_golem", "A");
        var target = Seat("target", "medic", "B");
        var life = target.BeginLife(Round.RoundKey);
        var hit = new DateTimeOffset(2026, 12, 4, 8, 0, 0, TimeSpan.Zero);
        handler.QueueHit(4, caster, target, Vector2.UnitX, 10, protectedTarget: false);
        Assert.Equal(1, handler.ApplyPending(5, hit, _ => true));
        var history = new AbilityRewindHistory();
        Assert.True(history.Record(Frame(250, [Player("caster", "istaru", true, 800, 14)], [])
            with { SnowKicks = handler.CaptureRewindKicks(hit.AddSeconds(3)) }));
        var saved = Assert.IsType<AbilityRewindFrame>(history.Find(Round, 15_250));
        handler.QueueHit(60, caster, target, Vector2.UnitY, 10, protectedTarget: false);

        var restoredAt = hit.AddSeconds(18);
        handler.RestoreRewindKicks(saved.SnowKicks!, restoredAt);
        Assert.Equal(0, handler.ApplyPending(61, restoredAt, _ => true));
        Assert.Equal("snow", handler.EnvironmentKillOwner(life, restoredAt.AddSeconds(2), wasEnvironmentDamage: true));
        Assert.Null(handler.EnvironmentKillOwner(life, restoredAt.AddMilliseconds(2001), wasEnvironmentDamage: true));
    }

    private static AbilitySeatState Seat(string id, string role, string team) => new(
        new AbilitySyncSeat { PlayerId = id, SteamId = id, RosterTeam = team, AbilityId = role },
        AbilityDefinitionCatalog.CreateProduction().Get(role));

    private static AbilityRewindPlayer Player(string id, string role, bool alive, int money, int charge,
        bool purchased = false, bool used = false, int previousPurchases = 0) =>
        new(id, role, alive, Vector3.Zero, Vector3.Zero, Vector3.Zero, alive ? 90 : 0, 50, true, false, money,
            new(charge, purchased, used, 1, "life-" + id, new Dictionary<string, string>(),
                new Dictionary<string, string>(), new Dictionary<string, TimeSpan>(), previousPurchases + (purchased ? 1 : 0)));

    private static AbilityRewindFrame Frame(long ms, IReadOnlyList<AbilityRewindPlayer> players, IReadOnlyList<AbilityRewindWeapon> weapons) =>
        new(Round, ms, 92, players, weapons);
}
