using Caoren;
using Caoren.AbilityMode;
using CaotaiCup.Gamemodes.Ability;
using System.Numerics;
using System.Runtime.InteropServices;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

public sealed class AbilityRoles4BTests
{
    [Fact]
    public void Utility_shot_binding_uses_the_platform_image_only_for_the_supported_framework_and_architecture()
    {
        const string windowsHash = "45FDDE774C52DD04A1A65D669BD47D909FB993996C31577A60EEEE07F8601C28";
        const string linuxHash = "03A9BF867F1582024E13F59810229F51BBC1158EA57DE05421ACF61980310A84";
        const string currentHash = "DD8056DE261EA692F7B7B9FFF26A0591EE13DB3CD126FC851321DFD86AD29942";
        var framework = new Version(1, 0, 381, 0);
        var windows = Assert.IsType<CounterStrikeUtilityShotSpread.FireProfile>(
            CounterStrikeUtilityShotSpread.SelectProfile(OSPlatform.Windows, Architecture.X64, framework, windowsHash));
        var linux = Assert.IsType<CounterStrikeUtilityShotSpread.FireProfile>(
            CounterStrikeUtilityShotSpread.SelectProfile(OSPlatform.Linux, Architecture.X64, framework, linuxHash));
        Assert.NotEqual(windows.ImageSha256, linux.ImageSha256);
        Assert.Equal(0x2a28f0, windows.Offset);
        const string windowsUpdatedHash = "C30C577958C46DACB8558A0187494E40AD1E1131B0B77EA561DE143E12A98026";
        var updated = Assert.IsType<CounterStrikeUtilityShotSpread.FireProfile>(
            CounterStrikeUtilityShotSpread.SelectProfile(OSPlatform.Windows, Architecture.X64, framework, windowsUpdatedHash));
        Assert.Equal(windows with { ImageSha256 = windowsUpdatedHash }, updated);
        Assert.Null(CounterStrikeUtilityShotSpread.SelectProfile(OSPlatform.Linux, Architecture.X64, framework, windowsUpdatedHash));
        Assert.Equal(0xbc0060, linux.Offset);
        Assert.Null(CounterStrikeUtilityShotSpread.SelectProfile(OSPlatform.Linux, Architecture.Arm64, framework, linuxHash));
        Assert.Null(CounterStrikeUtilityShotSpread.SelectProfile(OSPlatform.Linux, Architecture.X64, new(1, 0, 374, 0), linuxHash));
        Assert.Null(CounterStrikeUtilityShotSpread.SelectProfile(OSPlatform.OSX, Architecture.X64, framework, linuxHash));
        var current = Assert.IsType<CounterStrikeUtilityShotSpread.FireProfile>(
            CounterStrikeUtilityShotSpread.SelectProfile(OSPlatform.Linux, Architecture.X64, framework, currentHash));
        Assert.Equal(currentHash, current.ImageSha256);
        Assert.Null(CounterStrikeUtilityShotSpread.SelectProfile(OSPlatform.Linux, Architecture.X64, framework, windowsHash));
        Assert.Null(CounterStrikeUtilityShotSpread.SelectProfile(OSPlatform.Linux, Architecture.X64, framework, new string('0', 64)));
        Assert.Equal(linux.Offset, current.Offset);
        Assert.Equal(linux.Signature, current.Signature);
    }

    [Fact]
    public void Prototype_gate_reports_unavailable_without_engine_capability()
    {
        var gate = new AbilityEnginePrototypeGate(NullAbilityEngineCapabilities.Instance);
        var result = gate.Check(AbilityPrototypeKind.DecoyLanding);
        Assert.False(result.Ok);
        Assert.Equal("PROTOTYPE_UNAVAILABLE", result.Code);
    }

    [Fact]
    public void Assassin_uses_ground_windup_and_damage_reveal_without_breaking_ten_second_ultimate()
    {
        var handler = new AssassinRoleHandler();
        var seat = Seat("A1", "assassin");
        var now = DateTimeOffset.UnixEpoch;
        handler.ObserveMovement(seat, now, onGround: true, speed: 99);
        Assert.False(handler.IsHidden(seat, now.AddMilliseconds(499)));
        Assert.True(handler.IsHidden(seat, now.AddMilliseconds(500)));
        handler.ObserveActualHealthDamage(seat, 0, now.AddMilliseconds(500));
        Assert.True(handler.IsHidden(seat, now.AddSeconds(1)));
        handler.ObserveActualHealthDamage(seat, 1, now.AddSeconds(1));
        Assert.False(handler.IsHidden(seat, now.AddSeconds(2)));
        Assert.False(handler.ActivateUltimate(seat, 11, now.AddSeconds(2)).Ok);
        Assert.True(handler.ActivateUltimate(seat, 12, now.AddSeconds(2)).Ok);
        handler.ObserveActualHealthDamage(seat, 1, now.AddSeconds(8));
        Assert.True(handler.IsHidden(seat, now.AddSeconds(11)));
        handler.EndUltimate(seat);
        Assert.False(handler.IsHidden(seat, now.AddSeconds(12)));
        Assert.True(handler.IsHidden(seat, now.AddSeconds(18)));
        handler.ObserveMovement(seat, now.AddSeconds(18), onGround: false, speed: 0);
        Assert.False(handler.IsHidden(seat, now.AddSeconds(19)));
        Assert.Equal(2, handler.GetDamageMultiplier(seat, signedFrontAngleDegrees: 120));
        Assert.Equal(1, handler.GetDamageMultiplier(seat, signedFrontAngleDegrees: 119.9));
        Assert.Equal(1, handler.GetDamageMultiplier(seat, signedFrontAngleDegrees: 20));
    }

    [Fact]
    public void Snow_golem_merges_pellets_and_tracks_environment_credit_without_stealing_other_deaths()
    {
        var handler = new SnowGolemRoleHandler();
        var seat = Seat("A1", "snow_golem");
        var victim = Seat("B1", "tank", "B");
        var life = victim.BeginLife("r1");
        var now = DateTimeOffset.UnixEpoch;
        Assert.Equal(0, handler.LifeDamageMultiplier(seat, RoleDamageKind.Firearm, now));
        Assert.Equal(1, handler.LifeDamageMultiplier(seat, RoleDamageKind.Knife, now));
        Assert.Equal(10, SnowGolemRoleHandler.DurationSeconds(6));
        Assert.Equal(20, SnowGolemRoleHandler.DurationSeconds(12));
        Assert.Equal(15, SnowGolemRoleHandler.DurationSeconds(9));
        Assert.True(handler.ActivateUltimate(seat, 9, now).Ok);
        Assert.Equal(1, handler.LifeDamageMultiplier(seat, RoleDamageKind.Firearm, now.AddSeconds(14)));
        Assert.Equal(0, handler.LifeDamageMultiplier(seat, RoleDamageKind.Firearm, now.AddSeconds(15)));
        handler.QueueHit(20, seat, victim, Vector2.UnitX, 20, protectedTarget: false);
        handler.QueueHit(20, seat, victim, Vector2.UnitX, 30, protectedTarget: false);
        handler.QueueHit(20, seat, victim, Vector2.UnitX, 500, protectedTarget: true);
        handler.QueueHit(20, seat, seat, Vector2.UnitX, 500, protectedTarget: false);
        Assert.Equal(0, handler.ApplyPending(20, now, _ => throw new InvalidOperationException("同 tick 不应提前结算")));
        var impacts = new List<SnowGolemImpact>();
        Assert.Equal(1, handler.ApplyPending(21, now, hit => { impacts.Add(hit); return true; }));
        Assert.Equal(new Vector3(400, 0, 250), Assert.Single(impacts).Impulse);
        handler.QueueHit(22, seat, victim, Vector2.UnitX, 150, protectedTarget: false);
        Assert.Equal(0, handler.ApplyPending(23, now.AddMilliseconds(99), _ => true));
        handler.QueueHit(24, seat, victim, Vector2.UnitX, 150, protectedTarget: false);
        Assert.Equal(1, handler.ApplyPending(25, now.AddMilliseconds(100), hit => { impacts.Add(hit); return true; }));
        Assert.Equal(new Vector3(1200, 0, 750), impacts[^1].Impulse);
        Assert.Null(handler.EnvironmentKillOwner(life, now.AddSeconds(3), wasEnvironmentDamage: false));
        Assert.Equal(seat.SeatId, handler.EnvironmentKillOwner(life, now.AddSeconds(5), wasEnvironmentDamage: true));
        Assert.Null(handler.EnvironmentKillOwner(life, now.AddSeconds(6), wasEnvironmentDamage: true));
        Assert.Null(handler.EnvironmentKillOwner(victim.BeginLife("r1"), now.AddSeconds(2), wasEnvironmentDamage: true));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void Actual_health_loss_from_a_role_effect_updates_assassin_and_medic(int healthLost, bool staysHidden)
    {
        var target = Seat("B1", "assassin", "B");
        var medic = Seat("B2", "medic", "B");
        var now = DateTimeOffset.UnixEpoch;
        var roles = new AbilityRoleCoordinator(AbilityRoleRegistry.Create(null), new MovementModifierService(), now: () => now);
        roles.Assassin.ObserveMovement(target, now, onGround: true, speed: 0);
        now = now.AddSeconds(1);
        Assert.True(roles.Assassin.IsHidden(target, now));

        roles.RecordActualHealthLoss(target, healthLost);

        Assert.Equal(staysHidden, roles.Assassin.IsHidden(target, now.AddMilliseconds(1)));
        var treatment = roles.Medic.ResolveFriendlyShot(medic, target, now, isFirearm: true, baseHealth: 80, roleMaxHealth: 100);
        Assert.Equal(staysHidden ? 10 : 5, treatment.Healing);
        Assert.True(roles.Assassin.IsHidden(target, now.AddSeconds(10)));
    }

    [Theory]
    [InlineData(40, 10, true)]
    [InlineData(5, 3, false)]
    public void Glass_cannon_explosion_reveals_assassin_only_if_it_reaches_base_health(
        int temporaryHealth, int remainingHealth, bool staysHidden)
    {
        var start = DateTimeOffset.UnixEpoch;
        var now = start.AddSeconds(1);
        var roles = new AbilityRoleCoordinator(AbilityRoleRegistry.Create(null), new MovementModifierService(), now: () => now);
        var assassin = Seat("B1", "assassin", "B");
        var glassCannon = Seat("A1", "glass_cannon");
        var target = new AbilityRolePlayer(assassin) { IsAlive = true, BaseHealth = 10 };
        roles.Balance.GrantTemporaryHealth(target, temporaryHealth, start);
        roles.Assassin.ObserveMovement(assassin, start, onGround: true, speed: 0);
        Assert.True(roles.Assassin.IsHidden(assassin, now));
        Assert.True(roles.GlassCannon.ActivateUltimate(glassCannon, charge: 10).Ok);
        var hit = Assert.Single(roles.GlassCannon.OnFormalDeath(glassCannon, Vector3.Zero, [target], _ => true));

        Assert.Equal(remainingHealth, roles.ApplyGlassCannonHit(hit, currentHealth: 10));

        Assert.Equal(remainingHealth, target.BaseHealth);
        Assert.Equal(0, target.TemporaryHealth);
        Assert.Equal(staysHidden, roles.Assassin.IsHidden(assassin, now));
    }

    [Fact]
    public void Witch_periodic_hits_refresh_without_restaging_ticks_or_adding_more_than_two_layers()
    {
        var handler = new WitchRoleHandler();
        var caster = Seat("A1", "witch");
        var target = Seat("B1", "tank", "B");
        target.BeginLife("r1");
        var now = DateTimeOffset.UnixEpoch;
        Assert.False(handler.ObserveHit(caster, target, 0, null, now));
        Assert.True(handler.ObserveHit(caster, target, 1, "inferno:1", now));
        Assert.True(handler.ObserveHit(caster, target, 1, "inferno:1", now.AddMilliseconds(750)));
        Assert.Empty(handler.TakeDueTicks(target, now.AddMilliseconds(999)));
        Assert.Equal(new WitchPoisonTick(caster.SeatId, 2), Assert.Single(handler.TakeDueTicks(target, now.AddSeconds(1))));
        Assert.Equal(0.85, handler.GetMovementMultiplier(target, now.AddSeconds(1)));
        handler.ObserveHit(caster, target, 1, "inferno:2", now.AddMilliseconds(1100));
        handler.ObserveHit(caster, target, 1, "inferno:3", now.AddMilliseconds(1200));
        Assert.Equal(0.7, handler.GetMovementMultiplier(target, now.AddSeconds(2)));
        Assert.Equal(4, Assert.Single(handler.TakeDueTicks(target, now.AddSeconds(2))).Damage);
        Assert.Empty(handler.TakeDueTicks(target, now.AddSeconds(2)));
        handler.Clear(target);
        Assert.Equal(1, handler.GetMovementMultiplier(target, now.AddSeconds(3)));
    }

    [Fact]
    public void Glass_cannon_uses_fixed_health_and_blocks_duplicate_explosion()
    {
        var handler = new GlassCannonRoleHandler();
        var seat = Seat("A1", "glass_cannon");
        Assert.Equal(10, handler.GetRoleMaxHealth(seat, 100));
        Assert.Equal(3, handler.GetFirearmMultiplier(seat));
        Assert.True(handler.ActivateUltimate(seat, 10).Ok);
        var victim = Target("B1", 100);
        Assert.Single(handler.OnFormalDeath(seat, Vector3.Zero, [victim], _ => true));
        Assert.Empty(handler.OnFormalDeath(seat, Vector3.Zero, [victim], _ => true));
    }

    [Fact]
    public void Utility_specialist_refund_is_single_use_per_throw()
    {
        var handler = new UtilitySpecialistRoleHandler();
        var seat = Seat("A1", "utility_specialist");
        var now = DateTimeOffset.UnixEpoch;
        Assert.False(handler.ActivateUltimate(seat, 9, now).Ok);
        Assert.True(handler.ActivateUltimate(seat, 10, now).Ok);
        Assert.True(handler.TryBookRefund(seat, "throw-1", "weapon_hegrenade", now.AddMilliseconds(9999)));
        Assert.False(handler.TryBookRefund(seat, "throw-1", "weapon_hegrenade", now.AddMilliseconds(9999)));
        Assert.False(handler.TryBookRefund(seat, "throw-2", "weapon_c4", now.AddSeconds(9)));
        Assert.False(handler.TryBookRefund(seat, "throw-3", "weapon_hegrenade", now.AddSeconds(10)));
    }

    [Fact]
    public void Sky_courier_requires_valid_safe_landing_point()
    {
        var handler = new SkyCourierRoleHandler();
        var seat = Seat("A1", "sky_courier");
        Assert.True(handler.CanAirJump(seat));
        seat.BeginLife("match:round-1");
        Assert.False(handler.TryTeleport(seat, Vector3.Zero, value => value, _ => true).Ok);
        Assert.True(handler.ActivateUltimate(seat, 8).Ok);
        Assert.False(handler.TryTeleport(seat, Vector3.Zero, _ => null, _ => true).Ok);
        Assert.True(handler.IsPrepared(seat));
        Assert.False(handler.TryTeleport(seat, Vector3.Zero, value => value, _ => false).Ok);
        Assert.True(handler.IsPrepared(seat));
        var nearby = new Vector3(16, 0, 0);
        Vector3? chosen = null;
        Assert.True(handler.TryTeleport(seat, Vector3.Zero, value => value == nearby ? value : null, value =>
        {
            chosen = value;
            return true;
        }).Ok);
        Assert.Equal(nearby, chosen);
        Assert.False(handler.IsPrepared(seat));
        Assert.Equal(0, handler.IncomingMultiplier(seat, isTrueDamage: false, airborne: false, fall: true));
        Assert.Equal(0.7, handler.IncomingMultiplier(seat, isTrueDamage: false, airborne: true, fall: false));
        Assert.Equal(1, handler.IncomingMultiplier(seat, isTrueDamage: true, airborne: true, fall: false));
    }

    [Fact]
    public void Coordinator_applies_glass_cannon_fixed_health_on_spawn()
    {
        var seat = Seat("A1", "glass_cannon");
        var coordinator = new AbilityRoleCoordinator(AbilityRoleRegistry.Create(new AbilityRoleSettings()), new MovementModifierService());
        coordinator.BindSeats([seat]);
        var player = coordinator.GetPlayer(seat.SeatId)!;
        player.BaseHealth = 100;
        coordinator.OnSpawn(player, 100);
        Assert.Equal(10, player.RoleMaxHealth);
        Assert.Equal(10, player.BaseHealth);
    }

    [Fact]
    public void Witch_ultimate_uses_visible_targets_missing_base_health_and_allows_full_life_deepening()
    {
        var handler = new WitchRoleHandler();
        var caster = new AbilityRolePlayer(Seat("A1", "witch"));
        var near = Target("B1", 60, 40);
        var full = Target("B2", 100);
        var far = Target("B3", 90);
        var wall = Target("B4", 90);
        far.Position = new Vector3(0, 0, 1201);
        var now = DateTimeOffset.UnixEpoch;
        foreach (var target in new[] { near, full, far, wall })
        {
            target.Seat.BeginLife("r1");
            Assert.True(handler.ObserveHit(caster.Seat, target.Seat, 1, null, now));
        }
        Assert.True(handler.CanActivate(caster.Seat, 10).Ok);
        var plan = handler.PlanUltimate(caster, [near, full, far, wall], now, target => target != wall);
        Assert.Equal([new WitchStrike(near.Seat, 8), new WitchStrike(full.Seat, 0)], plan);
        Assert.True(handler.Deepen(caster.Seat, full.Seat, now));
        Assert.Equal(0.7, handler.GetMovementMultiplier(full.Seat, now));
        Assert.Equal(0.85, handler.GetMovementMultiplier(far.Seat, now));
    }

    [Fact]
    public void Utility_specialist_increases_capacity_without_affecting_other_roles()
    {
        var handler = new UtilitySpecialistRoleHandler();
        Assert.Equal(20, handler.GetGrenadeCapacity(Seat("A1", "utility_specialist"), 4));
        Assert.Equal(4, handler.GetGrenadeCapacity(Seat("A2", "tank"), 4));
        Assert.Equal(0.7, handler.GetDamageMultiplier(RoleDamageKind.Firearm, "weapon_ak47"));
        Assert.Equal(1.15, handler.GetDamageMultiplier(RoleDamageKind.DamageOverTime, "inferno"));
        Assert.Equal(1, handler.GetDamageMultiplier(RoleDamageKind.Grenade, "weapon_decoy"));
        var seat = Seat("A1", "utility_specialist");
        Assert.True(handler.CanCarryGrenade(seat, 4, 19, 1, 4));
        Assert.False(handler.CanCarryGrenade(seat, 5, 19, 1, 4));
        Assert.False(handler.CanCarryGrenade(seat, 4, 20, 1, 4));
        Assert.False(handler.CanCarryGrenade(Seat("A2", "tank"), 1, 2, 1, 4));
    }

    [Fact]
    public void Only_actual_strong_enemy_flashes_record_a_single_window()
    {
        var handler = new UtilitySpecialistRoleHandler();
        var caster = Seat("A1", "utility_specialist");
        var enemy = Seat("B1", "tank", "B");
        var friend = Seat("A2", "tank");
        var now = DateTimeOffset.UnixEpoch;
        Assert.False(handler.ObserveEnemyFlash(caster, friend, 4, now));
        Assert.False(handler.ObserveEnemyFlash(caster, enemy, 1.99f, now));
        Assert.False(handler.ObserveEnemyFlash(caster, enemy, float.MaxValue, now));
        Assert.True(handler.ObserveEnemyFlash(caster, enemy, 2, now));
        Assert.True(handler.ObserveEnemyFlash(caster, enemy, 3, now.AddSeconds(1)));
        Assert.Equal(now.AddSeconds(4), enemy.RecoverableUntil[UtilitySpecialistRoleHandler.FlashPenaltyKey]);
        Assert.True(handler.IsFlashPenaltyActive(enemy, now.AddMilliseconds(3999)));
        Assert.False(handler.IsFlashPenaltyActive(enemy, now.AddSeconds(4)));
        Assert.False(handler.IsFlashPenaltyActive(friend, now.AddSeconds(1)));
        Assert.Empty(friend.RecoverableUntil);
        handler.Clear(enemy);
        Assert.False(handler.IsFlashPenaltyActive(enemy, now.AddSeconds(1)));
    }

    [Fact]
    public void Glass_cannon_explosion_respects_radius_visibility_and_total_life_after_two_rounds()
    {
        var handler = new GlassCannonRoleHandler();
        var seat = Seat("A1", "glass_cannon");
        Assert.True(handler.ActivateUltimate(seat, 10).Ok);
        handler.OnRoundEnded(seat);
        handler.OnRoundEnded(seat);
        Assert.False(handler.ActivateUltimate(seat, 14).Ok);
        var living = Target("B1", 60, 40);
        var lastLife = Target("B2", 1);
        var behindWall = Target("B3", 100);
        var tooFar = Target("B4", 100);
        tooFar.Position = new Vector3(0, 0, 1001);
        var partner = Target("A2", 100, team: "A");
        var hit = Assert.Single(handler.OnFormalDeath(seat, Vector3.Zero,
            [living, lastLife, behindWall, tooFar, partner], target => target != behindWall));
        Assert.Same(living, hit.Target);
        Assert.Equal(80, hit.Damage);
        Assert.True(handler.ActivateUltimate(seat, 10).Ok);
        for (var i = 0; i < 3; i++) handler.OnRoundEnded(seat);
        Assert.Empty(handler.OnFormalDeath(seat, Vector3.Zero, [living], _ => true));
    }

    private static AbilityRolePlayer Target(string id, int hp, int temporary = 0, string team = "B") =>
        new(Seat(id, "tank", team)) { IsAlive = true, BaseHealth = hp, TemporaryHealth = temporary };

    private static AbilitySeatState Seat(string id, string role, string team = "A") => new(
        new AbilitySyncSeat { PlayerId = id, SteamId = id, RosterTeam = team, InitialSide = team == "A" ? "CT" : "T", AbilityId = role },
        AbilityDefinitionCatalog.CreateProduction().Get(role));
}
