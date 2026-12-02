using System.Numerics;
using CaorenCup.Features;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public class ModifierVisualEffectsTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Slash_rotates_with_the_swing_and_starts_in_front_of_the_eye(bool heavy)
    {
        var eye = new Vector3(300, -90, 64);
        var east = ModifierVisualEffects.SlashPoints(eye, Vector3.UnitX, 0, heavy);
        var north = ModifierVisualEffects.SlashPoints(eye, Vector3.UnitY, MathF.PI / 2, heavy);
        var rotation = Matrix4x4.CreateRotationZ(MathF.PI / 2);
        Assert.True(east.Start.X > eye.X && east.Start.X < east.Middle.X && east.Middle.X < east.End.X);
        Assert.True(east.Middle.Z > east.Start.Z);
        foreach (var (a,b) in new[] {(east.Start,north.Start), (east.Middle,north.Middle), (east.End,north.End)})
            Assert.True(Vector3.Distance(Vector3.Transform(a-eye, rotation), b-eye) < 0.001f);
    }
}
