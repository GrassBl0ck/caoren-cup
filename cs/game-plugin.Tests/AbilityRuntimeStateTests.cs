using Caoren;
using Caoren.AbilityMode;
using CaotaiCup.Contracts;
using CaotaiCup.Gamemodes.Ability;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

public sealed class AbilityRuntimeStateTests
{
    private const string DigestA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string DigestB = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    [Fact]
    public void A_delayed_death_cannot_kill_the_next_life_or_credit_an_already_settled_round()
    {
        var runtime = RunningRuntime();
        var seat = runtime.State!.Seats["A2"];
        var old = seat.BeginLife("round-1");
        runtime.Disconnect(seat.CurrentSteamId);
        runtime.Reconnect(seat.CurrentSteamId);
        var current = seat.BeginLife("round-1");
        Assert.False(runtime.RecordDeath(old, "A2", "B1").Counted);
        Assert.True(seat.IsAlive);
        Assert.True(runtime.RecordDeath(current, "A2", "B1").Counted);
        var last = seat.BeginLife("round-1");
        Assert.True(runtime.CompleteRound("round-1", RoundOutcome.TeamBWin).Counted);
        Assert.False(runtime.RecordDeath(last, "A2", "B1").Counted);
        Assert.Equal(3, seat.Charge);
        Assert.Equal(3, runtime.State.Seats["B1"].Charge);
    }

    [Fact]
    public void Confirmed_config_arms_runtime_and_identity_must_match_before_start()
    {
        var runtime = CreateRuntime();

        var activation = runtime.ApplyConfirmed(Config());

        Assert.True(activation.Activated);
        Assert.Equal(AbilityRuntimeLifecycle.Armed, runtime.State!.Lifecycle);
        Assert.False(runtime.Start(new("wrong", 1, DigestA)).Ok);
        Assert.True(runtime.Start(new("match-1", 1, DigestA)).Ok);
        Assert.Equal(AbilityRuntimeLifecycle.Running, runtime.State.Lifecycle);
    }

    [Fact]
    public void Disabled_or_invalid_identity_config_never_activates()
    {
        var runtime = CreateRuntime();
        var disabled = Config() with { AbilityModeEnabled = false };

        Assert.False(runtime.ApplyConfirmed(disabled).Activated);
        Assert.Null(runtime.State);

        var badDigest = Config() with { ContentDigest = "invalid" };
        Assert.False(runtime.ApplyConfirmed(badDigest).Activated);
        Assert.Null(runtime.State);
    }

    [Fact]
    public void Duplicate_sync_preserves_runtime_but_new_match_replaces_it()
    {
        var runtime = CreateRuntime();
        runtime.ApplyConfirmed(Config());
        var seat = runtime.State!.Seats["A1"];
        runtime.Charges.Add(seat, 7, ChargeReason.Test);

        var duplicate = runtime.ApplyConfirmed(Config() with { SyncId = "sync-retry" });

        Assert.True(duplicate.Duplicate);
        Assert.Same(seat, runtime.State.Seats["A1"]);
        Assert.Equal(7, seat.Charge);

        var replacement = Config("match-2", 1, DigestB);
        var replaced = runtime.ApplyConfirmed(replacement);

        Assert.True(replaced.ReplacedPreviousMatch);
        Assert.Equal("match-2", runtime.State.MatchId);
        Assert.All(runtime.State.Seats.Values, item => Assert.Equal(0, item.Charge));
    }

    [Fact]
    public void Disconnect_and_same_steam_reconnect_preserve_seat_state()
    {
        var runtime = RunningRuntime();
        var seat = runtime.State!.Seats["A1"];
        runtime.Charges.Add(seat, 5, ChargeReason.Test);
        seat.CrossRoundState["stack"] = "3";

        Assert.True(runtime.Disconnect("76561198000000001"));
        Assert.False(seat.IsConnected);
        Assert.True(runtime.Reconnect("76561198000000001"));

        Assert.True(seat.IsConnected);
        Assert.Equal(5, seat.Charge);
        Assert.Equal("3", seat.CrossRoundState["stack"]);
    }

    [Fact]
    public void Formal_substitute_takes_over_next_round_and_inherits_only_cross_round_state()
    {
        var runtime = RunningRuntime();
        var seat = runtime.State!.Seats["A1"];
        runtime.Charges.Add(seat, 6, ChargeReason.Test);
        seat.CrossRoundState["persistent"] = "yes";
        seat.RoundTemporaryState["temporary"] = "no";

        Assert.True(runtime.QueueSubstitution("A1", "76561198000000999").Ok);
        Assert.Equal("76561198000000001", seat.CurrentSteamId);

        runtime.BeginRound("round-2");

        Assert.Equal("76561198000000999", seat.CurrentSteamId);
        Assert.Equal(6, seat.Charge);
        Assert.Equal("yes", seat.CrossRoundState["persistent"]);
        Assert.Empty(seat.RoundTemporaryState);
    }

    [Fact]
    public void New_round_resets_per_round_usage_without_resetting_charge()
    {
        var runtime = RunningRuntime();
        var seat = runtime.State!.Seats["A1"];
        runtime.Charges.Add(seat, 4, ChargeReason.Test);
        seat.MarkAbilityUsed();
        seat.MarkChargePurchased();

        runtime.BeginRound("round-2");

        Assert.False(seat.AbilityUsedThisRound);
        Assert.False(seat.ChargePurchasedThisRound);
        Assert.Equal(1500, seat.NextChargePrice);
        Assert.Equal(1000, runtime.State!.Seats["A2"].NextChargePrice);
        seat.MarkChargePurchased();
        Assert.Equal(2000, seat.NextChargePrice);
        Assert.Equal(1000, RunningRuntime().State!.Seats["A1"].NextChargePrice);
        Assert.Equal(4, seat.Charge);
    }

    [Fact]
    public void Charge_price_follows_the_purchaser_when_a_substitute_takes_the_seat()
    {
        var runtime = RunningRuntime();
        var seat = runtime.State!.Seats["A1"];
        string original = seat.CurrentSteamId;
        seat.MarkChargePurchased();
        Assert.True(runtime.QueueSubstitution("A1", "76561198000000099").Ok);
        runtime.BeginRound("substitute");
        Assert.Equal(1000, seat.NextChargePrice);
        Assert.True(runtime.QueueSubstitution("A1", original).Ok);
        runtime.BeginRound("original");
        Assert.Equal(1500, seat.NextChargePrice);
    }

    [Fact]
    public void Actual_life_death_and_enemy_kill_award_once_but_new_life_can_award_again()
    {
        var runtime = RunningRuntime();
        var attacker = runtime.State!.Seats["A1"];
        var victim = runtime.State.Seats["B1"];

        var first = runtime.RecordDeath("life-b1-1", victim.SeatId, attacker.SeatId);
        var duplicate = runtime.RecordDeath("life-b1-1", victim.SeatId, attacker.SeatId);
        var secondLife = runtime.RecordDeath("life-b1-2", victim.SeatId, attacker.SeatId);

        Assert.True(first.Counted);
        Assert.False(duplicate.Counted);
        Assert.True(secondLife.Counted);
        Assert.Equal(4, attacker.Charge);
        Assert.Equal(4, victim.Charge);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("A1")]
    [InlineData("A2")]
    public void Suicide_teamkill_and_world_death_never_award_kill_charge(string? attackerSeatId)
    {
        var runtime = RunningRuntime();
        var victim = runtime.State!.Seats["A1"];

        runtime.RecordDeath("life-a1", victim.SeatId, attackerSeatId);

        Assert.Equal(2, victim.Charge);
        if (attackerSeatId is not null && attackerSeatId != victim.SeatId)
            Assert.Equal(0, runtime.State.Seats[attackerSeatId].Charge);
    }

    [Fact]
    public void Final_round_result_awards_connected_dead_and_disconnected_seats_once()
    {
        var runtime = RunningRuntime();
        runtime.Disconnect("76561198000000002");

        Assert.True(runtime.CompleteRound("round-1", RoundOutcome.TeamAWin).Counted);
        Assert.False(runtime.CompleteRound("round-1", RoundOutcome.TeamAWin).Counted);

        Assert.All(runtime.State!.Seats.Values.Where(s => s.RosterTeam == "A"), seat => Assert.Equal(1, seat.Charge));
        Assert.All(runtime.State.Seats.Values.Where(s => s.RosterTeam == "B"), seat => Assert.Equal(1, seat.Charge));
    }

    [Theory]
    [InlineData(RoundOutcome.Draw)]
    [InlineData(RoundOutcome.Restarted)]
    [InlineData(RoundOutcome.AdminCancelled)]
    public void Non_final_round_outcomes_award_nothing(RoundOutcome outcome)
    {
        var runtime = RunningRuntime();

        runtime.CompleteRound("round-1", outcome);

        Assert.All(runtime.State!.Seats.Values, seat => Assert.Equal(0, seat.Charge));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ultimate_requires_an_unsettled_round_and_does_not_spend_charge_outside_it(bool afterSettlement)
    {
        var runtime = CreateRuntime();
        Assert.True(runtime.ApplyConfirmed(Config()).Activated);
        Assert.True(runtime.Start(new("match-1", 1, DigestA)).Ok);
        var seat = runtime.State!.Seats["A2"];
        runtime.Charges.Add(seat, 8, ChargeReason.Test);
        var roles = new AbilityRoleCoordinator(AbilityRoleRegistry.Create(null), new MovementModifierService());
        roles.BindSeats(runtime.State.Seats.Values);
        var command = new AbilityCommandService(runtime.Charges, roles.ActiveHandlers);
        if (afterSettlement)
        {
            Assert.True(runtime.BeginRound("round-1").Ok);
            Assert.True(runtime.CompleteRound("round-1", RoundOutcome.Draw).Counted);
        }

        var denied = command.UseUltimate(seat,
            CounterStrikeAbilityRuntimeAdapter.CreateBoundUltimateContext(runtime.State, isAlive: true), () => { });

        Assert.Equal("INVALID_PHASE", denied.Code);
        Assert.Equal(8, seat.Charge);
        Assert.False(seat.AbilityUsedThisRound);
        Assert.DoesNotContain(TankRoleHandler.UltimateStateKey, seat.RecoverableUntil.Keys);

        Assert.True(runtime.BeginRound("round-2").Ok);
        var allowed = command.UseUltimate(seat,
            CounterStrikeAbilityRuntimeAdapter.CreateBoundUltimateContext(runtime.State, isAlive: true), () => { });

        Assert.True(allowed.Ok);
        Assert.Equal(0, seat.Charge);
        Assert.True(seat.AbilityUsedThisRound);
    }

    [Theory]
    [InlineData("before", 1f, 15f, true, false, false)]
    [InlineData("settled", 1f, 15f, true, false, false)]
    [InlineData("active", 35.5f, 15f, false, false, true)]
    [InlineData("active", 35.51f, 15f, false, false, false)]
    [InlineData("active", 115f, 120f, true, false, true)]
    [InlineData("active", 140.5f, 120f, false, false, true)]
    [InlineData("active", 140.51f, 120f, false, false, false)]
    [InlineData("active", 125f, 120f, false, true, false)]
    public void Purchase_follows_actual_freeze_end_and_never_reopens_a_closed_buy_window(
        string phase, float now, float freezeEnd, bool frozen, bool closed, bool shouldBuy)
    {
        var runtime = CreateRuntime();
        Assert.True(runtime.ApplyConfirmed(Config()).Activated);
        Assert.True(runtime.Start(new("match-1", 1, DigestA)).Ok);
        if (phase != "before") Assert.True(runtime.BeginRound("round-1").Ok);
        if (phase == "settled") Assert.True(runtime.CompleteRound("round-1", RoundOutcome.Draw).Counted);
        var seat = runtime.State!.Seats["A2"];
        var money = new PurchaseMoney();
        var command = new AbilityCommandService(runtime.Charges);
        var context = CounterStrikeAbilityRuntimeAdapter.CreateBoundChargePurchaseContext(runtime.State, isAlive: true,
            isInBuyZone: true, now, freezeEnd, frozen, closed, buySeconds: 20.5f);

        var menu = CaotaiCupAbilityPlugin.BuildPersonalAbilityView(
            new("坦克", "0/12", "", "", "", "", ""), runtime.State, seat, context, money.Balance);
        Assert.Equal(shouldBuy ? "round-1" : null, menu.RoundKey);
        var result = command.BuyCharge(seat, context, money, () => { });

        Assert.Equal(shouldBuy ? "OK" : "OUTSIDE_BUY_TIME", result.Code);
        Assert.Equal(shouldBuy ? 1000 : 2000, money.Balance);
        Assert.Equal(shouldBuy ? 1 : 0, seat.Charge);
        Assert.Equal(shouldBuy, seat.ChargePurchasedThisRound);
    }

    [Fact]
    public void Invalid_pending_assignment_cannot_partially_remove_or_replace_other_seats()
    {
        var runtime = RunningRuntime();
        var original = runtime.State!.Seats.ToDictionary(entry => entry.Key, entry => entry.Value);
        var result = runtime.SynchronizeSeats([
            new AbilitySyncSeat { PlayerId = "A1", SteamId = original["A1"].CurrentSteamId, RosterTeam = "A", AbilityId = "tank" },
            new AbilitySyncSeat { PlayerId = "bad", SteamId = "76561198000000555", RosterTeam = "B", AbilityId = "missing" }
        ]);

        Assert.False(result.Ok);
        Assert.Empty(result.Removed);
        Assert.Empty(result.Updated);
        Assert.Equal(original.Count, runtime.State.Seats.Count);
        foreach (var (id, seat) in original) Assert.Same(seat, runtime.State.Seats[id]);
    }

    [Fact]
    public void Purchase_survives_reconnect_and_late_round_start_but_not_a_new_participant()
    {
        var runtime = RunningRuntime();
        var seat = runtime.State!.Seats["A2"];
        var original = seat.CurrentSteamId;
        var life = seat.BeginLife("round-1");
        var money = new PurchaseMoney();
        var commands = new AbilityCommandService(runtime.Charges);
        AbilityCommandResult Buy() => commands.BuyCharge(seat,
            CounterStrikeAbilityRuntimeAdapter.CreateBoundChargePurchaseContext(runtime.State,
                seat.IsAlive, true, 16, 15, false, false, 20), money, () => { });

        Assert.True(Buy().Ok);
        Assert.True(runtime.Disconnect(original));
        Assert.True(runtime.Reconnect(original));
        Assert.Equal("ALREADY_PURCHASED", Buy().Code);
        Assert.True(runtime.QueueSubstitution("A2", "76561198000000999").Ok);
        Assert.True(runtime.BeginRound("round-2").Ok);
        Assert.False(runtime.RecordDeath(life, "A2", "B1").Counted);
        Assert.True(runtime.Reconnect(seat.CurrentSteamId));
        seat.BeginLife("round-2");
        Assert.Equal(1000, seat.NextChargePrice);
        Assert.True(Buy().Ok);
        Assert.Equal(0, money.Balance);
        Assert.False(runtime.BeginRound("round-1").Ok);
        Assert.Equal("ALREADY_PURCHASED", Buy().Code);
        Assert.True(runtime.QueueSubstitution("A2", original).Ok);
        Assert.True(runtime.BeginRound("round-3").Ok);
        Assert.Equal(1500, seat.NextChargePrice);
        Assert.Equal(2, seat.Charge);
    }

    [Fact]
    public void Personal_menu_hides_unavailable_charge_and_recovers_without_spending()
    {
        var runtime = RunningRuntime();
        var seat = runtime.State!.Seats["A2"];
        var money = new PurchaseMoney();
        var context = new ChargePurchaseContext(true, true, true, true, true);
        PersonalAbilityMenuView Menu(ChargePurchaseContext current, int balance) =>
            CaotaiCupAbilityPlugin.BuildPersonalAbilityView(
                new("坦克", "0/12", "", "", "", "", ""), runtime.State, seat, current, balance);

        Assert.Null(Menu(context with { IsAlive = false }, money.Balance).RoundKey);
        Assert.Null(Menu(context with { IsInBuyZone = false }, money.Balance).RoundKey);
        var poor = Menu(context, 999);
        Assert.Null(poor.RoundKey);
        Assert.Contains("$1000", poor.Status.Prompt);
        var offer = Menu(context, money.Balance);
        Assert.Equal("round-1", offer.RoundKey);
        Assert.Equal(1000, offer.NextChargePrice);
        Assert.Equal(0, seat.Charge);
        Assert.False(seat.ChargePurchasedThisRound);
        Assert.True(new AbilityCommandService(runtime.Charges).BuyCharge(seat, context, money, () => { }).Ok);
        Assert.Null(Menu(context, 2000).RoundKey);
        Assert.True(runtime.BeginRound("round-2").Ok);
        Assert.Null(Menu(context, money.Balance).RoundKey);
        var second = Menu(context, 1500);
        Assert.Equal("round-2", second.RoundKey);
        Assert.Equal(1500, second.NextChargePrice);
        runtime.Charges.Add(seat, 12, ChargeReason.Test);
        Assert.Null(Menu(context, 1500).RoundKey);
        Assert.Contains("达到上限", Menu(context, 0).Status.Prompt);
        Assert.Equal(1000, money.Balance);
    }

    private sealed class PurchaseMoney : IMoneyAccount
    {
        public int Balance { get; private set; } = 2000;
        public bool TryDebit(int amount)
        {
            if (Balance < amount) return false;
            Balance -= amount;
            return true;
        }
        public bool TryCredit(int amount)
        {
            Balance += amount;
            return true;
        }
    }

    internal static AbilityMatchRuntime RunningRuntime()
    {
        var runtime = CreateRuntime();
        runtime.ApplyConfirmed(Config());
        runtime.Start(new("match-1", 1, DigestA));
        runtime.BeginRound("round-1");
        return runtime;
    }

    private static AbilityMatchRuntime CreateRuntime() => new(AbilityDefinitionCatalog.CreateForRuntime([
        new("medic", "医师", 12, AbilityReleaseModel.A),
        new("tank", "坦克", 12, AbilityReleaseModel.B, FixedCost: 8),
        new("witch", "女巫", 10, AbilityReleaseModel.A),
        new("commander", "指挥官", 10, AbilityReleaseModel.B, FixedCost: 5),
    ]));

    private static AbilitySyncConfig Config(string matchId = "match-1", int revision = 1, string digest = DigestA) => new()
    {
        ProtocolVersion = 1,
        SyncId = $"sync-{matchId}-{revision}",
        MatchId = matchId,
        Revision = revision,
        CatalogVersion = "ability-catalog-v1",
        AbilityModeEnabled = true,
        ContentDigest = digest,
        Seats =
        [
            new() { PlayerId = "A1", SteamId = "76561198000000001", RosterTeam = "A", InitialSide = "CT", AbilityId = "medic" },
            new() { PlayerId = "A2", SteamId = "76561198000000002", RosterTeam = "A", InitialSide = "CT", AbilityId = "tank" },
            new() { PlayerId = "B1", SteamId = "76561198000000003", RosterTeam = "B", InitialSide = "T", AbilityId = "witch" },
            new() { PlayerId = "B2", SteamId = "76561198000000004", RosterTeam = "B", InitialSide = "T", AbilityId = "commander" },
        ],
    };
}
