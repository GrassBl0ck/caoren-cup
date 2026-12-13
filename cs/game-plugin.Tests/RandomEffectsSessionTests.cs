using CaorenCup.Contracts;
using CaorenCup.Gamemodes.Random;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class RandomEffectsSessionTests
{
    private static readonly VisualPlayer Owner = new(2, 1002, 2002);
    private readonly List<VisualEffect> _events = [];
    private readonly RandomVisualSession _session;

    public RandomEffectsSessionTests()
    {
        _session = new(effect =>
        {
            _events.Add(effect);
            return true;
        });
        _session.Reset(42);
    }

    [Theory]
    [InlineData("black_hole", "vortex", 40, 39)]
    [InlineData("root_bomb", "root", .5f, .75f)]
    [InlineData("gun_bleed", "bleed", 10, 15)]
    [InlineData("knife_accel", "speed", 5, 8)]
    [InlineData("smoke_haste", "speed", float.MaxValue, 4)]
    public void Refresh_replaces_the_deadline_and_expiry_is_idempotent(string key, string state, float first, float next)
    {
        _session.Track(Owner.Pawn, key, state, first, Owner);
        _session.Track(Owner.Pawn, key, state, first, Owner);
        _session.Track(Owner.Pawn, key, state, next, Owner);
        _session.Expire(next - .01f);
        Assert.Equal(2, _events.Count);
        _session.Expire(next);
        _session.End(Owner.Pawn, key);
        Assert.Equal([VisualPhase.Start, VisualPhase.Refresh, VisualPhase.End], _events.Select(e => e.Phase));
        Assert.Single(_events.Select(e => e.Instance).Distinct());
        Assert.Equal(next, _events.Last().ExpiresAt);
        Assert.All(_events, e => Assert.Equal(Owner, e.Player));
    }

    [Theory]
    [InlineData("death_insurance", "shield")]
    [InlineData("root_bomb", "root")]
    [InlineData("black_hole", "vortex")]
    public void Death_ends_private_world_and_hud_without_cancelling_other_players(string key, string state)
    {
        var other = new VisualPlayer(3, 1003, 2003);
        _session.Track(Owner.Pawn, key, state, 5, Owner);
        _session.Track(Owner.Pawn, key, state, 5, Owner, VisualChannel.World);
        _session.Track(other.Pawn, key, state, 5, other);
        _session.ClearPlayer(Owner.Controller);
        Assert.Equal(5, _events.Count);
        Assert.All(_events.Skip(3), e =>
        {
            Assert.Equal(VisualPhase.End, e.Phase);
            Assert.Equal(Owner, e.Player);
            Assert.False(e.PublicWorld);
        });
        Assert.Equal(Owner.Pawn, _events[1].Entity);
        _session.Expire(5);
        Assert.Equal(other, _events.Last().Player);
    }

    [Fact]
    public void Public_smoke_follows_the_full_handle_and_stops_on_removal()
    {
        const string key = "toxic_smoke", state = "smoke";
        const uint raw = 700;
        const uint reused = raw + 32768;
        _session.Track(raw, key, state, 10, null, VisualChannel.World);
        _session.Track(reused, key, state, 10, null, VisualChannel.World);
        _session.Forget(raw);
        Assert.Equal(3, _events.Count);
        Assert.All(_events, e =>
        {
            Assert.Equal(VisualAudience.Scene, e.Audience);
            Assert.True(e.PublicWorld);
            Assert.Null(e.Player);
            Assert.Null(e.Position);
        });
        Assert.Equal(_events[0].Instance, _events[2].Instance);
        Assert.Equal(VisualPhase.End, _events[2].Phase);
        Assert.Equal(raw, _events[2].Entity);
        _session.Expire(10);
        Assert.Equal(reused, _events[3].Entity);
    }

    [Fact]
    public void Attacker_pulse_fails_closed_and_contains_no_target_or_position()
    {
        _session.Pulse("head_only", "blocked", 1, Owner, VisualAudience.Attacker);
        Assert.Empty(_events);
        _session.Pulse("head_only", "blocked", 1, Owner, VisualAudience.Attacker, visibilityConfirmed: true);
        var item = Assert.Single(_events);
        Assert.Equal(Owner, item.Player);
        Assert.Null(item.Position);
        Assert.Equal(0u, item.Entity);
        Assert.True(item.VisibilityConfirmed);
    }

    [Fact]
    public void Waiting_has_no_position_and_does_not_follow_a_reused_slot()
    {
        var waiting = Owner with { Pawn = 0 };
        _session.Track(Owner.Controller, ReferenceBuffs.Respawn, "wait", 3, waiting);
        _session.ClearPlayer(Owner.Controller);
        _session.Expire(3);
        Assert.Equal(2, _events.Count);
        Assert.All(_events, e =>
        {
            Assert.Equal(VisualAudience.Self, e.Audience);
            Assert.Equal(waiting, e.Player);
            Assert.Null(e.Position);
            Assert.Equal(0u, e.Entity);
        });
        Assert.Equal(VisualPhase.End, _events[1].Phase);
    }

    [Fact]
    public void Old_round_stops_publishing_and_reactivation_allocates_a_new_instance()
    {
        _session.Track(Owner.Pawn, ReferenceBuffs.Shadow, "hidden", 4, Owner);
        _session.Reset(0);
        _session.Track(Owner.Pawn, ReferenceBuffs.Shadow, "hidden", 6, Owner);
        _session.Pulse(ReferenceBuffs.Shadow, "reveal", 2, Owner, VisualAudience.Self);
        _session.Reset(43);
        _session.Expire(50);
        _session.Track(Owner.Pawn, ReferenceBuffs.Shadow, "hidden", 10, Owner, level: 3);
        Assert.Equal(2, _events.Count);
        Assert.NotEqual(_events[0].Instance, _events[1].Instance);
        Assert.Equal(43, _events[1].Round);
        Assert.Equal(3, _events[1].Level);
        Assert.All(_events, e => Assert.Equal(VisualAudience.Self, e.Audience));
    }

    [Theory]
    [InlineData("combat_overdrive", "overdrive", "weak")]
    [InlineData("earth_wall", "preview", "invalid")]
    public void Changing_phase_is_not_a_second_icon(string key, string from, string to)
    {
        _session.Track(Owner.Pawn, key, from, 8, Owner, level: 2);
        _session.Track(Owner.Pawn, key, to, 13, Owner, level: 2);
        Assert.Equal(VisualPhase.Refresh, _events[1].Phase);
        Assert.Equal(to, _events[1].State);
        Assert.Equal(_events[0].Instance, _events[1].Instance);
    }

    [Fact]
    public void Wall_preview_samples_keep_their_own_height_and_clear_together()
    {
        const string key = ReferenceBuffs.EarthWall;
        for (var i = 0; i < 3; i++)
            _session.Track(Owner.Pawn, key, "preview", 8, Owner, VisualChannel.World,
                position: new(112, 32 * (i - 1), 4 * i), part: i);
        Assert.Equal(3, _events.Select(e => e.Instance).Distinct().Count());
        Assert.All(_events, e => Assert.False(e.PublicWorld));
        _session.Track(Owner.Pawn, key, "preview", 8, Owner, VisualChannel.World,
            position: new(112, 32, 7), part: 2);
        Assert.Equal(VisualPhase.Refresh, _events[3].Phase);
        Assert.Equal(_events[2].Instance, _events[3].Instance);
        _session.End(Owner.Pawn, key);
        _session.Expire(9);
        Assert.Equal(_events.Take(3).Select(e => e.Instance), _events.Skip(4).Select(e => e.Instance));
        Assert.All(_events.Skip(4), e => Assert.Equal(VisualPhase.End, e.Phase));
    }

    [Fact]
    public void Preview_cancellation_does_not_remove_the_invalid_position_hint()
    {
        const string key = ReferenceBuffs.EarthWall;
        _session.Track(Owner.Pawn, key, "preview", 8, Owner, VisualChannel.World, position: new(1, 2, 3));
        _session.Track(Owner.Pawn, key, "preview", 8, Owner, VisualChannel.World, position: new(10, 2, 3));
        _session.End(Owner.Pawn, key, VisualChannel.World);
        _session.Track(Owner.Pawn, key, "invalid", 8, Owner);
        Assert.Equal(VisualPhase.Refresh, _events[1].Phase);
        Assert.Equal(new VisualPoint(10, 2, 3), _events[1].Position);
        Assert.Equal(VisualPhase.End, _events[2].Phase);
        Assert.Equal("invalid", _events[3].State);
        Assert.All(_events, e => Assert.False(e.PublicWorld));
    }
}
