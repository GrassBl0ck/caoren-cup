using CounterStrikeSharp.API.Core;
using Microsoft.Extensions.Logging;

namespace CaorenCup;

// Only group listeners that share the whole plugin lifetime.
// Keep registration order and isolate failures as separate CSS listeners do.
internal static class TickDispatch
{
    internal static void Register(BasePlugin plugin, params Listeners.OnTick[] callbacks)
    {
        plugin.RegisterListener<Listeners.OnTick>(() => Run(plugin.Logger, callbacks));
    }

    internal static void Run(ILogger logger, Listeners.OnTick[] callbacks)
    {
        foreach (var callback in callbacks)
        {
            try
            {
                callback();
            }
            catch (Exception error)
            {
                logger.LogError(error, "OnTick callback {Callback} failed", callback.Method.Name);
            }
        }
    }
}