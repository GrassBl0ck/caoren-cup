using CaorenCup.Gamemodes.Infection;
using Xunit;
using static CaorenCup.Gamemodes.Infection.InfectionReloadWindow;

namespace CaorenCup.GamePlugin.Tests;

public sealed class InfectionReloadWindowTests
{
    private const int Tick = 1000;
    private const float Interval = 1f / 64f;
    private const float Now = Tick * Interval;

    private static Gates AtTick(int tick) => new(new(tick, 0), new(tick, 0), tick * Interval);

    [Fact]
    public void Idle_reload_observer_skips_native_world_checks_before_and_after_think()
    {
        var observer = new InfectionReloadCss(_ => false);
        foreach (var post in new[] { false, true })
        {
            observer.ObserveFrame(null,
                () => throw new InvalidOperationException("Idle observer resolved the native world"),
                () => throw new InvalidOperationException("Idle observer read game rules"), post);
        }
    }

    [Theory]
    [InlineData(0.9f, 178)]
    [InlineData(0.8f, 158)]
    [InlineData(0.7f, 138)]
    public void Shortens_all_three_stock_reload_locks_with_conservative_rounding(float factor, int ticks)
    {
        var lease = TryLease(AtTick(Tick - 1), AtTick(Tick + 197), Tick, Now, Interval, factor);

        Assert.NotNull(lease);
        Assert.Equal(AtTick(Tick + ticks), lease.Value.Owned);
    }

    [Fact]
    public void No_bonus_or_an_existing_foreign_lock_does_not_open_a_lease()
    {
        var free = AtTick(Tick - 1);
        var native = AtTick(Tick + 197);
        Assert.Null(TryLease(free, native, Tick, Now, Interval, 1f));
        Assert.Null(TryLease(AtTick(Tick + 1), native, Tick, Now, Interval, 0.7f));
        Assert.Null(TryLease(free, native with { Pawn = Now + Interval }, Tick, Now, Interval, 0.7f));
    }

    [Fact]
    public void Cleanup_restores_stock_locks_but_does_not_overwrite_an_independent_change()
    {
        var free = AtTick(Tick - 1);
        var stock = AtTick(Tick + 197);
        var lease = TryLease(free, stock, Tick, Now, Interval, 0.7f)!.Value;
        var changed = lease.Owned with { Primary = new(Tick + 52, 0.5f) };

        Assert.Equal(stock, lease.Undo(lease.Owned, Tick, Now, sameActive: true, reloading: true));
        Assert.Equal(stock with { Primary = changed.Primary, Pawn = free.Pawn },
            lease.Undo(changed, Tick, Now, sameActive: false, reloading: true));
        Assert.Equal(free, lease.Undo(lease.Owned, Tick, Now, sameActive: true, reloading: false));
    }

    [Fact]
    public void World_fence_rejects_other_ticks_and_rounds_and_invalidates_on_suspend()
    {
        var original = new InfectionRoundId(300);
        var another = new InfectionRoundId(300);
        var fence = new InfectionReloadFence();

        fence.Open(Tick, original);
        Assert.False(fence.Consume(Tick, another));
        fence.Open(Tick, original);
        Assert.False(fence.Consume(Tick + 1, original));
        fence.Open(Tick, original);
        fence.Clear();
        Assert.False(fence.Consume(Tick, original));
        fence.Open(Tick, original);
        Assert.True(fence.Consume(Tick, original));
        Assert.False(fence.Consume(Tick, original));
    }

    [Fact]
    public void Bulk_fill_is_not_another_single_shell_stage()
    {
        Assert.False(Stage(true, true, true, true, 4, 1f, 2f));
        Assert.True(Stage(true, true, true, true, 1, 1f, 2f));
        Assert.False(Stage(true, false, true, true, 1, 1f, 2f));
    }
}
