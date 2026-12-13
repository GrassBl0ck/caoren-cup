using CaorenCup.Contracts;
using CaorenCup.Features;
using CaorenCup.Gamemodes.Chaos;
using Xunit;

namespace CaorenCup.Tests;

public sealed class ChaosEffectsTests
{
    private static readonly ChaosPool Pool = ChaosPool.Read(Path.Combine(AppContext.BaseDirectory, "chaos-pool.json"));
    private static ChaosRule Rule(string id) => Pool.Rules.Single(r => r.Enabled && r.Id == id);
    private static readonly VisualPlayer Viewer = new(2, 102, 203);
    private readonly List<VisualEffect> _events = [];
    private float _now;
    private ChaosVisualRound Session() => new(11, () => _now, () => [Viewer], _events.Add);

    [Fact]
    public void Only_H11_selects_the_temporary_medic_and_keeps_the_existing_scale()
    {
        var effect = Rule("H11").Effects.Single();
        Assert.Equal("friendly:H11", effect.ServiceKey("H11"));
        Assert.Equal("friendly", effect.ServiceKey("custom"));
        Assert.Equal("jump", new ChaosEffect { Kind = "jump" }.ServiceKey("H11"));
        Assert.Equal(-0.4m, effect.Values["scale"]);
        Assert.Equal(-12f, FriendlyFireFeature.ScaledDamage(9.9f, "weapon_ak47", (float)effect.Values["scale"]), 3);
        Assert.Equal(10f, FriendlyFireFeature.ScaledDamage(8.5f, "hegrenade", 1), 3);
        Assert.Equal(5f, FriendlyFireFeature.ScaledDamage(4, "knife", 0.5f), 3);
    }

    [Fact]
    public void Medic_requires_two_distinct_players_on_the_same_playing_team()
    {
        var player = new FriendlyFireFeature.MedicTarget(111, 211, 2);
        Assert.True(player.IsTeammate(new(112, 212, 2)));
        Assert.False(player.IsTeammate(new(112, 212, 3)));
        Assert.False(player.IsTeammate(player));
        Assert.False(player.IsTeammate(new(111, 212, 2)));
        Assert.False(player.IsTeammate(new(112, 211, 2)));
        Assert.False((player with { Team = 1 }).IsTeammate(new(112, 212, 1)));
    }

    [Fact]
    public void Medic_applies_only_missing_health_and_never_reduces_overheal()
    {
        var rule = new FriendlyFireSettings { Enabled = true, Multiplier = -0.4f };
        var target = new FriendlyFireFeature.MedicTarget(111, 211, 3);
        var heal = new FriendlyFireFeature.MedicHeal(target, rule, 7, 12);
        Assert.Equal(62, heal.HealthAfter(target, rule, 7, 50, 100));
        Assert.Equal(80, heal.HealthAfter(target, rule, 7, 78, 80));
        Assert.Equal(100, heal.HealthAfter(target, rule, 7, 100, 100));
        Assert.Equal(125, heal.HealthAfter(target, rule, 7, 125, 100));
        Assert.Equal(0, heal.HealthAfter(target, rule, 7, 0, 100));
    }

    [Fact]
    public void Pending_medic_heal_does_not_follow_respawn_reconnect_team_change_or_rule_replacement()
    {
        var target = new FriendlyFireFeature.MedicTarget(111, 211, 3);
        var rule = new FriendlyFireSettings { Enabled = true, Multiplier = -0.4f };
        var heal = new FriendlyFireFeature.MedicHeal(target, rule, 7, 12);
        Assert.Equal(50, heal.HealthAfter(target with { Life = 212 }, rule, 7, 50, 100));
        Assert.Equal(50, heal.HealthAfter(target with { Controller = 112 }, rule, 7, 50, 100));
        Assert.Equal(50, heal.HealthAfter(target with { Team = 2 }, rule, 7, 50, 100));
        Assert.Equal(50, heal.HealthAfter(target, rule, 8, 50, 100));
        Assert.Equal(50, heal.HealthAfter(target, null, 7, 50, 100));
        var other = new FriendlyFireSettings { Enabled = true, Multiplier = -0.4f };
        Assert.Equal(50, heal.HealthAfter(target, other, 7, 50, 100));
        rule.Enabled = false;
        Assert.Equal(50, heal.HealthAfter(target, rule, 7, 50, 100));
    }

    [Fact]
    public void Coincident_smokes_keep_separate_serials_and_old_round_callbacks_expire()
    {
        Assert.True(SmokeFeature.SameSmoke(101, 101, 7, 7));
        Assert.False(SmokeFeature.SameSmoke(102, 101, 7, 7));
        Assert.False(SmokeFeature.SameSmoke(101, 101 + 32768, 7, 7));
        Assert.False(SmokeFeature.SameSmoke(101, 101, 7, 8));
        Assert.False(SmokeFeature.SameSmoke(0, 0, 7, 7));
    }

    [Fact]
    public void Warnings_announce_the_settling_pulse_but_the_incoming_gravity_phase()
    {
        var hp = Rule("H18");
        Assert.Equal("扣 15 HP", ChaosVisualRound.Warning(hp, 0));
        Assert.Equal("回 15 HP", ChaosVisualRound.Warning(hp, 1));
        foreach (var key in new[] { "M24", "W18", "T08" })
        {
            var rule = Rule(key);
            Assert.Equal(rule.Cycle[1].Label, ChaosVisualRound.Warning(rule, 0));
            Assert.Equal(rule.Cycle[0].Label, ChaosVisualRound.Warning(rule, 1));
        }
    }

    [Fact]
    public void Unscored_end_restarts_the_same_group_once_without_a_second_draw()
    {
        var rotation = new ChaosRotation();
        Assert.True(rotation.NewRound(1, 2, out var replace));
        Assert.True(replace);
        Assert.False(rotation.NewRound(1, 2, out _));
        rotation.RoundEnded();
        Assert.True(rotation.NewRound(1, 2, out replace));
        Assert.False(replace);
        Assert.False(rotation.NewRound(1, 2, out _));
        rotation.RoundEnded();
        Assert.True(rotation.NewRound(2, 2, out replace));
        Assert.False(replace);
        Assert.False(rotation.NewRound(2, 2, out _));
        Assert.True(rotation.NewRound(3, 2, out replace));
        Assert.True(replace);
    }

    [Fact]
    public void Legal_pair_uses_actual_elapsed_payload_and_independent_clocks_after_reveal()
    {
        var group = Pool.Draw(7, new HashSet<string>(), r => r.Id is "H18" or "M24", new Random(1))!;
        Assert.Equal(2, group.Count);
        var session = Session();
        session.Configure(group);
        var hp = Rule("H18");
        var gravity = Rule("M24");
        session.Stage(hp, 0, hp.Cycle[0].Seconds);
        session.Stage(gravity, 0, gravity.Cycle[0].Seconds);
        session.ShowClocks(Viewer);
        Assert.Empty(_events);
        _now = 2;
        session.Reveal();
        session.Reveal();
        Assert.Equal(2, _events.Count);
        var first = Assert.Single(_events, e => e.Key == "H18");
        Assert.Equal(("next_damage", -15f, 8f), (first.State, first.Value, first.ExpiresAt));
        Assert.Contains(_events, e => e.Key == "M24" && e.Value == 520 && e.ExpiresAt == 6);
        _now = 6;
        session.Stage(gravity, 1, 12);
        Assert.Equal(1040, _events.Last().Value);
        _now = 8;
        session.Stage(hp, 1, 16);
        var second = _events.Last();
        Assert.Equal(("next_heal", 15f, 16f), (second.State, second.Value, second.ExpiresAt));
        Assert.NotEqual(first.Instance, second.Instance);
        Assert.All(_events, e => Assert.True(e.Phase == VisualPhase.Start && e.Player == Viewer));
        _now = 16;
        session.Stage(hp, 0, 24);
        Assert.Equal("next_damage", _events.Last().State);
        Assert.NotEqual(first.Instance, _events.Last().Instance);
    }

    [Theory]
    [InlineData("W18", 60, 160, 5, 5)]
    [InlineData("T08", 0, 1, 8, 2)]
    public void Late_reveal_never_restarts_stage_or_displays_stale_phase(string id, float first,
        float second, int seconds, int nextSeconds)
    {
        var session = Session();
        var rule = Rule(id);
        session.Stage(rule, 0, rule.Cycle[0].Seconds);
        _now = seconds;
        session.Stage(rule, 1, _now + rule.Cycle[1].Seconds);
        Assert.Empty(_events);
        session.Reveal();
        var active = Assert.Single(_events);
        Assert.Equal((second, 2, _now + nextSeconds), (active.Value, active.Level, active.ExpiresAt));
        _now += nextSeconds;
        session.Stage(rule, 0, _now + rule.Cycle[0].Seconds);
        Assert.Equal((first, 1, _now + seconds), (_events.Last().Value, _events.Last().Level, _events.Last().ExpiresAt));
    }

    [Fact]
    public void Abort_map_end_and_old_generation_cannot_republish_on_kept_group()
    {
        var old = Session();
        old.Configure([Rule("W05")]);
        old.Reveal();
        old.Close();
        old.Close();
        old.ShowClocks(Viewer);
        old.Stage(Rule("M24"), 1, 20);
        Assert.Single(_events);
        Assert.Null(ChaosVisualRound.Begin([], true));
        var next = new ChaosVisualRound(12, () => _now, () => [Viewer], _events.Add);
        next.Configure([Rule("W05")]);
        next.Reveal();
        next.Accept(_events.First());
        next.Accept(_events.First() with { Mode = "random", Round = 12 });
        Assert.Equal(2, _events.Count);
        Assert.Equal(12, _events.Last().Round);
        Assert.Equal("head_only", _events.Last().State);
    }

    [Theory]
    [InlineData("W05", "head_only")]
    [InlineData("W06", "legs_only")]
    [InlineData("W16", "body")]
    public void Hit_rules_are_private_and_only_replayed_to_current_life(string id, string state)
    {
        var session = Session();
        session.Configure([Rule(id)]);
        Assert.Empty(_events);
        session.Reveal();
        var first = Assert.Single(_events);
        Assert.Equal((state, VisualAudience.Self, VisualChannel.Hud), (first.State, first.Audience, first.Channel));
        Assert.False(first.VisibilityConfirmed);
        var respawn = Viewer with { Pawn = 555 };
        session.ShowClocks(respawn);
        Assert.Equal(first with { Phase = VisualPhase.End }, _events[1]);
        Assert.Equal(respawn, _events.Last().Player);
        Assert.Null(_events.Last().Position);
    }

    [Theory]
    [InlineData("H05", "lastlife", .65f)]
    [InlineData("H14", "lastlife", .8f)]
    [InlineData("E07", "shot", 2.59f)]
    public void Shield_keeps_original_expiry_and_cancels_both_channels(string key, string kind, float seconds)
    {
        var session = Session();
        var source = new TemporaryVisuals(11, ChaosVisualRound.Sources([Rule(key)]), session.Accept);
        Assert.Equal(key, source.Rule(kind));
        var duration = kind == "shot" ? ClassicHealthShots.Duration(ClassicShotKind.Immune)
            : (float)Rule(key).Effects.Single().Values["seconds"];
        var shield = source.Begin(key, Viewer, "shield", duration, 0, true);
        Assert.Empty(_events);
        _now = .1f;
        session.Reveal();
        Assert.Equal(2, _events.Count);
        Assert.Contains(_events, e => e.Channel == VisualChannel.World && e.Entity == Viewer.Pawn && !e.PublicWorld);
        Assert.All(_events, e => Assert.True(e.ExpiresAt == seconds && e.Critical && e.Player == Viewer));
        source.End(shield, true);
        Assert.Equal(2, _events.Count(e => e.Phase == VisualPhase.End && e.Instance == shield.Instance));
    }

    [Fact]
    public void No_wait_position_and_no_late_success_or_hit_on_cancel()
    {
        var session = Session();
        var source = new TemporaryVisuals(11, ChaosVisualRound.Sources([Rule("H07")]), session.Accept);
        Assert.Equal("H07", source.Rule("revive"));
        var waiting = source.Begin("H07", Viewer, "wait", 2, 0, false);
        Assert.Equal(0u, waiting.Player!.Value.Pawn);
        Assert.Equal(VisualAudience.Self, waiting.Audience);
        Assert.Null(waiting.Position);
        source.End(waiting);
        session.Accept(waiting with { Phase = VisualPhase.Pulse, State = "revive" });
        source.Begin("H07", Viewer, "wait", 1, 0, false);
        _now = 1;
        session.Reveal();
        Assert.Empty(_events);
    }

    [Fact]
    public void Gravity_keeps_actual_classic_tick_including_both_zero_crossings_and_endpoint_dwells()
    {
        Assert.Equal("M20", ChaosVisualRound.Sources([Rule("M20")])["classic"]);
        var session = Session();
        session.Reveal();
        var visuals = new TemporaryVisuals(11, ChaosVisualRound.Sources([Rule("M20")]), session.Accept);
        for (var i = 0; i < 36; i++)
        {
            int tick = i * 600 + 599;
            var (phase, left) = ClassicScopedPresets.WaveClock(tick);
            Assert.Equal((i + 1, 1), (phase, left));
            _now = tick / 64f;
            visuals.Clock("classic", "gravity", _now + left / 64f, ClassicPresetRules.WaveGravity(tick), phase);
        }
        Assert.Equal(36, _events.Count);
        Assert.Equal(new float[] { 100, 0, -100 }, _events.Skip(8).Take(3).Select(e => e.Value));
        Assert.Equal(new float[] { -100, 0, 100 }, _events.Skip(26).Take(3).Select(e => e.Value));
        Assert.Equal((1, 600), ClassicScopedPresets.WaveClock(36 * 600));
    }

    [Fact]
    public void Ramp_counts_applied_intervals_not_time_since_reveal()
    {
        Assert.Equal("H08", ChaosVisualRound.Sources([Rule("H08")])["ramp"]);
        Assert.Equal(0, IncDmgFeature.Intervals(4.99f));
        Assert.Equal(1, IncDmgFeature.Intervals(5));
        Assert.Equal(12, IncDmgFeature.Intervals(60));
    }

    [Fact]
    public void Knock_up_is_not_a_horizontal_push_and_medic_settlement_needs_no_observer()
    {
        Assert.Equal("M18", ChaosVisualRound.Sources([Rule("M18")])["pop"]);
        foreach (var id in new[] { "H11", "G05", "H10", "H12", "M01", "M09", "M15", "M16", "M17", "M19" })
            Assert.Empty(ChaosVisualRound.Sources([Rule(id)]));
        Assert.Equal("friendly:H11", Rule("H11").Effects.Single().ServiceKey("H11"));
    }

    [Theory]
    [InlineData("W07", "aura", "minimum", 6)]
    [InlineData("H06", "death", "radius", 160)]
    [InlineData("H15", "death", "radius", 90)]
    [InlineData("T01", "esp", "range", 650)]
    [InlineData("T07", "esp", "range", 300)]
    [InlineData("T09", "esp", "range", 150)]
    [InlineData("T10", "esp", "range", 450)]
    [InlineData("T11", "esp", "range", 600)]
    [InlineData("T12", "esp", "range", 1200)]
    public void Legacy_visuals_keep_parameters_without_parallel_sender(string id, string kind, string field, int value)
    {
        var rule = Rule(id);
        var effect = Assert.Single(rule.Effects);
        Assert.Equal(kind, effect.Kind);
        Assert.Equal(value, effect.Values[field]);
        if (kind == "esp") Assert.Equal(id == "T01" ? 1 : 0, effect.Values["aim"]);
        Assert.Empty(ChaosVisualRound.Sources([rule]));
        var session = Session();
        session.Configure([rule]);
        session.Reveal();
        Assert.Empty(_events);
    }
}
