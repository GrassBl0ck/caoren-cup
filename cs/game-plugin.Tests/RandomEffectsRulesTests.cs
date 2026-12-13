using CaorenCup.Gamemodes.Random;
using CounterStrikeSharp.API.Modules.Utils;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class RandomEffectsRulesTests
{
    [Fact]
    public void Wall_preview_ignores_hidden_bodies_without_changing_the_placement_trace()
    {
        var preview = CaorenCupRandomPlugin.WallTrace(preview: true);
        var placement = CaorenCupRandomPlugin.WallTrace(preview: false);
        Assert.Equal(Masks.PlayerSolidBrushOnly, preview.InteractsWith);
        Assert.True(preview.InteractsExclude.HasFlag(Contents.Player | Contents.Hitbox));
        Assert.Equal(Masks.PlayerSolid, placement.InteractsWith);
        Assert.True(placement.InteractsWith.HasFlag(Contents.Player));
    }

    [Fact]
    public void Ram_ready_excludes_cooldown_reserved_and_exhausted_uses()
    {
        Assert.True(RandomVisualRules.RamReady(15, 12, new(1, 0, 15, 1)));
        Assert.False(RandomVisualRules.RamReady(15, 14, default));
        Assert.False(RandomVisualRules.RamReady(15, 0, default));
        Assert.False(RandomVisualRules.RamReady(15, 12, new(1, 1, 14, 1)));
        Assert.False(RandomVisualRules.RamReady(15, 12, new(2, 0, 14, 1)));
        Assert.False(RandomVisualRules.RamReady(15, 12, new(1, 0, 16, 1)));
    }

    [Fact]
    public void Refresh_extends_bleed_from_the_pending_tick_not_the_latest_hit()
    {
        Assert.Equal(12, RandomVisualRules.BleedUntil(10, 3));
        Assert.Equal(19, RandomVisualRules.BleedUntil(10, 10));
        Assert.Equal(19, RandomVisualRules.BleedUntil(19, 1));
    }

    [Theory]
    [InlineData(2, 10, false, false, true, false, true)]
    [InlineData(7, 10, false, false, true, false, true)]
    [InlineData(1, 10, false, false, true, false, false)]
    [InlineData(0, 10, false, false, true, false, false)]
    [InlineData(3, 0, false, false, true, false, false)]
    [InlineData(3, 10, true, false, true, false, false)]
    [InlineData(3, 10, false, true, true, false, false)]
    [InlineData(3, 10, false, false, false, false, false)]
    [InlineData(3, 10, false, false, true, true, false)]
    public void Blocked_shot_requires_visible_body(int group, float damage, bool hidden, bool blind,
        bool clear, bool smoke, bool expected) =>
        Assert.Equal(expected, RandomVisualRules.BlockFeedback(group, damage, hidden, blind, clear, smoke));

    [Fact]
    public void Space_effects_require_confirmed_landings()
    {
        Assert.True(RandomVisualRules.Arrived(0));
        Assert.False(RandomVisualRules.Arrived(20));
        Assert.False(RandomVisualRules.Arrived(float.NaN));
        Assert.False(RandomVisualRules.Arrived(float.PositiveInfinity));
    }
}
