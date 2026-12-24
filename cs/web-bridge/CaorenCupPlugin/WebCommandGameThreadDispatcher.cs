using CaorenCup.Contracts.MatchRuntime;

namespace CaorenCupPlugin;

internal enum PluginCommandTransactionDisposition
{
    Applied,
    Rejected,
    Deferred
}

internal static class GameThreadApplicationScheduler
{
    public static Action<Action> HibernationSafeServerSchedule =>
        CounterStrikeSharp.API.Server.NextWorldUpdate;

    public static Task ScheduleAsync(Action<Action> schedule, Action application)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            schedule(() =>
            {
                try
                {
                    application();
                    completion.TrySetResult();
                }
                catch (Exception ex)
                {
                    completion.TrySetException(ex);
                }
            });
        }
        catch (Exception ex)
        {
            completion.TrySetException(ex);
        }

        return completion.Task;
    }
}

internal static class WebCommandGameThreadDispatcher
{
    private static readonly HashSet<string> BlockedStateMutationTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "RESET_LIVE_MATCH_STATS",
        "MATCH_RUNTIME_COMMAND",
    };

    private static readonly HashSet<string> RetiredCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "CONFIGURE_DUEL_MODE",
        "APPLY_TEAM_ASSIGNMENTS",
        "CLEAR_TEAM_ASSIGNMENTS",
    };

    public static bool IsRetiredCommand(PluginCommand command) =>
        RetiredCommands.Contains(command.Type ?? string.Empty);

    public static Task<PluginCommandTransactionDisposition> ScheduleTransactionAsync(
        Action<Action> schedule,
        PluginCommand command,
        Func<bool> readLocalMatchActive,
        Func<PluginCommand, Task<bool>> application,
        Func<bool>? canStopLocalInfection = null)
    {
        var completion = new TaskCompletionSource<PluginCommandTransactionDisposition>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            schedule(() =>
            {
                try
                {
                    if (IsRetiredCommand(command) ||
                        ((IsMatchControlPluginCommand(command) ||
                          command.Type?.StartsWith("GAME_MODE_", StringComparison.OrdinalIgnoreCase) == true) &&
                         readLocalMatchActive() &&
                         !(string.Equals(command.Type, "GAME_MODE_STOP", StringComparison.OrdinalIgnoreCase) &&
                           canStopLocalInfection?.Invoke() == true)))
                    {
                        completion.TrySetResult(PluginCommandTransactionDisposition.Rejected);
                        return;
                    }

                    var applicationTask = application(command);
                    _ = CompleteApplicationAsync(applicationTask, completion);
                }
                catch (Exception ex)
                {
                    completion.TrySetException(ex);
                }
            });
        }
        catch (Exception ex)
        {
            completion.TrySetException(ex);
        }

        return completion.Task;
    }

    public static Task<bool> ScheduleDelayedExecution(
        Action<Action> schedule,
        Func<bool> execution)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentNullException.ThrowIfNull(execution);

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            schedule(() =>
            {
                try
                {
                    completion.TrySetResult(execution());
                }
                catch (Exception ex)
                {
                    completion.TrySetException(ex);
                }
            });
        }
        catch (Exception ex)
        {
            completion.TrySetException(ex);
        }

        return completion.Task;
    }

    public static bool IsBlockedByCaorenRuntime(PluginCommand command, bool runtimeActive)
    {
        if (!runtimeActive) return false;
        if (string.Equals(
                command.Type,
                FormalMatchRuntime.WebCommandType,
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return IsMatchControlPluginCommand(command);
    }

    public static bool IsMatchControlPluginCommand(PluginCommand command)
    {
        if (IsRetiredCommand(command) || BlockedStateMutationTypes.Contains(command.Type ?? string.Empty)) return true;
        if (!string.Equals(command.Type, "EXECUTE_SERVER_COMMAND", StringComparison.OrdinalIgnoreCase) ||
            command.Payload.ValueKind != System.Text.Json.JsonValueKind.Object ||
            !command.Payload.TryGetProperty("command", out var serverCommandElement) ||
            serverCommandElement.ValueKind != System.Text.Json.JsonValueKind.String)
        {
            return false;
        }

        return IsMatchControlServerCommand(serverCommandElement.GetString()?.Trim() ?? string.Empty);
    }

    private static bool IsMatchControlServerCommand(string serverCommand)
    {
        var commandName = serverCommand
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault() ?? string.Empty;
        return string.Equals(commandName, "changelevel", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(commandName, "host_workshop_map", StringComparison.OrdinalIgnoreCase) ||
            commandName.StartsWith("mp_", StringComparison.OrdinalIgnoreCase) ||
            commandName.StartsWith("sv_showimpacts", StringComparison.OrdinalIgnoreCase);
    }

    public static bool TryExecuteServerCommand(
        string serverCommand,
        Func<bool> readLocalMatchActive,
        Action execution)
    {
        if (IsMatchControlServerCommand(serverCommand) && readLocalMatchActive())
        {
            return false;
        }

        execution();
        return true;
    }

    private static async Task CompleteApplicationAsync(
        Task<bool> applicationTask,
        TaskCompletionSource<PluginCommandTransactionDisposition> completion)
    {
        try
        {
            var applied = await applicationTask;
            completion.TrySetResult(applied
                ? PluginCommandTransactionDisposition.Applied
                : PluginCommandTransactionDisposition.Deferred);
        }
        catch (Exception ex)
        {
            completion.TrySetException(ex);
        }
    }
}
