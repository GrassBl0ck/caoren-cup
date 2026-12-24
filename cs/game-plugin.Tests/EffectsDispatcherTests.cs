using CaorenCup.Contracts;
using CaorenCup.Effects;
using Xunit;
using Xunit.Abstractions;

namespace CaorenCup.GamePlugin.Tests;

[CollectionDefinition("Effects capability", DisableParallelization = true)]
public class EffectsCapabilityCollection;

// Uses the production dispatcher, but records the engine boundary without creating native entities.
internal sealed class EffectsRecorder : IEffectsWorld
{
    internal readonly Dictionary<uint, (VisualEffect Effect, string Asset)> Live = [];
    internal readonly List<VisualEffect> Created = [];
    internal readonly List<uint> Removed = [];
    internal readonly List<VisualEffect> Events = [];

    // Bind to either mode's emission callback; use the same recorder for HUD and scene assertions.
    internal bool Record(VisualEffect item)
    {
        Events.Add(item);
        return true;
    }

    internal int CreationAttempts;
    internal bool MissingAnchor;
    internal bool Throw;

    public uint Create(VisualEffect effect, string asset)
    {
        CreationAttempts++;
        if (Throw) throw new InvalidOperationException();
        Created.Add(effect);
        uint id = (uint)Created.Count;
        Live.Add(id, (effect, asset));
        return id;
    }

    public bool Update(uint handle, VisualEffect effect)
    {
        if (MissingAnchor) return false;
        Live[handle] = (effect, Live[handle].Asset);
        return true;
    }

    public void Remove(uint handle)
    {
        if (Live.Remove(handle)) Removed.Add(handle);
    }
}

[Collection("Effects capability")]
public sealed class EffectsDispatcherTests
{
    private static readonly VisualPlayer Owner = new(1, 101, 201);
    private static readonly VisualPlayer Friend = new(2, 102, 202);
    private static readonly VisualPlayer Enemy = new(3, 103, 203);
    private readonly Dictionary<int, Participant> _players = new()
    {
        [1] = new(Owner, 2, true),
        [2] = new(Friend, 2, true),
        [3] = new(Enemy, 3, true)
    };

    private readonly EffectsRecorder _world = new();
    private readonly List<int> _changed = [];
    private readonly EffectsDispatcher _service;
    private readonly VisualEffect _hud;
    private readonly VisualEffect _scene;
    private readonly ITestOutputHelper _output;
    private float _now = 10;

    public EffectsDispatcherTests(ITestOutputHelper output)
    {
        _output = output;
        _service = new(() => _now, slot => _players.TryGetValue(slot, out var p) ? p : null, _world, _changed.Add);
        _hud = new("random", _service.BeginRound("random"), "death_insurance", "shield", "a",
            VisualPhase.Start, VisualAudience.Self, 10.5f, Owner);
        _scene = _hud with { Channel = VisualChannel.World, Audience = VisualAudience.Scene, Entity = Owner.Pawn };
    }

    [Fact]
    public void Missing_plugin_and_subscriber_failures_never_block_settlement()
    {
        Assert.Null(CaorenCupVisualEffects.TryGet());
        Assert.False(CaorenCupVisualEffects.Emit(_hud));
        Assert.Empty(CaorenCupVisualEffects.Snapshot(Owner));
        Assert.Equal(0, CaorenCupVisualEffects.BeginRound("random"));
        var events = new List<int>();
        static void Broken(int slot) => throw new InvalidOperationException();
        CaorenCupVisualEffects.HudChanged += Broken;
        CaorenCupVisualEffects.HudChanged += events.Add;
        try
        {
            CaorenCupVisualEffects.Publish(_service);
            Assert.True(CaorenCupVisualEffects.Emit(_hud));
            Assert.Equal(_hud, Assert.Single(CaorenCupVisualEffects.Snapshot(Owner)));
            CaorenCupVisualEffects.NotifyHudChanged(1);
            Assert.Equal(1, Assert.Single(events));
        }
        finally
        {
            CaorenCupVisualEffects.HudChanged -= Broken;
            CaorenCupVisualEffects.HudChanged -= events.Add;
            CaorenCupVisualEffects.Withdraw(_service);
        }
        Assert.Empty(CaorenCupVisualEffects.Snapshot(Owner));
    }

    [Fact]
    public void Recorded_events_replay_independent_hud_and_world_lifetimes()
    {
        _world.Record(_hud);
        _world.Record(_scene);
        _world.Record(_scene with { Phase = VisualPhase.End });
        Assert.All(_world.Events, effect => Assert.True(_service.Emit(effect)));
        Assert.Empty(_world.Live);
        Assert.Equal(_hud, Assert.Single(_service.Snapshot(Owner)));
        Assert.True(_service.Emit(_hud with { Phase = VisualPhase.End }));
        Assert.Empty(_service.Snapshot(Owner));
    }

    [Fact]
    public void Refresh_reuses_entity_and_shortens_real_expiry_without_waiting_for_slow_hud()
    {
        Assert.True(_service.Emit(_scene));
        Assert.True(_service.Emit(_scene));
        Assert.True(_service.Emit(_hud));
        Assert.True(_service.Emit(_scene with { Phase = VisualPhase.Refresh, ExpiresAt = 10.125f }));
        Assert.True(_service.Emit(_hud with { Phase = VisualPhase.Refresh, ExpiresAt = 10.125f }));
        Assert.Single(_world.Created);
        _now = 10.125f;
        Assert.Empty(_service.Snapshot(Owner));
        _service.Tick();
        Assert.Empty(_world.Live);
        Assert.Single(_world.Removed);
        Assert.Equal([1, 1, 1], _changed);
        Assert.False(_service.Emit(_scene with { Phase = VisualPhase.Refresh }));
    }

    [Fact]
    public void Old_mode_round_callbacks_and_delayed_start_after_end_are_ignored()
    {
        Assert.True(_service.Emit(_scene));
        var next = _service.BeginRound("chaos");
        Assert.Single(_world.Removed);
        Assert.Equal(0, _service.CurrentRound("random"));
        Assert.False(_service.Emit(_hud));
        var shield = _scene with { Mode = "chaos", Round = next, Key = "H05" };
        Assert.True(_service.Emit(shield));
        Assert.Equal("shield", Assert.Single(_world.Live.Values).Asset);
        _service.EndRound("chaos", _hud.Round);
        Assert.Single(_world.Live);
        Assert.True(_service.Emit(shield with { Phase = VisualPhase.End }));
        Assert.False(_service.Emit(shield));
        Assert.False(_service.Emit(shield with { Phase = VisualPhase.Refresh }));
        Assert.True(_service.Emit(shield with { Instance = "new" }));
        _service.Reset();
        _service.Reset();
        Assert.Empty(_world.Live);
        Assert.Equal(3, _world.Removed.Count);
        Assert.False(_service.Emit(shield));
    }

    [Fact]
    public void Chaos_clocks_switch_instances_across_natural_expiry_and_explicit_cancellation()
    {
        var round = _service.BeginRound("chaos");
        var clock = _hud with { Mode = "chaos", Round = round, Key = "H18", Instance = "clock:1", State = "next_heal" };
        Assert.True(_service.Emit(clock));
        _now = 10.6f;
        _service.Tick();
        Assert.Empty(_service.Snapshot(Owner));
        Assert.False(_service.Emit(clock with { Phase = VisualPhase.Refresh, ExpiresAt = 12 }));
        var next = clock with { State = "next_damage", Instance = "clock:2", ExpiresAt = 12 };
        Assert.True(_service.Emit(next));
        Assert.Equal("next_damage", Assert.Single(_service.Snapshot(Owner)).State);
        Assert.True(_service.Emit(next with { Phase = VisualPhase.End }));
        Assert.False(_service.Emit(next));
    }

    [Theory]
    [InlineData(101u, 301u, 2, true)]
    [InlineData(333u, 201u, 2, true)]
    [InlineData(101u, 201u, 3, true)]
    [InlineData(101u, 201u, 2, false)]
    public void Reconnect_respawn_team_change_or_death_revoke_before_next_tick(uint controller, uint pawn, int team, bool alive)
    {
        Assert.True(_service.Emit(_scene));
        Assert.True(_service.Emit(_hud));
        var permissions = new Dictionary<uint, Permission>();
        _service.CollectPermissions(permissions);
        var access = Assert.Single(permissions.Values);
        Assert.True(access.Allows(_players[1]));
        Assert.False(access.Allows(_players[2]));
        Assert.False(access.Allows(_players[3]));
        var replacement = new VisualPlayer(1, controller, pawn);
        _players[1] = new(replacement, team, alive);
        _service.CollectPermissions(permissions);
        Assert.Empty(permissions);
        Assert.Empty(_service.Snapshot(replacement));
        Assert.Empty(_service.Snapshot(Owner));
        _service.Tick();
        Assert.Empty(_world.Live);
        Assert.False(_service.Emit(_hud with { Phase = VisualPhase.Refresh }));
    }

    [Theory]
    [InlineData("random", "primary", "surge")]
    [InlineData("random", "primary", "jet")]
    [InlineData("random", "primary", "drain")]
    [InlineData("random", "primary", "ram")]
    [InlineData("random", "primary", "shield")]
    [InlineData("random", "black_hole", "vortex")]
    [InlineData("random", "root_bomb", "root")]
    [InlineData("random", "death_insurance", "shield")]
    [InlineData("chaos", "H05", "shield")]
    [InlineData("chaos", "H14", "shield")]
    [InlineData("chaos", "E07", "shield")]
    public void Anchored_cues_require_fresh_sight_and_never_share_the_personal_HUD(
        string mode, string key, string state)
    {
        var e = _scene with { Mode = mode, Round = _service.BeginRound(mode), Key = key, State = state };
        Assert.True(_service.Emit(e));
        var permissions = new Dictionary<uint, Permission>();
        _service.CollectPermissions(permissions);
        var cue = Assert.Single(permissions.Values);
        Assert.True(cue.Allows(_players[1]));
        Assert.False(cue.Allows(_players[3]));
        Assert.True(cue.Allows(_players[3], sightConfirmed: true));
        Assert.False(cue.Allows(_players[3] with { Alive = false }, sightConfirmed: true));
        Assert.False(cue.Allows(_players[3] with { Team = 1 }, sightConfirmed: true));
        Assert.Empty(_service.Snapshot(Enemy));
        Assert.False(Permission.NeedsSight(e with { Entity = Enemy.Pawn }));
        Assert.False(Permission.NeedsSight(e with { Position = new(1, 2, 3) }));
        Assert.False(Permission.NeedsSight(e with { Channel = VisualChannel.Hud }));
        Assert.False(Permission.NeedsSight(e with { Key = "shadow_cloak" }));
        Assert.False(Permission.NeedsSight(e with { Key = "earth_wall", State = "preview" }));
    }

    [Fact]
    public void Wait_survives_pre_death_ordering_only_for_same_dead_controller()
    {
        Assert.True(_service.Emit(_scene));
        var wait = _hud with { Player = Owner with { Pawn = 0 }, Key = "death_return", State = "wait" };
        Assert.True(_service.Emit(wait));
        Assert.Empty(_service.Snapshot(Owner));
        _service.Died(1);
        Assert.Empty(_world.Live);
        _players[1] = new(Owner, 2, false);
        _service.Tick();
        Assert.Equal(wait, Assert.Single(_service.Snapshot(Owner)));
        Assert.Empty(_service.Snapshot(Friend));
        _players[1] = new(Owner with { Pawn = 401 }, 2, true);
        _service.Tick();
        Assert.Empty(_service.Snapshot(_players[1].Id));
        Assert.False(_service.Emit(wait with { Audience = VisualAudience.Team }));
    }

    [Fact]
    public void Team_permissions_follow_viewers_and_remove_disconnected_owner()
    {
        Assert.True(_service.Emit(_hud with { Audience = VisualAudience.Team }));
        Assert.Single(_service.Snapshot(Friend));
        Assert.Empty(_service.Snapshot(Enemy));
        _players[2] = new(Friend, 1, false);
        _players[3] = new(Enemy, 2, true);
        Assert.Empty(_service.Snapshot(Friend));
        Assert.Single(_service.Snapshot(Enemy));
        _service.Disconnect(1);
        Assert.Empty(_service.Snapshot(Enemy));
    }

    [Fact]
    public void Attacker_needs_evidence_and_sensitive_anchors_cannot_be_public()
    {
        var hit = _hud with { Key = "head_only", State = "blocked", Audience = VisualAudience.Attacker };
        Assert.False(_service.Emit(hit));
        Assert.False(_service.Emit(hit with { Audience = VisualAudience.Self }));
        Assert.False(_service.Emit(hit with { Key = "W05", VisibilityConfirmed = true }));
        Assert.False(_service.Emit(hit with { Key = "W06", VisibilityConfirmed = true }));
        Assert.True(_service.Emit(hit with { VisibilityConfirmed = true }));
        Assert.Empty(_service.Snapshot(Enemy));
        Assert.False(_service.Emit(_scene with { Player = null, PublicWorld = true }));
        Assert.False(_service.Emit(_scene with { Player = null }));
        Assert.False(_service.Emit(_scene with { Key = "earth_wall", State = "preview", Player = null, PublicWorld = true }));
        Assert.False(_service.Emit(_scene with { Key = "toxic_smoke", State = "heal", Player = null, PublicWorld = true }));
        Assert.True(_service.Emit(_scene with { Key = "toxic_smoke", State = "smoke", Player = null, PublicWorld = true }));
        var permissions = new Dictionary<uint, Permission>();
        _service.CollectPermissions(permissions);
        var permission = Assert.Single(permissions.Values);
        Assert.True(permission.Allows(_players[3]));
        Assert.False(permission.Allows(new(Enemy, 1, true)));
        Assert.False(permission.Allows(new(Enemy, 3, false)));
    }

    [Fact]
    public void Retry_only_live_loops_and_bound_creation_attempts()
    {
        var smoke = _scene with { Key = "toxic_smoke", State = "smoke", Entity = 500,
            PublicWorld = true, Player = null, ExpiresAt = 30 };
        _world.Throw = true;
        Assert.False(_service.Emit(smoke));
        _world.Throw = false;
        _service.Tick();
        Assert.Empty(_world.Live);
        _now += .15f;
        _service.Tick();
        Assert.Single(_world.Live);
        Assert.Equal(2, _world.CreationAttempts);
        _service.Emit(smoke with { Phase = VisualPhase.End });

        _world.Throw = true;
        var permanent = smoke with { Instance = "permanent" };
        _service.Emit(permanent);
        for (int step = 0; step < 20; step++)
        {
            _service.Emit(permanent with { Phase = VisualPhase.Refresh, Level = step });
            _now += .25f;
            _service.Tick();
        }
        Assert.Equal(5, _world.CreationAttempts);
        _service.Emit(smoke with { Instance = "cancel" });
        _service.Emit(smoke with { Instance = "cancel", Phase = VisualPhase.End });
        _service.Emit(smoke with { Instance = "expired", ExpiresAt = _now + .05f });
        _service.Emit(_scene with { Phase = VisualPhase.Pulse, ExpiresAt = _now + .8f });
        _world.Throw = false;
        _now += .2f;
        _service.Tick();
        Assert.Equal(8, _world.CreationAttempts);
        Assert.Empty(_world.Live);
    }

    [Fact]
    public void Failures_and_anchor_loss_do_not_stop_hud_or_cleanup()
    {
        _world.Throw = true;
        Assert.False(_service.Emit(_scene));
        Assert.Equal(1, _service.Failures);
        Assert.True(_service.Emit(_hud));
        _world.Throw = false;
        Assert.True(_service.Emit(_scene));
        _world.MissingAnchor = true;
        _service.Tick();
        Assert.Empty(_world.Live);
        Assert.Single(_service.Snapshot(Owner));
        Assert.False(_service.Emit(_scene with { Entity = 0 }));
        Assert.False(_service.Emit(_hud with { ExpiresAt = float.NaN }));
        Assert.False(_service.Emit(_hud with { ExpiresAt = _now }));
    }

    [Fact]
    public void Late_joiner_gets_only_current_team_snapshot_and_never_another_players_cloak()
    {
        Assert.True(_service.Emit(_hud with { Audience = VisualAudience.Team }));
        _changed.Clear();
        var late = new VisualPlayer(7, 107, 207);
        _players[7] = new(late, 2, true);
        _service.ViewerChanged(7);
        Assert.Equal(7, Assert.Single(_changed));
        Assert.Single(_service.Snapshot(late));
        Assert.False(_service.Emit(_hud with { Key = "shadow_cloak", State = "hidden", Audience = VisualAudience.Team }));
        Assert.True(_service.Emit(_hud with { Key = "shadow_cloak", State = "hidden" }));
        Assert.Single(_service.Snapshot(late));
        _now = 11;
        Assert.Empty(_service.Snapshot(late));
    }

    [Theory]
    [InlineData("chicken_charge", "chicken")]
    [InlineData("repulsor", "armed")]
    [InlineData("attractor", "pull")]
    [InlineData("earth_wall", "placed")]
    [InlineData("earth_wall", "warning")]
    [InlineData("fire_feast", "ignite")]
    [InlineData("bounce_missile", "trail")]
    [InlineData("cluster_he", "trail")]
    [InlineData("ender_pearl", "teleport")]
    [InlineData("hit_swap", "swap")]
    [InlineData("damage_rewind", "rewind")]
    [InlineData("extra_trajectories", "trail_left")]
    [InlineData("extra_jump", "jump")]
    [InlineData("quick_dash", "dash")]
    [InlineData("H11", "heal")]
    [InlineData("armor_buddy", "armor")]
    [InlineData("W16", "ripple")]
    [InlineData("M15", "trail")]
    public void Retired_visuals_cannot_spawn_or_become_public(string key, string state)
    {
        var scene = _scene with { Key = key, State = state };
        Assert.False(_service.Emit(scene));
        Assert.False(_service.Emit(scene with { PublicWorld = true, Player = null }));
        Assert.Empty(_world.Created);
    }

    [Fact]
    public void Placement_guide_is_owner_only_and_knock_up_does_not_leave_a_trail()
    {
        var preview = _scene with { Key = "earth_wall", State = "preview", Entity = 0, Position = new(10, 5, 2) };
        Assert.True(_service.Emit(preview));
        var permissions = new Dictionary<uint, Permission>();
        _service.CollectPermissions(permissions);
        var access = Assert.Single(permissions.Values);
        Assert.True(access.Allows(_players[1]));
        Assert.False(access.Allows(_players[2], sightConfirmed: true));
        Assert.False(access.Allows(_players[3], sightConfirmed: true));
        Assert.False(_service.Emit(preview with { Audience = VisualAudience.Team, Instance = "bad" }));
        Assert.True(_service.Emit(preview with { Instance = "air", Key = "quick_scrape",
            State = "up", Phase = VisualPhase.Pulse }));
        Assert.Equal(2, _world.Live.Count);
        _now = 10.24f;
        _service.Tick();
        Assert.Equal("preview", Assert.Single(_world.Live.Values).Asset);
    }

    [Fact]
    public void Torso_anchor_tracks_crouching_and_scaled_hulls()
    {
        Assert.Equal(33.12f, ParticleWorld.TorsoHeight(72), 2);
        Assert.Equal(24.84f, ParticleWorld.TorsoHeight(54), 2);
        Assert.Equal(16.56f, ParticleWorld.TorsoHeight(36), 2);
        Assert.Equal(30f, ParticleWorld.TorsoHeight(float.NaN));
    }

    [Fact]
    public void Each_precached_effect_has_a_depth_tested_particle_and_texture_source()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "resources");
        foreach (var key in EffectAssets.All)
        {
            var definition = File.ReadAllText(Path.Combine(root, EffectAssets.Path(key)));
            // In this KV3 source format the compiler converts scalar legacy fields to
            // typed inputs. Passing an already wrapped value can compile as zero.
            Assert.Matches(@"m_nMaxParticles\s*=\s*[1-9]", definition);
            Assert.Matches(@"m_(nParticlesToEmit|flEmitRate)\s*=\s*[1-9]", definition);
            Assert.DoesNotMatch(@"m_(nParticlesToEmit|flEmitRate|flInitialRadius|flInitialSpeedMin|flInitialSpeedMax)\s*=\s*\{", definition);
            Assert.Contains("m_bDisableZBuffering = false", definition);
            Assert.Contains("m_bReverseZBuffering = false", definition);
            var texture = System.Text.RegularExpressions.Regex.Match(definition,
                """m_hTexture\s*=\s*resource:"(materials/caoren/effects/[a-z_]+\.vtex)"\s""");
            Assert.True(texture.Success, key);
            var path = texture.Groups[1].Value;
            var png = Path.ChangeExtension(path, ".png");
            Assert.Contains(png, File.ReadAllText(Path.Combine(root, path)));
            Assert.True(new FileInfo(Path.Combine(root, png)).Length > 0);
        }
    }

    [Fact]
    public void Precache_manifest_matches_world_mappings_and_never_substitutes_unrelated_assets()
    {
        var assets = EffectAssets.All.ToHashSet();
        Assert.Equal(["drain", "jet", "preview", "ram", "root", "shield", "smoke_dual", "smoke_heal", "smoke_toxic", "surge", "up", "vortex"],
            assets.Order(StringComparer.Ordinal));
        foreach (var key in new[] { "death_insurance", "H05", "H14", "E07" })
            Assert.Equal("shield", EffectAssets.Resolve(_scene with { Key = key }));
        foreach (var (key, state, expected) in new[]
        {
            ("black_hole", "vortex", "vortex"), ("root_bomb", "root", "root"),
            ("quick_scrape", "up", "up"), ("M18", "up", "up"),
            ("toxic_smoke", "smoke", "smoke_dual"), ("G03", "smoke", "smoke_heal"),
            ("G04", "smoke", "smoke_toxic"), ("G10", "smoke", "smoke_heal"),
            ("earth_wall", "preview", "preview")
        })
            Assert.Equal(expected, EffectAssets.Resolve(_scene with { Key = key, State = state }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Budget_recovers_live_smoke_without_replaying_expired_or_cancelled_objects(bool evicted)
    {
        var smoke = _scene with { Key = "toxic_smoke", State = "smoke", Instance = "smoke", Entity = 300,
            Player = null, PublicWorld = true, ExpiresAt = float.MaxValue };
        var otherSmoke = smoke with { Key = "G04", ExpiresAt = 20 };
        if (evicted) Assert.True(_service.Emit(smoke));
        for (int i = 0; i < EffectsDispatcher.Budget - (evicted ? 1 : 0); ++i)
            Assert.True(_service.Emit(otherSmoke with { Instance = $"otherSmoke:{i}", Entity = (uint)(500 + i) }));
        if (evicted) Assert.True(_service.Emit(_scene with { Critical = true }));
        else _service.Emit(smoke);
        Assert.DoesNotContain(_world.Live.Values, item => item.Asset == "smoke_dual");
        var cancelled = smoke with { Instance = "cancel", Entity = 400 };
        _service.Emit(cancelled);
        _service.Emit(cancelled with { Phase = VisualPhase.End });
        _service.Emit(smoke with { Instance = "expired", Entity = 401, ExpiresAt = 10.2f });
        for (int i = 0; i < 20; ++i) _service.Tick();
        Assert.Equal(EffectsDispatcher.Budget + (evicted ? 1 : 0), _world.Created.Count);
        _now = 11;
        if (!evicted) _service.Emit(otherSmoke with { Phase = VisualPhase.End, Instance = "otherSmoke:0", Entity = 500 });
        _service.Tick();
        Assert.Equal(EffectsDispatcher.Budget, _service.WorldCount);
        Assert.Equal(300u, Assert.Single(_world.Live.Values, item => item.Asset == "smoke_dual").Effect.Entity);
        _now = 21;
        _service.Tick();
        Assert.Single(_world.Live);
        _service.EndRound("random", smoke.Round);
        Assert.Empty(_world.Live);
        Assert.Equal(_world.Created.Count, _world.Removed.Count);
    }

    [Fact]
    public void Stress_budget_preserves_critical_feedback_and_hud_then_reclaims_every_handle()
    {
        var pulse = _scene with { Phase = VisualPhase.Pulse, Key = "quick_scrape", State = "up" };
        Assert.True(_service.Emit(pulse));
        for (int i = 0; i < 10000; i++)
            Assert.True(_service.Emit(pulse with { Instance = i.ToString() }));
        Assert.Equal(10000, _service.Merged);
        _now = 10.11f;
        Assert.True(_service.Emit(pulse with { Instance = "next" }));
        Assert.Equal(2, _world.Created.Count);
        for (int i = 0; i < 1000; i++)
            _service.Emit(_scene with { Instance = $"item:{i}", Key = "toxic_smoke", State = "smoke",
                Entity = (uint)(i + 501), Player = null, PublicWorld = true });
        Assert.Equal(64, _service.WorldCount);
        Assert.Equal(1002 - 2 * EffectsDispatcher.Budget, _service.Dropped);
        Assert.True(_service.Emit(_scene with { Critical = true, Instance = "urgent" }));
        Assert.Equal(1, _service.Evicted);
        Assert.True(_service.Emit(_hud));
        Assert.Single(_service.Snapshot(Owner));
        Assert.Equal(64, _service.Peak);
        _now = 10.5f;
        _service.Tick();
        Assert.Empty(_world.Live);
        Assert.Equal(_world.Created.Count, _world.Removed.Count);
        _output.WriteLine($"merged={_service.Merged}, peak={_service.Peak}, dropped={_service.Dropped}, " +
            $"evicted={_service.Evicted}, created={_world.Created.Count}, removed={_world.Removed.Count}, live={_service.WorldCount}");
    }
}
