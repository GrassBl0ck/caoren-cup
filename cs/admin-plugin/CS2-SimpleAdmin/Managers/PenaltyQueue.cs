using Microsoft.Extensions.Logging;

namespace CS2_SimpleAdmin.Managers;

// Enqueue before leaving the command thread. Name-based removals can span several
// accounts, so reads, writes and their game-thread callbacks share one FIFO.
internal sealed class PenaltyQueue
{
    private readonly object _gate = new();
    private Task _tail = Task.CompletedTask;

    internal Task Enqueue(Func<Task> operation)
    {
        lock (_gate)
        {
            var previous = _tail;
            _tail = Task.Run(async () =>
            {
                try
                {
                    await previous;
                    await operation();
                }
                catch (Exception ex)
                {
                    CS2_SimpleAdmin._logger?.LogError($"Penalty operation failed: {ex}");
                }
            });
            return _tail;
        }
    }
}
