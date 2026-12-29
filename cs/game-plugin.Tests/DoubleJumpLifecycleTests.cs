using CaorenCup.Features;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class DoubleJumpLifecycleTests
{
    [Theory]
    [InlineData(3, 1, 2, null, 0)] // 停用或暂时不属于目标阵营，缺一帧
    [InlineData(2, 1, 3, null, 0)] // 切队
    [InlineData(2, 2, 2, null, 0)] // 同槽新角色
    [InlineData(2, 1, 2, "player", 1)] // 转入个人效果
    public void Held_input_at_a_boundary_requires_release_before_an_air_jump(
        long frame, uint pawn, byte team, string? identity, int round)
    {
        var state = new PlayerJumpState();
        Assert.False(state.Observe(1, 1, 2, null, 0, false, false));
        state.JumpsCount = 2;

        Assert.False(state.Observe(frame, pawn, team, identity, round, false, true));
        Assert.Equal(pawn == 1 ? 2 : 0, state.JumpsCount);
        Assert.False(state.Observe(frame + 1, pawn, team, identity, round, false, true));
        Assert.False(state.Observe(frame + 2, pawn, team, identity, round, false, false));
        Assert.True(state.Observe(frame + 3, pawn, team, identity, round, false, true));
    }

    [Fact]
    public void Respawn_round_change_and_return_to_global_do_not_create_input()
    {
        var state = new PlayerJumpState();
        Assert.False(state.Observe(1, 1, 2, "player", 1, false, true));
        Assert.False(state.Observe(2, 1, 2, "player", 1, false, false));
        Assert.False(state.Observe(3, 1, 2, "player", 2, false, true));
        Assert.False(state.Observe(4, 1, 2, "player", 2, false, false));
        Assert.False(state.Observe(5, 1, 2, null, 0, false, true));
        Assert.False(state.Observe(6, 1, 2, null, 0, true, false));
        Assert.False(state.Observe(7, 1, 2, null, 0, false, true));
    }
}
