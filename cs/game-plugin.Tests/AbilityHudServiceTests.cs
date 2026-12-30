using Caoren;
using Caoren.AbilityMode;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

public sealed class AbilityHudServiceTests
{
    [Fact]
    public void Hud_is_visible_by_default_and_toggle_can_hide_and_restore_it()
    {
        var hud = new AbilityHudService();
        hud.Start();

        Assert.True(hud.IsVisible("seat-a"));
        Assert.False(hud.ToggleVisibility("seat-a"));
        Assert.False(hud.IsVisible("seat-a"));
        Assert.True(hud.ToggleVisibility("seat-a"));
        Assert.True(hud.IsVisible("seat-a"));
    }

    [Fact]
    public void Hud_render_shows_ability_charge_and_skill_timer()
    {
        var seat = CreateSeat(new("test", "测试异能", 12, AbilityReleaseModel.B, FixedCost: 8));
        new ChargeService().Add(seat, 8, ChargeReason.Test);
        var now = DateTimeOffset.Parse("2026-10-07T12:00:00Z");
        seat.RecoverableUntil["坦克主动"] = now.AddSeconds(4.5);
        var hud = new AbilityHudService();
        hud.Start();

        var rendered = hud.Render(seat, now, hasActiveHandler: true);

        Assert.Contains("异能：测试异能", rendered);
        Assert.Contains("充能：", rendered);
        Assert.Contains("8/12", rendered);
        Assert.Contains("主动技能：主动技能可用", rendered);
        Assert.Contains("技能计时/CD：坦克主动剩余 4.5 秒", rendered);
    }

    [Fact]
    public void Active_timer_labels_are_localized_without_rewriting_recovery_keys()
    {
        var seat = CreateSeat(new("assassin", "刺客", 12, AbilityReleaseModel.A));
        var now = DateTimeOffset.UnixEpoch;
        var assassin = new AssassinRoleHandler();
        assassin.ActivateUltimate(seat, 12, now);
        var hud = new AbilityHudService();
        var view = hud.BuildSnapshot(seat, now.AddSeconds(1.5), hasActiveHandler: true);

        Assert.Equal("技能计时/CD：完全隐身剩余 8.5 秒", view.CooldownLabel);
        Assert.Equal(now.AddSeconds(10), seat.RecoverableUntil["assassin.active"]);
        Assert.True(assassin.IsActive(seat, now.AddSeconds(9)));
        Assert.Equal("技能计时/CD：无", hud.BuildSnapshot(seat, now.AddSeconds(10), true).CooldownLabel);
    }

    [Theory]
    [InlineData(AssassinRoleHandler.StillReady, "隐身准备")]
    [InlineData(AssassinRoleHandler.Revealed, "被动隐身冷却")]
    [InlineData(SnowGolemRoleHandler.UltimateStateKey, "射击伤害生效")]
    [InlineData(UtilitySpecialistRoleHandler.ActiveKey, "道具返还")]
    [InlineData(UtilitySpecialistRoleHandler.FlashPenaltyKey, "闪光干扰")]
    [InlineData(AbilityRewindRules.ProtectionKey, "回溯保护")]
    public void Timers_show_the_effect_instead_of_the_internal_key(string key, string label)
    {
        var seat = CreateSeat(new("test", "测试", 12, AbilityReleaseModel.A));
        var now = DateTimeOffset.UnixEpoch;
        seat.RecoverableUntil[key] = now.AddSeconds(5);
        var view = new AbilityHudService().BuildSnapshot(seat, now, true);
        Assert.Equal($"技能计时/CD：{label}剩余 5.0 秒", view.CooldownLabel);
    }

    [Fact]
    public void Reading_the_hud_does_not_restart_assassin_passive_concealment()
    {
        var seat = CreateSeat(new("assassin", "刺客", 12, AbilityReleaseModel.A));
        var assassin = new AssassinRoleHandler();
        var hud = new AbilityHudService();
        var now = DateTimeOffset.UnixEpoch;
        assassin.ObserveMovement(seat, now, onGround: true, speed: 99);
        now += TimeSpan.FromMilliseconds(500);
        Assert.True(assassin.IsHidden(seat, now));

        var view = hud.BuildSnapshot(seat, now, hasActiveHandler: true);

        Assert.Equal("技能计时/CD：无", view.CooldownLabel);
        assassin.ObserveMovement(seat, now.AddMilliseconds(16), onGround: true, speed: 99);
        Assert.True(assassin.IsHidden(seat, now.AddMilliseconds(16)));

        assassin.ObserveMovement(seat, now.AddMilliseconds(32), onGround: true, speed: 100);
        Assert.False(assassin.IsHidden(seat, now.AddMilliseconds(32)));
    }

    [Fact]
    public void Reading_the_hud_before_the_role_tick_does_not_prevent_tank_movement_cleanup()
    {
        var seat = CreateSeat(new("tank", "坦克", 12, AbilityReleaseModel.B, FixedCost: 8));
        seat.BeginLife("r1");
        var movement = new MovementModifierService();
        var now = DateTimeOffset.UnixEpoch;
        var roles = new AbilityRoleCoordinator(AbilityRoleRegistry.Create(null), movement, now: () => now);
        roles.BindSeats([seat]);
        Assert.Equal(0.9, movement.GetCombined(seat.SeatId));
        roles.Tank.ActivateUltimate(seat, movement, now);
        Assert.Equal(1, movement.GetCombined(seat.SeatId));
        now = now.AddSeconds(5);

        var view = new AbilityHudService().BuildSnapshot(seat, now, hasActiveHandler: true);
        roles.Tick();

        Assert.Equal("技能计时/CD：无", view.CooldownLabel);
        Assert.Equal(0.9, movement.GetCombined(seat.SeatId));
        Assert.DoesNotContain(TankRoleHandler.UltimateStateKey, seat.RecoverableUntil.Keys);
    }

    private static AbilitySeatState CreateSeat(AbilityDefinition definition) => new(new AbilitySyncSeat
    {
        PlayerId = "seat-a",
        SteamId = "76561198000000001",
        RosterTeam = "A",
        InitialSide = "CT",
        AbilityId = definition.Id,
    }, definition);
}
