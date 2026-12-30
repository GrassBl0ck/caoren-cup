using System.Numerics;
using CaotaiCup.Gamemodes.Infection;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

public sealed class InfectionNavigationSurfaceTests
{
    [Theory]
    [InlineData(2, true)]
    [InlineData(21, false)]
    public void A_narrow_step_uses_the_known_destination_floor_but_never_skips_a_height_limit(int height, bool expected)
    {
        InfectionTerritoryPosition left = new(-1, 0, 0), right = new(1, 0, height);
        var forward = new InfectionTerritoryPortal("left", "right", 1, 2, left, right, height);
        var reverse = new InfectionTerritoryPortal("right", "left", 2, 1, right, left, height);
        foreach (var portal in new[] { forward, reverse })
        {
            Assert.Equal(expected, InfectionNavigationSurface.TryCrossing(portal, Project, 20, out _, out _));
            var wrongArea = portal with { SecondAreaId = 3 };
            Assert.False(InfectionNavigationSurface.TryCrossing(wrongArea, Project, 20, out _, out _));
        }

        // At a narrow stair, the old elevation projects back onto the edge
        // of the previous step instead of the interior of the next one.
        bool Project(Vector3 p, float horizontal, float vertical, out Vector3 floor, out string zone, out uint area)
        {
            bool lower = p.Z == 0;
            floor = lower ? new(Math.Min(0, p.X), 0, 0) : new(Math.Max(0, p.X), 0, height);
            zone = lower ? "left" : "right";
            area = lower ? 1u : 2u;
            return Math.Abs(floor.X - p.X) <= horizontal && Math.Abs(floor.Z - p.Z) <= vertical;
        }
    }

    [Fact]
    public void Vertical_faces_have_no_walkable_projection_but_reverse_winding_is_valid()
    {
        Assert.False(InfectionNavigationSurface.HasFloor([new(0, 0, 0), new(1, 1, 4), new(2, 2, 0)]));
        Assert.True(InfectionNavigationSurface.HasFloor([new(0, 0, 0), new(0, 8, 0), new(8, 0, 0)]));
    }

    [Fact]
    public void Two_triangles_sharing_the_same_box_do_not_claim_each_others_landings()
    {
        Vector3[] left = [new(0, 0, 0), new(10, 0, 0), new(0, 10, 0)];
        Vector3[] right = [new(10, 0, 0), new(10, 10, 0), new(0, 10, 0)];
        var point = new Vector3(8, 8, 0);
        Assert.Equal(new(5, 5, 0), InfectionNavigationSurface.ClosestPoint(left, point));
        Assert.Equal(point, InfectionNavigationSurface.ClosestPoint(right, point));
        Assert.Equal(new(8, 2, 0), InfectionNavigationSurface.ClosestPoint(left, new(8, 2, 7)));
    }

    [Fact]
    public void Concave_corners_do_not_grant_the_cutout_to_the_wrong_zone()
    {
        Vector3[] face = [new(10, 0, 0), new(2, 2, 0), new(0, 10, 0), new(0, 0, 0)];
        var cutout = new Vector3(4, 4, 0);
        foreach (var order in new[] { face, face.Reverse().ToArray() })
        {
            Assert.True(Vector3.DistanceSquared(cutout, InfectionNavigationSurface.ClosestPoint(order, cutout)) > 4);
            Assert.Equal(new(1, 1, 0), InfectionNavigationSurface.ClosestPoint(order, new(1, 1, 12)));
        }
    }

    [Fact]
    public void Collinear_corner_preserves_the_height_of_the_middle_vertex()
    {
        Vector3[] face = [new(0, 0, 0), new(5, 0, 2), new(10, 0, 0), new(0, 10, 0)];
        Assert.Equal(new(5, 0, 2), InfectionNavigationSurface.ClosestPoint(face, new(5, 0, 20)));
    }

    [Fact]
    public void Projection_follows_sloping_floor_and_clamps_to_real_edges_in_either_winding()
    {
        Vector3[] ramp = [new(0, 0, 0), new(10, 0, 10), new(10, 10, 10), new(0, 10, 0)];
        foreach (var polygon in new[] { ramp, ramp.Reverse().ToArray() })
        {
            Assert.Equal(new(3, 8, 3), InfectionNavigationSurface.ClosestPoint(polygon, new(3, 8, -4)));
            Assert.Equal(new(7, 2, 7), InfectionNavigationSurface.ClosestPoint(polygon, new(7, 2, 80)));
            Assert.Equal(new(6, 0, 6), InfectionNavigationSurface.ClosestPoint(polygon, new(6, -2, 0)));
            Assert.Equal(new(10, 10, 10), InfectionNavigationSurface.ClosestPoint(polygon, new(15, 12, 0)));
        }
    }
}
