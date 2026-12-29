using CounterStrikeSharp.API;
using CS2MiniGames.Framework;

namespace CS2MiniGames.Tests;

public sealed class MiniGameInputLifecycleTests
{
    [Fact]
    public void DelayedReadEmitsOneRepeatPerButtonAndPreservesCadence()
    {
        var tracker = new PlayerInputTracker();
        var held = PlayerButtons.Moveleft | PlayerButtons.Back;
        MiniGameAction[] expected = [MiniGameAction.MoveLeft, MiniGameAction.SoftDrop];

        Assert.Equal(expected, tracker.Read(held, TimeSpan.Zero));
        Assert.Equal(expected, tracker.Read(held, Ms(376)));
        Assert.Empty(tracker.Read(held, Ms(376)));
        Assert.Empty(tracker.Read(held, Ms(399)));
        Assert.Equal(expected, tracker.Read(held, Ms(400)));
    }

    [Fact]
    public void RepressingOneRotationButtonDoesNotRetriggerTheOther()
    {
        var tracker = new PlayerInputTracker();
        var both = PlayerButtons.Use | PlayerButtons.Reload;

        Assert.Equal(
            [MiniGameAction.RotateClockwise, MiniGameAction.RotateCounterClockwise],
            tracker.Read(both, TimeSpan.Zero));
        Assert.Empty(tracker.Read(PlayerButtons.Reload, Ms(1)));
        Assert.Equal([MiniGameAction.RotateClockwise], tracker.Read(both, Ms(2)));
    }

    [Fact]
    public void PlayersClosedInTheSameUpdateAreNotUpdatedAfterClosing()
    {
        var manager = new MiniGameManager();
        var first = new Session(1);
        var second = new Session(2);
        var staying = new Session(3);
        first.OnUpdate = second.OnUpdate = () =>
        {
            manager.Close(first.PlayerSlot);
            manager.Close(second.PlayerSlot);
        };
        Assert.True(manager.TryStart(first));
        Assert.True(manager.TryStart(second));
        Assert.True(manager.TryStart(staying));

        manager.UpdateAll(Ms(16));
        Assert.True(first.IsClosed && second.IsClosed);
        Assert.Equal(1, staying.Updates);
        Assert.Equal(1, first.Updates + second.Updates);
    }

    [Fact]
    public void SameSlotReplacementStartsUpdatingOnTheNextPass()
    {
        var manager = new MiniGameManager();
        var original = new Session(7);
        var replacement = new Session(original.PlayerSlot);
        original.OnUpdate = () =>
        {
            manager.Close(original.PlayerSlot);
            manager.TryStart(replacement);
        };
        Assert.True(manager.TryStart(original));

        manager.UpdateAll(Ms(16));
        Assert.True(original.IsClosed);
        Assert.True(manager.TryGet(original.PlayerSlot, out var active));
        Assert.Same(replacement, active);
        Assert.Equal(0, replacement.Updates);

        manager.UpdateAll(Ms(16));
        Assert.Equal(1, original.Updates);
        Assert.Equal(1, replacement.Updates);
    }

    private static TimeSpan Ms(int milliseconds) => TimeSpan.FromMilliseconds(milliseconds);

    private sealed class Session(int playerSlot) : IMiniGameSession
    {
        public int PlayerSlot { get; } = playerSlot;
        public bool IsClosed { get; private set; }
        public long Revision => Updates;
        public int Updates { get; private set; }
        public Action? OnUpdate { get; set; }
        public void HandleActions(IReadOnlyCollection<MiniGameAction> actions) { }
        public void Update(TimeSpan elapsed)
        {
            Updates++;
            OnUpdate?.Invoke();
        }
        public string Render() => string.Empty;
        public void Close() => IsClosed = true;
    }
}
