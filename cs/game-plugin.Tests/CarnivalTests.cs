using CaorenCup.Gamemodes.Chaos;
using System.Numerics;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class CarnivalTests
{
    private static ChaosRule Extra(string id, params string[] conflicts) => new()
    {
        Id = id, Family = id, Name = id, Description = id, Enabled = true, Conflicts = conflicts
    };

    private static IReadOnlyList<ChaosRule>? Extras(int id, bool exclusive, int budget, ChaosCountRange? count,
        params ChaosRule[] rules) => ChaosPlugin.PlanExtras(new ChaosPool { Rules = rules }, id, exclusive,
            budget, count, new HashSet<string>(), new HashSet<string>(), true, _ => true, new Random(287));

    [Fact]
    public void Opening_is_spent_once_and_both_completed_festivals_stay_out_of_the_deck()
    {
        var folder = Directory.CreateTempSubdirectory();
        var pool = ChaosPool.Read(Path.Combine(AppContext.BaseDirectory, "chaos-pool.json"));
        try
        {
            string file = Path.Combine(folder.FullName, OpeningRound.FileName);
            File.WriteAllText(file, """[["F07"],["F16"],["G13","G08","E02"]]""");
            Assert.Throws<InvalidDataException>(() => OpeningRound.Take(folder.FullName, pool));
            Assert.True(File.Exists(file));
            File.WriteAllText(file, """[["F07"],["F16"],["G13","T07"]]""");
            var rounds = OpeningRound.Take(folder.FullName, pool);
            Assert.Equal([7, 16, 0], rounds.Select(r => r.Festival));
            Assert.Equal(["G13", "T07"], rounds[2].Rules);
            Assert.Empty(OpeningRound.Take(folder.FullName, pool));
            var deck = new CarnivalDeck();
            deck.Reserve(7);
            deck.Reserve(16);
            Assert.Equal(25, deck.Chance);
            Assert.Equal(0, deck.Pick([7, 16], new Rolls(0)));
            Assert.Equal(2, deck.Pick([7, 16, 2], new Rolls(0, 0)));
            File.WriteAllText(file, """[["F07"],["F07"]]""");
            Assert.Throws<InvalidDataException>(() => OpeningRound.Take(folder.FullName, pool));
            Assert.True(File.Exists(file));
        }
        finally
        {
            foreach (var file in folder.GetFiles(OpeningRound.FileName + "*")) file.Delete();
            folder.Delete();
        }
    }

    [Fact]
    public void Showcase_does_not_replay_old_cards_if_cs_corrects_the_displayed_score()
    {
        var rounds = new CompletedRounds();
        for (int n = 1; n <= 17; n++)
        {
            int observed = n == 14 ? 11 : n;
            Assert.Equal(n, rounds.Start(observed, true));
            Assert.Equal(n, rounds.Start(observed, true));
            rounds.Scored();
            rounds.Scored();
        }
        rounds.Reset();
        Assert.Equal(1, rounds.Start(1));
    }

    [Fact]
    public void Showcase_waits_for_both_sides_and_expands_only_the_role_swap()
    {
        var pool = new ChaosPool { Rules = [Extra("T07")] };
        var folder = Directory.CreateTempSubdirectory();
        string file = Path.Combine(folder.FullName, OpeningRound.FileName);
        try
        {
            var order = Enumerable.Range(1,16).Select(n => new[] { $"F{n:00}" }).ToArray();
            File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(order));
            Assert.Throws<InvalidOperationException>(() => OpeningRound.Take(folder.FullName, pool, false));
            Assert.True(File.Exists(file));
            var show = OpeningRound.Take(folder.FullName, pool);
            Assert.Equal(17, show.Length);
            Assert.Equal(Enumerable.Range(1,16), show.Select(s => s.Festival).Distinct());
            Assert.Equal(5, show[4].Festival);
            Assert.Equal(5, show[5].Festival);
            Assert.Empty(OpeningRound.Take(folder.FullName, pool));
        }
        finally
        {
            foreach (var f in folder.GetFiles(OpeningRound.FileName + "*")) f.Delete();
            folder.Delete();
        }
    }

    [Fact]
    public void Exclusive_ignores_budget_and_count_but_six_point_mode_must_fit_both()
    {
        Assert.Empty(Extras(1, true, 3, new(2, 3), Extra("T06"))!);
        Assert.Empty(Extras(1, true, 7, null, Extra("T06"))!);
        Assert.Null(Extras(1, false, 5, null));
        Assert.Empty(Extras(1, false, 6, new(1, 1))!);
        Assert.Null(Extras(1, false, 6, new(2, 3)));
        Assert.Null(Extras(1, false, 7, new(1, 1), Extra("T06")));
        Assert.Equal("T06", Assert.Single(Extras(1, false, 7, new(2, 2), Extra("T06"))!).Id);
        Assert.Equal(2, Extras(4, false, 8, new(3, 3), Extra("T06"), Extra("T09"))!.Count);
    }

    [Fact]
    public void No_fallback_to_solo_if_pairing_is_impossible()
    {
        Assert.Null(Extras(1, false, 7, null, Extra("W10"), Extra("T06", "F01")));
        Assert.Null(Extras(4, false, 8, null, Extra("T06", "T09"), Extra("T09")));
        Assert.Null(Extras(5, false, 7, null, Extra("T06")));
        Assert.Single(Extras(5, false, 7, null, Extra("T06"), Extra("T09"))!);
        var deck = new CarnivalDeck();
        var random = new Random(287);
        Assert.Equal(0, deck.Pick([1, 2], random, _ => false));
        Assert.Equal(25, deck.Chance);
        Assert.Equal(2, Enumerable.Range(0, 4).Select(_ => deck.Pick([1, 2], random, id => id == 2)).First(id => id != 0));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("0")]
    [InlineData("true")]
    [InlineData("false")]
    public void Exclusive_command_accepts_boolean_values(string value)
    {
        Assert.True(ChaosPlugin.ParseOptions(["exclusive", value], out var settings).Success);
        Assert.Equal(value, settings["css_chaos_exclusive"]);
        Assert.False(ChaosPlugin.ParseOptions(["exclusive", "2"], out _).Success);
    }

    [Theory]
    [InlineData(0,0,0)]
    [InlineData(1,1,0)]
    [InlineData(4,2,2)]
    [InlineData(1,5,3)]
    public void Timed_and_ice_settlement_use_the_same_winner(int t, int ct, int expected)
        => Assert.Equal(expected, CarnivalRules.Winner(t, ct));

    [Fact]
    public void Ticket_surface_uses_copied_bounds_and_the_height_at_the_landing()
    {
        var slope = new IceSpawns.Surface(new(-50,-50,-50),new(50,50,50),Vector3.Zero,new(-1,0,1));
        Assert.True(slope.Contains(new(40, 0, 40)));
        Assert.False(slope.Contains(new(40,0,0)));
        Assert.False(slope.Contains(new(70,0,50)));
        var flat = slope with { Normal = Vector3.Zero };
        Assert.True(flat.Contains(new(0,10,10)));
        Assert.False(flat.Contains(new(0,10,30)));
    }

    [Fact]
    public void Ice_round_reserves_ten_different_safe_map_positions_across_both_teams()
    {
        var points = (from x in Enumerable.Range(0, 9)
                      from y in Enumerable.Range(0, 9)
                      select new Vector3(x * 500, y * 500, 0)).ToArray();
        var first = new HashSet<Vector3>();
        for (int seed = 0; seed < 16; seed++)
        {
            var occupied = new List<IceSpawns.Reservation>();
            var rng = new Random(seed);
            for (int i = 0; i < 10; i++)
            {
                int team = i < 5 ? 2 : 3;
                var spot = IceSpawns.Choose(points, team, occupied, rng,
                    point => point.X == 0 ? null : new IceSpawns.Landing(point, 0), (_, _) => true);
                Assert.True(spot.HasValue);
                var landing = spot.Value;
                Assert.Contains(landing.Position, points);
                Assert.NotEqual(0, landing.Position.X);
                Assert.All(occupied, other => Assert.True(Vector3.Distance(other.Landing.Position, landing.Position) >= 320));
                occupied.Add(new(team, landing));
            }
            first.Add(occupied[0].Landing.Position);
            foreach (var group in occupied.GroupBy(item => item.Team))
                Assert.True(group.Max(a => group.Max(b => Vector3.Distance(a.Landing.Position, b.Landing.Position))) > 1000);
        }
        Assert.True(first.Count > 1);
    }

    [Fact]
    public void Ice_spawn_rejects_overlaps_bad_floors_and_close_enemy_sightlines()
    {
        List<IceSpawns.Reservation> occupied = [new(2, new(Vector3.Zero, 90))];
        var near = new Vector3(450, 0, 0);
        var far = new Vector3(900, 0, 0);
        var rng = new Random(7);
        Assert.Null(IceSpawns.Choose([], 3, occupied, rng, p => new(p, 0), (_, _) => true));
        Assert.Null(IceSpawns.Choose([Vector3.Zero, near], 3, occupied, rng, p => new(p, 0), (_, _) => false));
        Assert.Null(IceSpawns.Choose([far], 3, occupied, rng, _ => null, (_, _) => true));
        Assert.Null(IceSpawns.Choose([far], 3, occupied, rng, _ => new(Vector3.Zero, 0), (_, _) => true));
        var chosen = IceSpawns.Choose([far, near], 3, occupied, rng, p => new(p, 0), (_, p) => p == near);
        Assert.Equal(near, chosen?.Position);
    }

    [Fact]
    public void Restricted_rounds_keep_objectives_and_remove_every_unusable_weapon()
    {
        foreach (int item in new[] { 47, 49, 55, 56 }) Assert.False(RoundInventory.Banned(3, item));
        foreach (int item in new[] { 1, 7, 31, 42, 43, 44, 45, 46, 48, 50, 51, 57, 59, 507 })
            Assert.True(RoundInventory.Banned(3, item));
        Assert.False(RoundInventory.Banned(1, 57));
        Assert.True(RoundInventory.Banned(1, 47));
        Assert.False(RoundInventory.Banned(2, 61));
        Assert.False(RoundInventory.Banned(2, 507));
        Assert.True(RoundInventory.Banned(2, 44));
        Assert.True(RoundInventory.Banned(2, 31));
        Assert.True(RoundInventory.Banned(2, 7));
        var classic = new ChaosEffect { Kind = "classic", Values = { ["id"] = 8 } };
        Assert.Equal("classic:G13", classic.ServiceKey("G13"));
        Assert.Equal("classic", classic.ServiceKey("W05"));
    }

    [Fact]
    public void Loadout_restrictions_override_shop_tags_and_never_spend_points_on_unusable_cards()
    {
        var pool = ChaosPool.Read(Path.Combine(AppContext.BaseDirectory, "chaos-pool.json"));
        var environment = pool.Rules.SelectMany(r => r.Requires).ToHashSet();
        var decoy = pool.Rules.Single(r => r.Id == "G13");
        Assert.False(pool.Rules.Single(r => r.Id == "E04").Enabled);
        foreach (var rule in pool.Rules.Where(r => r.Enabled && r.Id != "G13"))
        {
            if ("WGHE".Contains(rule.Id[0]) || rule.Family == "受击位移")
            {
                Assert.Contains(rule.Id, decoy.Conflicts);
                Assert.Null(pool.Draw(5 + rule.Impact, new HashSet<string>(), r => r == rule || r == decoy,
                    new Random(7), environment, countRange: new(2, 2), ensureDisjointNext: false));
            }
        }
        foreach (var restriction in pool.Rules.Where(r => r.Id is "G02" or "W10" or "G13"))
        {
            foreach (var modifier in pool.Rules.Where(r => r.Category == "投掷" && r != restriction))
                Assert.True(restriction.Blocks(modifier), $"{restriction.Id} + {modifier.Id}");
            var newCard = new ChaosRule { Id = "custom", Family = "custom", Name = "fire", Description = "", Requires = ["fire"] };
            Assert.True(restriction.Blocks(newCard));
        }
        Assert.NotNull(pool.Draw(7, new HashSet<string>(), r => r.Id is "G13" or "T07", new Random(7), environment));
        Assert.False(ChaosPlugin.Compatible(2, "W10", true));
        Assert.False(ChaosPlugin.Compatible(14, "W10", true));
    }

    [Theory]
    [InlineData(100, 1, 99, false, false)]
    [InlineData(100, 1, 100, false, true)]
    [InlineData(100, 1, 180, false, true)]
    [InlineData(1, 1, 1, false, true)]
    [InlineData(100, 19, 150, false, false)]
    [InlineData(1, 1, 15, true, false)]
    public void Freeze_uses_post_armor_damage_without_confusing_one_hp_with_a_lethal_hit(
        int before, int after, float damage, bool suppressed, bool expected)
        => Assert.Equal(expected, CarnivalRules.LethalIceHit(before, after, damage, suppressed));

    [Theory]
    [InlineData("weapon_molotov", true)]
    [InlineData("weapon_incgrenade", true)]
    [InlineData("weapon_decoy", false)]
    [InlineData("weapon_ak47", false)]
    [InlineData("molotov_projectile", false)]
    public void Cloak_hides_carried_fire_bottles_instead_of_relying_on_material_alpha(string name, bool hidden)
    {
        var mode = ChaosPlugin.CloakMode(name);
        Assert.Equal(hidden, mode == CounterStrikeSharp.API.Core.RenderMode_t.kRenderNone);
    }

    [Fact]
    public void Quiet_jump_keeps_cloak_but_weapons_and_running_break_it()
    {
        Assert.False(CarnivalRules.BreaksCloak(true, true, true, false, false));
        Assert.True(CarnivalRules.BreaksCloak(false, true, false, false, false));
        Assert.True(CarnivalRules.BreaksCloak(false, false, true, false, false));
        Assert.True(CarnivalRules.BreaksCloak(true, true, false, true, false));
        Assert.True(CarnivalRules.BreaksCloak(true, false, false, false, true));
        Assert.True(CarnivalRules.HideFrom(true, 2, 3));
        Assert.True(CarnivalRules.HideFrom(true, 3, 2));
        Assert.False(CarnivalRules.HideFrom(true, 3, 3));
        Assert.False(CarnivalRules.HideFrom(false, 2, 3));
    }

    [Fact]
    public void Reveal_then_read_then_shop_once_using_game_time()
    {
        var shop = new RoundShop();
        shop.Begin(false, true, 1);
        Assert.Equal(ShopStage.Draw, shop.Stage(121));
        Assert.Null(shop.Deadline);
        shop.Reveal(124);
        shop.Reveal(125);
        Assert.Equal(144f, shop.Deadline);
        Assert.Equal(ShopStage.Read, shop.Stage(128.99f));
        Assert.Equal(ShopStage.Buy, shop.Stage(129));
        Assert.Equal(15, shop.Remaining(129));
        shop.Open(144);
        Assert.Equal(30, shop.Remaining(144));
        Assert.Equal(ShopStage.Buy, shop.Stage(173.99f));
        shop.Open(179); // Recall must never be a new buying window.
        Assert.Equal(ShopStage.Closed, shop.Stage(179));
        shop.Begin(false, false, 200);
        Assert.Equal(ShopStage.Buy, shop.Stage(200));
        Assert.Equal(215f, shop.Deadline);
    }

    [Fact]
    public void Restricted_round_ends_freeze_after_reading_and_never_opens_shop()
    {
        var shop = new RoundShop();
        shop.Begin(true, true, 0);
        shop.Reveal(6);
        Assert.Equal(11f, shop.Deadline);
        Assert.Equal(ShopStage.Read, shop.Stage(10));
        Assert.Equal(ShopStage.Closed, shop.Stage(11));
        shop.Open(11);
        Assert.Equal(ShopStage.Closed, shop.Stage(12));
    }

    [Fact]
    public void Gaze_combines_body_and_head_time_without_losing_progress()
    {
        double progress = 0;
        for (int i = 0; i < 4; i++) progress = CarnivalRules.Focus(progress, .05, false);
        Assert.Equal(.2, progress, 5);
        Assert.Equal(.4, CarnivalRules.Focus(progress, .05, true), 5);
        Assert.Equal(.4, CarnivalRules.Focus(CarnivalRules.Focus(0, .05, true), .05, true), 5);
        Assert.Equal(.05, CarnivalRules.Focus(0, 2, false), 5);
    }

    [Fact]
    public void Light_and_rewind_windows_use_confirmed_ranges()
    {
        Assert.Equal(6, CarnivalRules.LightDuration(0, 0));
        Assert.Equal(9, CarnivalRules.LightDuration(0, 1));
        Assert.Equal(2, CarnivalRules.LightDuration(1, .5));
        Assert.Equal(2, CarnivalRules.LightDuration(2, 0));
        Assert.Equal(4, CarnivalRules.LightDuration(2, 1));
        Assert.Equal(4, CarnivalRules.RewindInterval(0));
        Assert.Equal(8, CarnivalRules.RewindInterval(1));
        Assert.Equal(.2, CarnivalRules.RewindAge(0));
        Assert.Equal(1.2, CarnivalRules.RewindAge(1));
    }

    [Fact]
    public void Truck_only_impacts_an_obstruction_or_a_deliberate_reverse()
    {
        Assert.False(CarnivalRules.Crash(500, false, false, 50));
        Assert.False(CarnivalRules.Crash(349, true, true, 0));
        Assert.True(CarnivalRules.Crash(350, true, false, 350));
        Assert.True(CarnivalRules.Crash(650, false, true, 100));
        Assert.False(CarnivalRules.Crash(650, false, true, 550));
    }

    [Fact]
    public void Aerial_pair_cannot_chain_and_secondary_has_no_horizontal_component()
    {
        Assert.True(CarnivalRules.CanDiveHit(false, false));
        Assert.False(CarnivalRules.CanDiveHit(true, false));
        Assert.False(CarnivalRules.CanDiveHit(false, true));
        Assert.Equal(new Vector3(0, 0, -1200), CarnivalRules.DiveVelocity(true, Vector3.UnitX, Vector3.UnitX));
        var left = CarnivalRules.DiveVelocity(false, Vector3.UnitX, Vector3.UnitX);
        var turn = CarnivalRules.DiveVelocity(false, Vector3.Normalize(new(0, 1, -2)), Vector3.UnitY);
        Assert.True(left.X > 0 && turn.Y > 0 && turn.X == 0 && turn.Z < left.Z);
    }

    [Fact]
    public void Footprints_require_contact_activation_and_a_fresh_friendly_jump()
    {
        Assert.False(CarnivalRules.CanBounce(.59, 0, true, true, true));
        Assert.True(CarnivalRules.CanBounce(.6, 0, true, false, true));
        Assert.False(CarnivalRules.CanBounce(.6, 0, false, false, true));
        Assert.True(CarnivalRules.CanBounce(.6, 0, false, true, true));
        Assert.False(CarnivalRules.CanBounce(2, .1, true, true, true));
        Assert.False(CarnivalRules.CanBounce(2, 0, true, false, false));
        Assert.False(CarnivalRules.CanBounce(5.6, 0, true, true, true));
    }

    [Fact]
    public void Barrier_uses_the_cooked_long_axis_and_checks_the_entire_swept_area()
    {
        Assert.Equal(120, CarnivalRules.BoardYaw(30, 160, 12));
        Assert.Equal(30, CarnivalRules.BoardYaw(30, 12, 160));
        Assert.True(CarnivalRules.InsideBoard(92, 20, 65, false, 17));
        Assert.False(CarnivalRules.InsideBoard(92, 20, 65, true, 17));
        Assert.True(CarnivalRules.InsideBoard(111, 0, 0, true, 17));
        Assert.False(CarnivalRules.InsideBoard(111, 0, 0, false, 17));
        Assert.False(CarnivalRules.InsideBoard(0, 26, 0, false, 17));
        Assert.Equal(450, CarnivalRules.HitBoard(500, 50));
        Assert.Equal(0, CarnivalRules.HitBoard(350, 500));
        Assert.Equal(350, CarnivalRules.HitBoard(350, float.NaN));
    }

    [Fact]
    public void Settlement_never_deletes_a_held_loan_during_the_win_callback()
    {
        var released = new List<(uint, int)>();
        var loans = new RoundInventory.LoanReturns((handle, count) => released.Add((handle, count)));
        uint ak = 342 | (17u << 15);
        uint replacement = 342 | (18u << 15);
        loans.BeginSettlement();
        loans.Return(ak);
        loans.Return(ak);
        loans.Return(426, 3);
        Assert.Empty(released);
        loans.Flush();
        loans.Flush();
        Assert.Equal(new (uint, int)[] { (ak, 0), (426, 3) }, released);
        Assert.DoesNotContain(released, x => x.Item1 == replacement);
        loans.Return(replacement);
        Assert.Equal((replacement, 0), released.Last());
    }

    [Theory]
    [InlineData("weapon_ak47")]
    [InlineData("weapon_knife")]
    [InlineData("weapon_c4")]
    [InlineData("weapon_molotov")]
    [InlineData("player")]
    public void World_items_stay_networked_but_use_the_non_rendering_mode(string model)
    {
        Assert.Equal(CounterStrikeSharp.API.Core.RenderMode_t.kRenderNone, ChaosPlugin.CloakMode(model, true));
        Assert.Equal(ChaosPlugin.CloakMode("viewmodel"), ChaosPlugin.CloakMode("viewmodel_arms"));
        Assert.Equal(CounterStrikeSharp.API.Core.RenderMode_t.kRenderTransAlpha, ChaosPlugin.CloakMode("viewmodel"));
    }

    [Fact]
    public void Delayed_scout_repair_only_replaces_a_missing_gun_for_the_original_live_player()
    {
        var check = new ChaosPlugin.ScoutCheck(42, 510, 3, 8);
        Assert.True(check.CanReissue(42, 510, 3, true, false));
        Assert.False(check.CanReissue(42, 510, 3, true, true));
        Assert.False(check.CanReissue(42, 510, 3, false, false));
        Assert.False(check.CanReissue(42, 510, 2, true, false));
        Assert.False(check.CanReissue(42 + (1u << 15), 510, 3, true, false));
        Assert.False(check.CanReissue(42, 510 + (1u << 15), 3, true, false));
    }

    [Fact]
    public void Bomb_carrier_rechecks_late_decoy_holster_but_never_interrupts_arming()
    {
        Assert.Equal(RoundInventory.ReturnState.Done, RoundInventory.DecoyReturn(false, 0, false, true, false));
        Assert.Equal(RoundInventory.ReturnState.Pending, RoundInventory.DecoyReturn(true, .25f, true, false, false));
        Assert.Equal(RoundInventory.ReturnState.Pending, RoundInventory.DecoyReturn(true, 1.25f, false, false, false));
        Assert.Equal(RoundInventory.ReturnState.Equip, RoundInventory.DecoyReturn(true, 1.55f, false, true, false));
        Assert.Equal(RoundInventory.ReturnState.Done, RoundInventory.DecoyReturn(true, 1.55f, false, true, true));
        Assert.Equal(RoundInventory.ReturnState.Pending, RoundInventory.DecoyReturn(true, 1.9f, false, false, false));
        Assert.Equal(RoundInventory.ReturnState.Equip, RoundInventory.DecoyReturn(true, 2.1f, false, true, false));
        Assert.Equal(RoundInventory.ReturnState.Done, RoundInventory.DecoyReturn(true, 1.9f, true, false, false));
        Assert.Equal(RoundInventory.ReturnState.Done, RoundInventory.DecoyReturn(true, 3, false, true, false));
    }

    [Fact]
    public void Deferred_removal_never_follows_a_transferred_weapon_or_reused_index()
    {
        uint pawn = 433 | (90u << 15);
        uint ak = 342 | (15u << 15);
        var pending = new RoundInventory.PendingWeapon(pawn, 44);
        Assert.True(pending.CanRemove(pawn, ak, ak));
        Assert.False(pending.CanRemove(277, ak, ak));
        Assert.False(pending.CanRemove(pawn, 342 | (16u << 15), ak));
        Assert.False(pending.CanRemove(pawn + (1u << 15), ak, ak));
        Assert.False(pending.CanRemove(uint.MaxValue, ak, ak));
    }

    private sealed class Rolls(params int[] rolls) : Random
    {
        private readonly Queue<int> values = new(rolls);
        public override int Next(int maxValue) => values.Dequeue();
    }

    [Fact]
    public void Empty_pool_pauses_pity_and_success_forces_one_ordinary_group()
    {
        var deck = new CarnivalDeck();
        var random = new Rolls(25, 50, 75, 99, 0, 0, 0);
        Assert.Equal(0, deck.Pick([1], random));
        Assert.Equal(0, deck.Pick([1], random));
        Assert.Equal(0, deck.Pick([], random));
        Assert.Equal(75, deck.Chance);
        Assert.Equal(0, deck.Pick([1], random));
        Assert.Equal(100, deck.Chance);
        Assert.Equal(1, deck.Pick([1], random));
        Assert.Equal(0, deck.Pick([2], random));
        Assert.Equal(25, deck.Chance);
        Assert.Equal(0, deck.Pick([1], random));
        Assert.Equal(2, deck.Pick([1, 2], random));
    }

    [Theory]
    [InlineData(349, 0)]
    [InlineData(350, 10)]
    [InlineData(400, 18)]
    [InlineData(500, 35)]
    [InlineData(600, 58)]
    [InlineData(700, 85)]
    [InlineData(750, 100)]
    public void Impact_rounds_after_interpolation(int speed, int damage)
        => Assert.Equal(damage, CarnivalRules.Collision(speed));

    [Fact]
    public void Rental_bills_started_tenths_and_caps_at_eight_seconds()
    {
        Assert.Equal(50, 50 * CarnivalRules.RentalUnits(0));
        Assert.Equal(2350, 50 * CarnivalRules.RentalUnits(4.699));
        Assert.Equal(2400, 50 * CarnivalRules.RentalUnits(4.7));
        Assert.Equal(4000, 50 * CarnivalRules.RentalUnits(8));
    }

    [Fact]
    public void All_speed_rolls_follow_relative_weights_excluding_current()
    {
        int[] weights = [20, 15, 10, 15, 20, 20];
        for (int current = 0; current < 6; current++)
        {
            var counts = new int[6];
            for (int roll = 0; roll < 100 - weights[current]; roll++)
                counts[CarnivalRules.NextGear(current, new Rolls(roll))]++;
            Assert.Equal(weights.Select((n, i) => i == current ? 0 : n), counts);
        }
    }

    [Fact]
    public void Each_team_keeps_both_sizes_for_unbalanced_rosters()
    {
        var rng = new Random(287);
        for (int t = 2; t <= 10; t++)
            for (int ct = 2; ct <= 10; ct++)
            {
                int small = CarnivalRules.SmallT(t, ct, rng);
                Assert.InRange(small, 1, t - 1);
                Assert.InRange((t + ct) / 2 - small, 1, ct - 1);
            }
    }

    [Theory]
    [InlineData(1, 10, true, true)]
    [InlineData(1, 10, false, false)]
    [InlineData(1, 16, true, false)]
    [InlineData(0, 10, true, false)]
    [InlineData(2, 8, false, true)]
    public void Only_natural_draws_advance_the_rotation(int winner, int reason, bool settled, bool advance)
    {
        var rounds = new CompletedRounds();
        var rotation = new ChaosRotation();
        rotation.NewRound(rounds.Start(1), 1, out _);
        rotation.RoundEnded();
        if (CompletedRounds.Counts(winner, reason, settled)) rounds.Scored();
        Assert.True(rotation.NewRound(rounds.Start(1), 1, out bool replace));
        Assert.Equal(advance, replace);
    }

    [Theory]
    [InlineData(1, "W10", true, false)]
    [InlineData(7, "H07", true, false)]
    [InlineData(5, "W09", true, false)]
    [InlineData(16, "T09", true, false)]
    [InlineData(12, "E01", true, false)]
    [InlineData(3, "H06", false, false)]
    [InlineData(3, "H06", true, true)]
    [InlineData(3, "E07", true, true)]
    [InlineData(3, "H07", true, true)]
    [InlineData(4, "W09", true, true)]
    public void Only_compatible_modifiers_with_lifecycle_support_can_pair(int id, string rule, bool reset, bool expected)
        => Assert.Equal(expected, ChaosPlugin.Compatible(id, rule, reset));

    [Theory]
    [InlineData("full", 160, 96)]
    [InlineData("half", 200, 42)]
    public void Construction_mesh_is_a_closed_solid_of_the_expected_size(string kind, int width, int height)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !Directory.Exists(Path.Combine(root.FullName, "game-plugin", "Features")))
            root = root.Parent;
        Assert.NotNull(root);
        string name = $"barricade_{kind}";
        string path = Path.Combine(root.FullName, "game-plugin", "Features", "InGameMenu", "resources", "models", "caoren", "chaos", name);
        Assert.Contains("PhysicsHullFromRender", File.ReadAllText(path + ".vmdl"));
        var vertices = File.ReadLines(path + ".smd")
            .SkipWhile(line => line != "triangles")
            .Where(line => line.StartsWith("0 ", StringComparison.Ordinal))
            .Select(line => line.Split(' '))
            .Select(parts => new Vector3(int.Parse(parts[1]), int.Parse(parts[2]), int.Parse(parts[3])))
            .ToArray();
        Assert.Equal(36, vertices.Length);
        Assert.Equal(8, vertices.Distinct().Count());
        Assert.Equal(new Vector3(-6, -width / 2, 0), vertices.Aggregate(Vector3.Min));
        Assert.Equal(new Vector3(6, width / 2, height), vertices.Aggregate(Vector3.Max));
        var edges = vertices.Chunk(3).SelectMany(t => new[] { (t[0], t[1]), (t[1], t[2]), (t[2], t[0]) }).ToHashSet();
        Assert.Equal(36, edges.Count);
        foreach (var (from, to) in edges) Assert.Contains((to, from), edges);
    }

    [Fact]
    public void No_repeats_or_reshuffle_even_after_all_sixteen()
    {
        var random = new Random(287);
        var deck = new CarnivalDeck();
        var picks = Enumerable.Range(0, 200).Select(_ => deck.Pick(Enumerable.Range(1, 16), random)).Where(x => x != 0).ToArray();
        Assert.Equal(16, picks.Length);
        Assert.Equal(16, picks.Distinct().Count());
    }

    [Theory]
    [InlineData(30, 150)]
    [InlineData(45, 165)]
    [InlineData(60, 180)]
    public void Recall_and_round_clock_boundaries(int duration, int initial)
    {
        var clock = new PhaseClock(duration);
        Assert.Equal(initial, clock.InitialSeconds(1));
        Assert.Equal(Stage.Carnival, clock.At(duration - .01));
        Assert.Equal(Stage.Recall, clock.At(duration));
        Assert.Equal(Stage.Live, clock.At(duration + 5));
        var near = new Arc(Vector3.Zero, new(100, 0, 0), duration + .05, duration + 5);
        var far = new Arc(Vector3.Zero, new(5000, 0, 0), duration + .05, duration + 5);
        Assert.True(near.Landed < far.Landed);
        Assert.Equal(new Vector3(5000, 0, 0), far.Point(duration + 5));
    }
}
