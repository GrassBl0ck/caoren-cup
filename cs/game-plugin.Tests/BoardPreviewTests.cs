using System.Numerics;
using CaorenCup.Gamemodes.Chaos;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class BoardPreviewTests
{
    [Fact]
    public void A_batch_reads_once_but_the_next_decision_sees_a_moved_bomb()
    {
        var bomb = new Vector3(0, 200, 0);
        int reads = 0;
        List<Vector3> Read()
        {
            reads++;
            return [bomb];
        }

        var previews = new BoardExclusions(Read);
        Assert.Equal(0, reads);
        Assert.False(previews.Blocks(Vector3.Zero, Vector3.UnitX, Vector3.UnitY, 160, false));
        Assert.True(previews.Blocks(bomb, Vector3.UnitY, Vector3.UnitX, 200, true));
        Assert.Equal(1, reads);

        bomb = Vector3.Zero;
        var confirmation = new BoardExclusions(Read);
        Assert.True(confirmation.Blocks(Vector3.Zero, Vector3.UnitX, Vector3.UnitY, 160, false));
        Assert.Equal(2, reads);
    }

    [Theory]
    [InlineData(95, 23, -24, false, true)]
    [InlineData(96, 0, 0, false, false)]
    [InlineData(0, -24, 0, false, false)]
    [InlineData(0, 0, 108, false, true)]
    [InlineData(0, 0, 109, false, false)]
    [InlineData(115, 0, 54, true, true)]
    [InlineData(-116, 0, 54, true, false)]
    [InlineData(0, 0, 55, true, false)]
    [InlineData(0, 0, -25, true, false)]
    public void Exclusions_keep_the_original_edge_rules(int x, int y, int z, bool half, bool blocked)
    {
        var batch = new BoardExclusions(() => [new Vector3(x, y, z)]);
        Assert.Equal(blocked, batch.Blocks(Vector3.Zero, Vector3.UnitX, Vector3.UnitY, half ? 200 : 160, half));
    }
}
