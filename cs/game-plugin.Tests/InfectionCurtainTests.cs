using System.Numerics;
using CaorenCup.Gamemodes.Infection;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class InfectionCurtainTests
{
    [Theory]
    [InlineData(InfectionTerritorySide.T, InfectionTerritorySide.Neutral)]
    [InlineData(InfectionTerritorySide.CT, InfectionTerritorySide.Neutral)]
    [InlineData(InfectionTerritorySide.T, InfectionTerritorySide.CT)]
    public void Each_fixed_face_shows_the_far_side_to_its_viewer(InfectionTerritorySide left, InfectionTerritorySide right)
    {
        var faces = InfectionCurtainGeometry.MakeFaces(new(-10, 0, 5), new(10, 0, 5), left, right);

        Assert.Equal(2, faces.Length);
        Assert.Equal(new Vector3(-1, 0, 6), faces[0].Origin);
        Assert.Equal(new Vector3(1, 0, 6), faces[1].Origin);
        Assert.Equal(right, faces[0].Color);
        Assert.Equal(left, faces[1].Color);
        Assert.Equal(180f, Math.Abs(faces[0].Yaw));
        Assert.Equal(0f, faces[1].Yaw);
    }

    [Fact]
    public void Same_ownership_and_invalid_crossings_do_not_draw_a_wall()
    {
        Assert.Empty(InfectionCurtainGeometry.MakeFaces(Vector3.Zero, Vector3.UnitX, InfectionTerritorySide.Neutral, InfectionTerritorySide.Neutral));
        Assert.Empty(InfectionCurtainGeometry.MakeFaces(Vector3.Zero, Vector3.UnitZ * 80, InfectionTerritorySide.T, InfectionTerritorySide.CT));
    }
}
