using CaorenCup.Contracts;
using CaorenCup.Contracts.MatchRuntime;
using CaorenCup.Core;
using CaorenCup.Features;
using CaorenCup.Gamemodes.Chaos;
using CaorenCup.Gamemodes.Competitive;
using CaorenCup.Gamemodes.Deathmatch;
using CaorenCup.Gamemodes.Infection;
using CaorenCup.Gamemodes.Random;
using CaorenCup.Gamemodes.Rush;
using CaorenCup.Gamemodes.Unbalanced;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

[Collection("Game mode state")]
public sealed class MatchPreparationTests
{
    [Fact]
    public void Exercises_do_not_publish_or_touch_the_current_match_or_random_stream()
    {
        int calls = 0, draws = 0;
        void Report(MatchReview _) => calls++;
        void Finish(string _) => calls++;
        void Record(string mode, string id, string name, int amount) => calls++;
        var untouched = new RandomMatch(shuffle: _ => draws++, roll: () => { draws++; return .5; });
        untouched.Start();
        untouched.ObservePlayer(new("real", "owner", 2));
        untouched.BeginRound(1, ["real"]);
        var priorDraws = draws;
        var before = untouched.View("real", true)!;
        MatchJournal.Report += Report;
        MatchJournal.Finished += Finish;
        MatchJournal.Objective += Record;
        try
        {
            RandomMatch.RehearseStore();
            RandomMatch.RehearseDamageLedger();
            RandomMatch.RehearseRound();
            ChaosPlugin.RehearseDraw();
            ChaosPlugin.RehearseDamage();
            ModifierRound.RehearseDamage();
            ChaosPlugin.RehearseGuardedHit();
            ChaosPlugin.RehearseIceAssist();
            ChaosPlugin.RehearseScore();
            InfectionRehearsal.Round();
            InfectionRehearsal.Hud();
            DeathmatchPlugin.RehearseSpawn();
            UnbalancedModeProvider.RehearsePurchase();
            CaorenCup.Effects.EffectsDispatcher.Rehearse();
            var competitive = new CompetitiveGameModeProvider();
            Assert.True(competitive.Preparation.Advance("preview"));
            var rush = new RushGameModeProvider();
            Assert.True(rush.Preparation.Advance("preview"));
        }
        finally
        {
            MatchJournal.Report -= Report;
            MatchJournal.Finished -= Finish;
            MatchJournal.Objective -= Record;
        }
        Assert.Equal(0, calls);
        Assert.Equal(priorDraws, draws);
        var after = untouched.View("real", true)!;
        Assert.Equal(before.Revision, after.Revision);
        Assert.Equal(before.Coupons, after.Coupons);
        Assert.Equal(before.Offers, after.Offers);
        Assert.True(untouched.Trading);
        Assert.Null(untouched.LastReport);
    }

    [Fact]
    public void Step_is_non_reentrant_and_failure_retries_only_in_a_new_match()
    {
        int starts = 0;
        bool nested = false;
        WarmupPlan plan = null!;
        plan = new([() =>
        {
            nested = plan.Advance("one");
            if (++starts == 1) throw new InvalidOperationException("expected failure");
        }]);
        Assert.True(plan.Advance("one"));
        Assert.False(nested);
        Assert.False(plan.Advance("one"));
        Assert.True(plan.Advance("two"));
        Assert.True(plan.Advance("two"));
        Assert.True(plan.Complete);
        Assert.False(plan.Advance("three"));
        Assert.Equal(2, starts);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(20, 1)]
    public void Only_registered_provider_in_an_active_warmup_can_advance(int seconds, int expected)
    {
        int calls = 0;
        var provider = new TestMode(() => calls++);
        CaorenCupPracticeState.EnterSleep();
        CaorenCupGameModeRegistry.Register(provider);
        try
        {
            Action? expire = null;
            using var runtime = new GameModeRuntime(new ManagedCvarScope(), (_, action) => expire = action,
                _ => { }, () => "de_dust2", _ => { });
            Assert.True(runtime.SelectMode(provider.Descriptor.Id).Success);
            Assert.True(runtime.Start(warmupSeconds: seconds).Success);
            runtime.PrepareNext(null);
            Assert.Equal(expected, calls);
            CaorenCupGameModeRegistry.Unregister(provider);
            runtime.PrepareNext(null);
            Assert.Equal(expected, calls);
            CaorenCupGameModeRegistry.Register(provider);
            expire!();
            Assert.Equal(GameModeLifecycleState.Live, runtime.State.Lifecycle);
            runtime.PrepareNext(null);
            Assert.Equal(expected, calls);
            runtime.Dispose();
            runtime.PrepareNext(null);
            Assert.Equal(expected, calls);
        }
        finally { CaorenCupGameModeRegistry.Unregister(provider); }
    }

    [Fact]
    public void A_cancelled_or_unloaded_match_cannot_reach_another_step_on_the_next_map()
    {
        int count = 0;
        var original = new TestMode(() => count++);
        var replacement = new TestMode(() => count += 10);
        CaorenCupPracticeState.EnterSleep();
        CaorenCupGameModeRegistry.Register(original);
        var callbacks = new Queue<Action>();
        using var runtime = new GameModeRuntime(new ManagedCvarScope(), (_, action) => callbacks.Enqueue(action),
            _ => { }, () => "de_dust2", _ => { });
        try
        {
            Assert.True(runtime.SelectMode(original.Descriptor.Id).Success);
            Assert.True(runtime.Start().Success);
            runtime.PrepareNext(null);
            Assert.Equal(1, count);
            runtime.OnMapEnd();
            runtime.PrepareNext(null);
            CaorenCupGameModeRegistry.Unregister(original);
            CaorenCupGameModeRegistry.Register(replacement);
            runtime.OnMapStart();
            foreach (var callback in callbacks.ToArray()) callback();
            runtime.PrepareNext(null);
            Assert.Equal(1, count);
            Assert.True(runtime.SelectMode(replacement.Descriptor.Id).Success);
            Assert.True(runtime.Start().Success);
            for (int i = 0; i < 10; i++) runtime.PrepareNext(null);
            Assert.Equal(21, count);
            Assert.True(runtime.Stop().Success);
            runtime.PrepareNext(null);
            Assert.Equal(21, count);
        }
        finally
        {
            CaorenCupGameModeRegistry.Unregister(original);
            CaorenCupGameModeRegistry.Unregister(replacement);
        }
    }

    [Fact]
    public void Map_cache_reuses_only_identical_validated_bytes_and_never_an_old_native_mesh()
    {
        var bytes = File.ReadAllBytes(InfectionStockMaps.ReadTerritoryPath(AppContext.BaseDirectory, "de_dust2"));
        var cache = new InfectionMapPreparation();
        var map = cache.ReadProfile(bytes).Map;
        Assert.Same(map, cache.ReadProfile(bytes.ToArray()).Map);
        Assert.Throws<InvalidDataException>(() => cache.ReadProfile("broken"u8.ToArray()));
        Assert.NotSame(map, cache.ReadProfile([.. bytes, 32]).Map);
        cache.Clear();
        Assert.NotSame(map, cache.ReadProfile(bytes).Map);
    }

    private sealed class TestMode(Action enter) : ICaorenCupGameModeProvider, IWarmupParticipant
    {
        public WarmupPlan Preparation { get; } = new([enter, enter]);
        public GameModeDescriptor Descriptor { get; } = new("test-prepare", "test", "test", [], null, 20, []);
        public GameModeResult ValidateStart(GameModeStartRequest request, GameModeRuntimeContext context) => GameModeResult.Ok("");
        public GameModeResult OnWarmupStarted(GameModeRuntimeContext context) => GameModeResult.Ok("");
        public GameModeResult OnLiveStarted(GameModeRuntimeContext context) => GameModeResult.Ok("");
        public GameModeResult OnStopped(GameModeRuntimeContext context) => GameModeResult.Ok("");
    }
}
