using System.Numerics;
using CaorenCup.Gamemodes.Infection;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class InfectionPromotionTests
{
    [Fact]
    public void Purification_repaints_authoritative_borders_without_flipping_permanent_zones_or_reusing_a_closed_session()
    {
        using var input = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "maps", "de_dust2.territory.json"));
        var map = InfectionTerritoryMap.LoadOfflineCandidate(input);
        var session = new InfectionTerritorySession(map, new(60, 144, 4), 0, new Random(12));
        var painted = new List<(int Edge, InfectionTerritorySide First, InfectionTerritorySide Second)>();
        void Paint(int edge, InfectionTerritorySide first, InfectionTerritorySide second) => painted.Add((edge, first, second));
        session.Observe(1, () => new Dictionary<string, InfectionTerritoryPresence> { ["b-site"] = InfectionTerritoryPresence.T },
            _ => false, Paint, _ => { });
        Assert.Contains(painted, p => IsBSite(p.Edge) && p.First != p.Second);
        painted.Clear();

        Assert.Equal(InfectionPurification.AlreadyGuard, session.Purify("ct-home", () => throw new InvalidOperationException(), Paint));
        Assert.Empty(painted);
        Assert.Equal(InfectionPurification.Unavailable, session.Purify("a-site", () => ["b-site"], Paint));
        Assert.Empty(painted);
        Assert.Equal(InfectionPurification.Purified, session.Purify("b-site", () => ["t-home", "ct-home", "b-site"], Paint));
        Assert.NotEmpty(painted);
        Assert.All(painted, p => Assert.True(IsBSite(p.Edge)));
        Assert.Equal(InfectionSpawnTier.NativeT, session.SelectSpawn(_ => InfectionSpawnClearance.Clear).Tier);
        Assert.Equal(InfectionPurification.Unavailable, session.Purify("t-home", () => [], Paint));
        session.Close(() => { });
        Assert.Equal(InfectionPurification.Unavailable, session.Purify("b-site", () => throw new InvalidOperationException(), Paint));

        bool IsBSite(int edge) => map.Portals[edge] is { } p && (p.FirstTerritoryId == "b-site" || p.SecondTerritoryId == "b-site");
    }

    [Fact]
    public void Hud_reads_the_same_spawn_lease_checked_by_damage_and_never_inherits_another_pawns_lease()
    {
        var protection = new InfectionSpawnProtection();
        protection.Grant(101, 10, Vector3.Zero, .5f);
        Assert.Equal(3, protection.Remaining(101, 10));
        Assert.Equal(0, protection.Remaining(201, 10));
        Assert.True(protection.Check(101, 12.25, Vector3.Zero, false));
        Assert.Equal(1, protection.Remaining(101, 12.25));
        Assert.False(protection.Check(101, 12.5, Vector3.Zero, true));
        Assert.Equal(0, protection.Remaining(101, 12.5));
        protection.Grant(201, 12.5, Vector3.Zero, 1f);
        protection.Clear();
        Assert.Equal(0, protection.Remaining(201, 12.5));
    }

    [Fact]
    public void Timescale_restores_its_own_value_but_not_a_new_outside_value()
    {
        float value = 1.25f;
        var scale = new InfectionEventScale(() => new(() => value, next => value = next));
        scale.Begin();
        Assert.Equal(1.75f, value);
        scale.Restore();
        Assert.Equal(1.25f, value);
        scale.Begin();
        value = .5f;
        Assert.False(scale.Observe());
        scale.Restore();
        Assert.Equal(.5f, value);
    }

    [Fact]
    public void Insight_excludes_stale_or_non_participating_pawns_even_for_connected_viewers()
    {
        var guard = InfectionEventPlayer.Admit(1, 101, InfectionSide.Guard, InfectionSide.Guard);
        var target = InfectionEventPlayer.Admit(2, 102, InfectionSide.Infected, InfectionSide.Infected);
        Assert.True(InfectionEventPlayer.CanSee(guard, target));
        Assert.False(InfectionEventPlayer.CanSee(guard, guard));
        Assert.False(InfectionEventPlayer.CanSee(null, target));
        Assert.Null(InfectionEventPlayer.Admit(2, null, InfectionSide.Infected, InfectionSide.Infected));
        Assert.Null(InfectionEventPlayer.Admit(2, 102, InfectionSide.Infected, InfectionSide.Guard));
        Assert.NotEqual(target, InfectionEventPlayer.Admit(2, 202, InfectionSide.Infected, InfectionSide.Infected));
    }
}
