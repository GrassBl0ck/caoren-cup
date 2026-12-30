using CaotaiCup.Gamemodes.Infection;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

public sealed class InfectionRuntimeTests
{
    private sealed class Host : IInfectionRoundHost, IInfectionRespawn, IInfectionLoadout
    {
        internal readonly Dictionary<uint, InfectionPlayer> Roster = [];
        internal readonly List<(uint Id, InfectionSide Side)> Spawns = [];
        internal readonly List<InfectionSpawn> Loadouts = [];
        internal readonly List<InfectionResult> Results = [];
        internal Action<uint>? AfterSpawn;
        internal int NativeStarts;
        private uint _pawn = 100;

        internal void Join(uint id, InfectionSide side) => Roster[id] = new(id, side, ++_pawn);
        internal void Kill(uint id) => Roster[id] = Roster[id] with { AlivePawn = null };
        public IReadOnlyList<InfectionPlayer> Players() => Roster.Values.OrderBy(p => p.Id).ToArray();
        public InfectionPlayer? Find(uint id) => Roster.TryGetValue(id, out var p) ? p : null;
        public void SetSide(uint id, InfectionSide side) => Roster[id] = Roster[id] with { Side = side, IsUnassigned = false };
        public void BeginNativeRound() => NativeStarts++;
        public void EndNativeRound(InfectionResult result, int kills) => Results.Add(result);
        public void Announce(string message) { }
        public void Spawn(uint id, InfectionSide side)
        {
            Spawns.Add((id, side));
            Join(id, side);
            AfterSpawn?.Invoke(id);
        }
        public void Equip(InfectionSpawn spawn) => Loadouts.Add(spawn);
    }

    private sealed class Harness
    {
        internal readonly Host Host = new();
        internal readonly InfectionRuntime Runtime;
        internal int Tick;
        internal double Now;

        internal Harness(int players, Func<bool>? waiting = null)
        {
            for (uint i = 1; i <= players; i++) Host.Join(i, i == 1 ? InfectionSide.Guard : InfectionSide.Infected);
            Runtime = new(Host, Host, Host, new InfectionTuning(GuardPercent: 40), _ => { })
                { WaitingForFirstGuide = waiting };
            Runtime.Start();
        }

        internal void Pulse(double elapsed = 0.02)
        {
            Tick++;
            Now += elapsed;
            Runtime.Pulse(Tick, Now);
        }

        internal void Open()
        {
            Runtime.NativeRoundStarted(Tick);
            Pulse(); // roster locks
            Pulse(); // equipment
        }

        internal void Kill(uint victim, uint attacker)
        {
            Host.Kill(victim);
            Runtime.Death(Tick, Now, victim, attacker, InfectionKillCause.Combat);
        }
    }

    [Fact]
    public void Failed_write_then_failed_cleanup_never_overwrites_a_later_owner_on_retry()
    {
        var values = InfectionSettings.Definitions.ToDictionary(d => d.Name, _ => 7m);
        var failures = 2;
        var settings = new InfectionSettings(name => new(() => values[name], value =>
        {
            if (name == "mp_timelimit" && failures-- > 0)
            {
                if (value == 0) values[name] = value;
                throw new InvalidOperationException("simulated native failure");
            }
            values[name] = value;
        }));
        Assert.Throws<InvalidOperationException>(settings.Apply);
        Assert.Throws<AggregateException>(settings.Restore);
        Assert.Equal(7, values["mp_ignore_round_win_conditions"]);
        values["mp_timelimit"] = 20;
        settings.Restore();
        Assert.Equal(20, values["mp_timelimit"]);
        settings.Apply();
        settings.Verify();
        settings.Restore();
        Assert.Equal(20, values["mp_timelimit"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Initial_assignment_rechecks_the_round_and_remaining_roster_after_native_spawn(bool endRound)
    {
        var h = new Harness(3);
        h.Host.SetSide(1, InfectionSide.Infected);
        h.Host.SetSide(3, InfectionSide.Guard);
        h.Host.AfterSpawn = id =>
        {
            if (id != 1) return;
            if (endRound) h.Runtime.NativeRoundEnded(h.Now);
            else
            {
                h.Host.Roster.Remove(3);
                h.Runtime.Disconnected(h.Tick, h.Now, 3);
            }
        };
        h.Open();

        Assert.Equal(1u, Assert.Single(h.Host.Spawns).Id);
        Assert.Equal(!endRound, h.Runtime.TeamsLocked);
        Assert.Equal(endRound ? 0 : 2, h.Host.Loadouts.Count);
        Assert.DoesNotContain(h.Host.Loadouts, entry => entry.Player == 3);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Synchronous_exit_during_spawn_invalidates_queued_work_before_equipment(bool endRound)
    {
        var h = new Harness(3);
        h.Open();
        h.Host.Loadouts.Clear();
        h.Kill(2, 1);
        h.Kill(3, 1);
        h.Host.AfterSpawn = id =>
        {
            if (endRound) h.Runtime.NativeRoundEnded(h.Now);
            else
            {
                h.Runtime.Disconnected(h.Tick, h.Now, 3);
                h.Host.Join(3, InfectionSide.Guard);
                h.Runtime.TeamChanged(3);
            }
        };
        h.Pulse(2.1);
        h.Pulse();
        Assert.Equal(2u, Assert.Single(h.Host.Spawns).Id);
        Assert.DoesNotContain(h.Host.Loadouts, entry => entry.Player == 3);
        if (!endRound) Assert.Equal(InfectionSide.Observer, h.Host.Roster[3].Side);
        h.Runtime.Stop();
        h.Host.AfterSpawn = null;
        h.Host.Join(3, InfectionSide.Infected);
        h.Runtime.Start();
        h.Open();
        Assert.Equal(0, h.Runtime.Kills);
        Assert.Equal(3, h.Runtime.Live().Count);
    }

    [Fact]
    public void Audit_team_correction_between_respawn_and_equipment_preserves_one_loadout_for_same_pawn()
    {
        var h = new Harness(3);
        h.Open();
        h.Kill(2, 1);
        h.Pulse(2.01);
        h.Host.Loadouts.Clear();
        var spawned = h.Host.Roster[2];
        h.Host.SetSide(2, InfectionSide.Guard);
        h.Runtime.TeamChanged(2);
        h.Pulse();
        h.Pulse();

        Assert.Equal(spawned, h.Host.Roster[2]);
        Assert.Equal(new InfectionSpawn(2, spawned.AlivePawn!.Value, InfectionSide.Infected),
            Assert.Single(h.Host.Loadouts));
    }

    [Fact]
    public void Reading_never_consumes_combat_time_and_a_disconnect_does_not_bypass_the_live_quorum()
    {
        var waiting = true;
        var h = new Harness(3, waiting: () => waiting);
        h.Runtime.NativeRoundStarted(h.Tick);
        h.Pulse(30);
        h.Runtime.NativeRoundEnded(h.Now);
        h.Pulse(90);
        Assert.Null(h.Runtime.Round);
        Assert.Empty(h.Host.Loadouts);
        Assert.Equal(0, h.Host.NativeStarts);
        h.Host.Roster.Remove(3);
        waiting = false;
        h.Pulse();
        Assert.Equal(0, h.Host.NativeStarts);
        h.Host.Join(3, InfectionSide.Infected);
        h.Pulse(.3);
        Assert.Equal(1, h.Host.NativeStarts);
        h.Open();
        Assert.Equal(300, h.Runtime.Deadline!.Value - (h.Now - .02), 4);
        waiting = true;
        h.Runtime.NativeRoundEnded(h.Now);
        h.Open();
        Assert.NotNull(h.Runtime.Round);
    }

    [Fact]
    public void All_infected_can_wait_for_respawn_without_ending_the_round_and_respawn_repeats()
    {
        var h = new Harness(players: 3);
        h.Pulse();
        Assert.Equal(1, h.Host.NativeStarts);
        h.Open();
        h.Kill(2, 1);
        h.Kill(3, 1);
        h.Pulse(1);
        Assert.Empty(h.Host.Results);
        Assert.Empty(h.Host.Spawns);
        h.Pulse(1);
        Assert.Equal(2, h.Host.Spawns.Count);
        Assert.Equal(3, h.Host.Loadouts.Count); // gear does not run in the native respawn call
        h.Pulse();
        Assert.Equal(5, h.Host.Loadouts.Count);
        h.Kill(2, 1);
        h.Pulse(2.01);
        Assert.Equal(3, h.Host.Spawns.Count);
        Assert.Equal(3, h.Runtime.Kills);
    }

    [Fact]
    public void Converted_guard_moves_to_T_and_has_only_infected_respawns()
    {
        var h = new Harness(players: 5);
        h.Open();
        Assert.Equal(2, h.Host.Roster.Values.Count(p => p.Side == InfectionSide.Guard));
        h.Host.Spawns.Clear();
        h.Kill(1, 3);
        Assert.Equal(InfectionSide.Infected, h.Runtime.Side(1));
        h.Pulse(.5);
        Assert.Equal(InfectionSide.Infected, h.Host.Roster[1].Side);
        Assert.Empty(h.Host.Spawns);
        h.Pulse(1.51);
        Assert.Equal((1u, InfectionSide.Infected), Assert.Single(h.Host.Spawns));
    }

    [Fact]
    public void A_late_joiner_is_an_observer_while_locked_but_normal_window_changes_define_next_roster()
    {
        var h = new Harness(players: 3);
        h.Open();
        Assert.True(h.Runtime.TeamsLocked);
        h.Host.Join(4, InfectionSide.Infected); // engine or another admin tried to place a late joiner
        h.Runtime.TeamChanged(4);
        h.Host.Roster[5] = new(5, InfectionSide.Observer, null, IsUnassigned: true);
        h.Runtime.TeamChanged(5);
        h.Host.SetSide(2, InfectionSide.Guard); // engine-side change bypassed the jointeam hook
        h.Runtime.TeamChanged(2);
        h.Pulse();
        Assert.Equal(InfectionSide.Observer, h.Host.Roster[4].Side);
        Assert.False(h.Host.Roster[5].IsUnassigned);
        Assert.Equal(InfectionSide.Observer, h.Host.Roster[5].Side);
        Assert.Equal(InfectionSide.Infected, h.Host.Roster[2].Side);
        h.Runtime.NativeRoundEnded(h.Now);
        Assert.False(h.Runtime.TeamsLocked);
        h.Host.SetSide(3, InfectionSide.Observer);
        h.Runtime.TeamChanged(3);
        h.Runtime.NativeRoundStarted(h.Tick);
        Assert.False(h.Runtime.TeamsLocked);
        h.Host.SetSide(4, InfectionSide.Infected);
        h.Runtime.TeamChanged(4);
        h.Pulse();
        Assert.True(h.Runtime.TeamsLocked);
        Assert.Equal(InfectionSide.Observer, h.Runtime.Side(3));
        Assert.Equal(InfectionSide.Infected, h.Runtime.Side(4));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Round_change_or_stop_discards_old_spawn_equipment_and_team_work(bool stop)
    {
        var h = new Harness(players: 3);
        h.Open();
        h.Kill(2, 1);
        h.Runtime.RefreshLoadout(3);
        h.Host.Join(4, InfectionSide.Infected);
        h.Runtime.TeamChanged(4);
        int beforeEquip = h.Host.Loadouts.Count;
        if (stop) h.Runtime.Stop();
        else h.Runtime.NativeRoundEnded(h.Now);
        Assert.False(h.Runtime.TeamsLocked);
        h.Pulse(3);
        Assert.Empty(h.Host.Spawns);
        Assert.Equal(beforeEquip, h.Host.Loadouts.Count);
        Assert.Equal(InfectionSide.Infected, h.Host.Roster[4].Side);
        if (stop) h.Runtime.Start();
        h.Open();
        int spawns = h.Host.Spawns.Count;
        int equipped = h.Host.Loadouts.Count;
        h.Pulse(3);
        Assert.Equal(spawns, h.Host.Spawns.Count);
        Assert.Equal(equipped, h.Host.Loadouts.Count);
        Assert.Empty(h.Host.Results);
        Assert.Equal(0, h.Runtime.Kills);
    }

    [Fact]
    public void Equipment_for_a_replaced_pawn_is_not_delivered()
    {
        var h = new Harness(players: 3);
        h.Runtime.NativeRoundStarted(h.Tick);
        h.Pulse();
        h.Host.Join(2, InfectionSide.Infected); // replacement pawn, not the life that was queued
        h.Pulse();
        Assert.DoesNotContain(h.Host.Loadouts, loadout => loadout.Player == 2);
    }

    [Fact]
    public void Every_credited_kill_shortens_the_shared_deadline_without_shifting_event_start()
    {
        var h = new Harness(3);
        h.Open();
        var token = h.Runtime.Round!.Value.Identity;
        var start = token.StartedAt;
        h.Kill(2, 1);
        Assert.Equal(start + 299.5, h.Runtime.Deadline!.Value, 6);
        Assert.Same(token, h.Runtime.Round.Value.Identity);
        Assert.Equal(start, token.StartedAt);
        h.Pulse(299.5);
        h.Pulse();
        Assert.Equal(InfectionResult.GuardsByTime, Assert.Single(h.Host.Results));
    }

    [Fact]
    public void Settlement_is_sent_once_and_never_runs_the_old_respawn()
    {
        var h = new Harness(players: 3);
        h.Open();
        h.Kill(2, 1);
        h.Kill(1, 3);
        h.Pulse();
        Assert.Equal(InfectionResult.Infected, Assert.Single(h.Host.Results));
        Assert.Equal(InfectionSide.Infected, h.Host.Roster[1].Side);
        h.Pulse(2.1);
        Assert.Single(h.Host.Results);
        Assert.Empty(h.Host.Spawns);
        h.Pulse(6);
        Assert.Equal(1, h.Host.NativeStarts); // recovery after the normal native intermission window
        h.Open();
        Assert.True(h.Runtime.TeamsLocked);
        Assert.Equal(0, h.Runtime.Kills);
    }

    [Fact]
    public void Last_guard_disconnect_voids_the_round_and_cancels_pending_respawns()
    {
        var h = new Harness(players: 3);
        h.Open();
        h.Kill(2, 1);
        h.Host.Roster.Remove(1);
        h.Runtime.Disconnected(h.Tick, h.Now, 1);
        h.Pulse(3);
        Assert.Equal(InfectionResult.Void, Assert.Single(h.Host.Results));
        Assert.False(h.Runtime.TeamsLocked);
        Assert.Empty(h.Host.Spawns);
    }

    [Fact]
    public void Native_Molotov_damage_is_verified_and_restored_without_touching_other_CVars()
    {
        var values = InfectionSettings.Definitions.ToDictionary(d => d.Name,
            d => decimal.Parse(d.DefaultValue, System.Globalization.CultureInfo.InvariantCulture));
        values["inferno_damage"] = 37.5m; // Restore the snapshot, not the stock 40.
        values["inferno_damage_ct"] = 41.5m;
        values["sv_cheats"] = 0m;
        var before = values.ToArray();
        var writes = new List<string>();
        var settings = new InfectionSettings(name => new(() => values[name], value =>
        {
            writes.Add(name);
            values[name] = value;
        }));

        Assert.Contains("inferno_damage", Assert.Throws<InvalidOperationException>(settings.Verify).Message);
        settings.Apply();
        settings.Verify();
        Assert.Equal(20m, values["inferno_damage"]);
        settings.Restore();
        Assert.Equal(new[] { "inferno_damage", "inferno_damage" }, writes);
        Assert.Equal(before, values.ToArray());
    }

    [Fact]
    public void Partial_CVar_write_rolls_back_and_stop_does_not_overwrite_a_later_owner()
    {
        var values = InfectionSettings.Definitions.ToDictionary(d => d.Name, _ => 7m);
        var writes = new List<string>();
        bool throwOnce = true;
        var settings = new InfectionSettings(name => new(() => values[name], v =>
        {
            writes.Add(name);
            values[name] = v;
            if (name == "mp_give_player_c4" && throwOnce)
            {
                throwOnce = false;
                throw new InvalidOperationException("failed after write");
            }
        }));
        Assert.Throws<InvalidOperationException>(settings.Apply);
        settings.Restore();
        Assert.All(values.Values, value => Assert.Equal(7, value));
        Assert.Equal(new[] { "mp_ignore_round_win_conditions", "mp_give_player_c4", "mp_give_player_c4",
            "mp_ignore_round_win_conditions" }, writes);
        settings.Apply();
        settings.Verify();
        values["mp_timelimit"] = 20;
        settings.Restore();
        Assert.Equal(20m, values["mp_timelimit"]);
        Assert.Equal(7m, values["mp_give_player_c4"]);
        Assert.Equal(7m, values["mp_ignore_round_win_conditions"]);
    }
}
