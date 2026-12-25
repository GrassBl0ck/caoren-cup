using System.Reflection;
using System.Runtime.CompilerServices;
using CaorenCup.Gamemodes.Random;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class RandomCombatWarmupTests
{
    private const BindingFlags Declared = BindingFlags.DeclaredOnly | BindingFlags.Static | BindingFlags.Instance |
        BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly Action<CancellationToken, Action<RuntimeMethodHandle>> Prepare =
        typeof(CaorenCupRandomPlugin).GetMethod("PrepareCombatPaths", Declared)!
            .CreateDelegate<Action<CancellationToken, Action<RuntimeMethodHandle>>>();

    // Keep the reviewed contract independent of the implementation. Record is
    // deliberately present on two different owners with two different bodies.
    private static IEnumerable<(Type Owner, string Name)> Expected()
    {
        string[] plugin =
        [
            "TrackDamageOrigin", "PrepareCombatDamage", "FinishCombatDamage",
            "OnFreezeEnd", "TickThirdIntel", "TickReferenceBleed", "TickReferenceSmoke",
            "TickReferenceEntities", "EnsureReferenceNeutralChickens", "SyncSmokeVisuals",
            "TickSecondPassive", "TickReferenceGrenade", "ObserveReferencePosition",
            "TickReferenceSilence", "Ram", "SyncPlayerVisuals", "Status",
            "OnShot", "HearEnemy", "TraceMiss", "OnReferenceMedicTrace", "ApplyReferenceExtraTrajectories", "BreakCloak",
            "OnHurt", "Record", "DamageAttacker", "DamageWeapon", "DamageSource", "NearbyArmy",
            "ReferenceScavengeDamage", "ReserveInsurance", "CommitIncomingDamage", "RecordOpenings", "ApplyReferenceRewind",
            "ApplyEmergencyCard", "ArmorBuddy", "KineticHit", "ApplyReferenceBleed", "ApplyReferenceSwap",
            "OnDeath", "Award", "QueueReferenceRespawn", "KillSupplies", "TickFieldSupport",
            "GrowOnKill", "RescueTeam", "DeathSupplies"
        ];
        foreach (var name in plugin) yield return (typeof(CaorenCupRandomPlugin), name);
        foreach (var name in new[] { "CancelActiveChoices", "Record", "Usage", "TryReserve", "AwardPerformance" })
            yield return (typeof(RandomMatch), name);
    }

    [Fact]
    public void Every_target_resolves_once_and_can_be_prepared_without_an_engine_or_plugin_instance()
    {
        var expected = new List<RuntimeMethodHandle>();
        foreach (var (owner, name) in Expected())
        {
            var method = Assert.Single(owner.GetMember(name, MemberTypes.Method, Declared).Cast<MethodInfo>());
            Assert.Equal(owner, method.DeclaringType);
            Assert.False(method.IsAbstract || method.ContainsGenericParameters);
            expected.Add(method.MethodHandle);
        }
        Assert.Equal(52, expected.Distinct().Count());

        var prepared = new List<RuntimeMethodHandle>();
        Prepare(CancellationToken.None, handle =>
        {
            RuntimeHelpers.PrepareMethod(handle);
            prepared.Add(handle);
        });
        Assert.Equal(expected, prepared);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(46)]
    [InlineData(47)]
    [InlineData(48)]
    public void Cancellation_stops_at_the_next_method_including_the_owner_boundary(int limit)
    {
        using var stop = new CancellationTokenSource();
        var count = 0;
        if (limit == 0) stop.Cancel();
        Prepare(stop.Token, _ =>
        {
            if (++count == limit) stop.Cancel();
        });
        Assert.Equal(limit, count);
    }

    [Fact]
    public void A_failed_method_does_not_prevent_later_targets()
    {
        var attempts = 0;
        Prepare(CancellationToken.None, _ =>
        {
            if (++attempts == 3) throw new InvalidOperationException("simulated preparation failure");
        });
        Assert.Equal(Expected().Count(), attempts);
    }
}
