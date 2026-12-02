using CaorenCupPlugin;
using System.Reflection;
using System.Text.Json;
using Xunit;

namespace CaorenCupPlugin.Tests;

public sealed class FinalReviewFixTests
{
    [Fact]
    public void Production_game_thread_scheduler_runs_during_server_hibernation()
    {
        var schedulerType = typeof(PluginCommand).Assembly
            .GetType("CaorenCupPlugin.GameThreadApplicationScheduler");
        Assert.NotNull(schedulerType);
        var property = schedulerType!.GetProperty(
            "HibernationSafeServerSchedule",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.NotNull(property);

        var schedule = Assert.IsType<Action<Action>>(property!.GetValue(null));

        Assert.Equal("NextWorldUpdate", schedule.Method.Name);
        Assert.Equal("CounterStrikeSharp.API.Server", schedule.Method.DeclaringType?.FullName);
    }

    [Fact]
    public void Production_map_start_lifecycle_scheduler_runs_during_server_hibernation()
    {
        var property = typeof(global::CaorenCupPlugin.CaorenCupPlugin).GetProperty(
            "MapStartLifecycleSchedule",
            BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(property);

        var schedule = Assert.IsType<Action<Action>>(property!.GetValue(null));
        var onMapStart = typeof(global::CaorenCupPlugin.CaorenCupPlugin).GetMethod(
            "OnMapStart",
            BindingFlags.Instance | BindingFlags.NonPublic);
        var getterToken = BitConverter.GetBytes(property.GetMethod!.MetadataToken);
        var onMapStartIl = onMapStart?.GetMethodBody()?.GetILAsByteArray();

        Assert.Equal("NextWorldUpdate", schedule.Method.Name);
        Assert.Equal("CounterStrikeSharp.API.Server", schedule.Method.DeclaringType?.FullName);
        Assert.NotNull(onMapStartIl);
        Assert.True(onMapStartIl.AsSpan().IndexOf(getterToken) >= 0);
    }

    [Fact]
    public void Heartbeat_response_started_before_cleanup_cannot_rebind_after_a_new_response()
    {
        var order = CreateHeartbeatResponseOrder();
        var stalePreCleanupResponse = InvokeLong(order, "NextRequestSequence");
        Invoke(order, "BeginBarrier");
        var freshPostCleanupResponse = InvokeLong(order, "NextRequestSequence");

        Assert.False(InvokeBool(order, "TryAccept", stalePreCleanupResponse));
        Assert.True(InvokeBool(order, "TryAccept", freshPostCleanupResponse));
        Assert.False(InvokeBool(order, "TryAccept", stalePreCleanupResponse));
    }

    [Fact]
    public void Older_heartbeat_response_is_rejected_after_a_newer_response_was_applied()
    {
        var order = CreateHeartbeatResponseOrder();
        var olderResponse = InvokeLong(order, "NextRequestSequence");
        var newerResponse = InvokeLong(order, "NextRequestSequence");

        Assert.True(InvokeBool(order, "TryAccept", newerResponse));
        Assert.False(InvokeBool(order, "TryAccept", olderResponse));
    }

    [Fact]
    public void Heartbeat_request_generation_is_invalidated_by_the_next_barrier()
    {
        var order = CreateHeartbeatResponseOrder();
        var request = InvokeResult(order, "NextRequest");
        Assert.NotNull(request);
        var generation = Assert.IsType<long>(ReadProperty(request!, "BarrierGeneration"));

        Assert.True(InvokeBool(order, "IsCurrentGeneration", generation));

        Invoke(order, "BeginBarrier");

        Assert.False(InvokeBool(order, "IsCurrentGeneration", generation));
    }

    [Fact]
    public async Task Rejected_heartbeat_state_still_awaits_its_command_processor()
    {
        var processorType = typeof(PluginCommand).Assembly
            .GetType("CaorenCupPlugin.HeartbeatResponseProcessor");
        Assert.NotNull(processorType);
        var processMethod = processorType!.GetMethod(
            "ProcessAsync",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.NotNull(processMethod);
        var response = new PluginHeartbeatResponse
        {
            Commands =
            [
                new PluginCommand
                {
                    Id = "queued-before-barrier",
                    Type = "RESET_LIVE_MATCH_STATS",
                    Payload = JsonSerializer.SerializeToElement(new { })
                }
            ]
        };
        var processedCommandIds = new List<string?>();
        Func<Task<bool>> rejectState = () => Task.FromResult(false);
        Func<PluginCommand, Task> processCommand = command =>
        {
            processedCommandIds.Add(command.Id);
            return Task.CompletedTask;
        };

        var processing = Assert.IsType<Task<bool>>(processMethod!.Invoke(
            null,
            [response, rejectState, processCommand]));

        Assert.False(await processing);
        Assert.Equal(["queued-before-barrier"], processedCommandIds);
    }

    [Fact]
    public async Task Heartbeat_processor_passes_state_disposition_to_commands_after_classification()
    {
        var response = new PluginHeartbeatResponse
        {
            MatchId = "taken-over-match-a",
            Commands = [CreateServerCommand("mp_restartgame 1", "old-a-restart")]
        };
        var events = new List<string>();
        Func<Task<HeartbeatResponseDisposition>> classifier = () =>
        {
            events.Add("state");
            return Task.FromResult(HeartbeatResponseDisposition.Stale);
        };
        Func<PluginHeartbeatResponse?, HeartbeatResponseDisposition, Task> handler =
            (state, disposition) =>
            {
                events.Add($"commands:{state?.Commands?[0].Id}:{disposition}");
                return Task.CompletedTask;
            };

        var disposition = await HeartbeatResponseProcessor.ProcessTransactionAsync(
            response,
            classifier,
            handler);

        Assert.Equal(["state", "commands:old-a-restart:Stale"], events);
        Assert.Equal(HeartbeatResponseDisposition.Stale, disposition);
    }

    [Fact]
    public void Production_heartbeat_path_owns_the_transaction_gate_and_returns_a_disposition()
    {
        var pluginType = typeof(global::CaorenCupPlugin.CaorenCupPlugin);
        var gateField = pluginType.GetField(
            "_heartbeatCommandTransactions",
            BindingFlags.Instance | BindingFlags.NonPublic);
        var classifier = pluginType.GetMethod(
            "ApplyHeartbeatStateOnGameThread",
            BindingFlags.Instance | BindingFlags.NonPublic);
        var applyAndAck = pluginType.GetMethod(
            "TryApplyAndAckPluginCommandAsync",
            BindingFlags.Instance | BindingFlags.NonPublic);
        var acknowledge = pluginType.GetMethod(
            "AckCommandAsync",
            BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.NotNull(gateField);
        Assert.Equal("HeartbeatCommandTransactionGate", gateField!.FieldType.Name);
        Assert.NotNull(classifier);
        Assert.Equal(typeof(HeartbeatResponseDisposition), classifier!.ReturnType);
        Assert.NotNull(applyAndAck);
        Assert.Equal(typeof(Task<PluginCommandExecutionResult>), applyAndAck!.ReturnType);
        Assert.NotNull(acknowledge);
        Assert.Equal(typeof(Task<bool>), acknowledge!.ReturnType);
    }

    [Fact]
    public async Task Expired_response_rejects_and_acks_match_control_without_applying_it()
    {
        var gate = CreateHeartbeatCommandTransactionGate();
        var response = new PluginHeartbeatResponse
        {
            MatchId = "taken-over-match-a",
            Commands =
            [
                new PluginCommand
                {
                    Id = "old-a-configure",
                    Type = "RESET_LIVE_MATCH_STATS",
                    Payload = JsonSerializer.SerializeToElement(new { })
                }
            ]
        };
        var events = new List<string>();
        Func<HeartbeatPluginCommand, Task<PluginCommandExecutionResult>> applyAndAck = command =>
        {
            events.Add($"apply:{command.Id}");
            events.Add($"ack:{command.Id}");
            return Task.FromResult(PluginCommandExecutionResult.Completed);
        };
        Func<PluginCommand, Task<bool>> rejectAndAck = command =>
        {
            events.Add($"reject:{command.Id}");
            events.Add($"ack:{command.Id}");
            return Task.FromResult(true);
        };
        Func<PluginCommand, Task<bool>> ackOnly = _ => Task.FromResult(true);

        await InvokeTask(
            gate,
            "ProcessResponseAsync",
            response,
            ReadEnum("CaorenCupPlugin.HeartbeatResponseDisposition", "Expired"),
            applyAndAck,
            rejectAndAck,
            ackOnly,
            0L);

        Assert.Equal(["reject:old-a-configure", "ack:old-a-configure"], events);
        Assert.Equal(0, ReadInt(gate, "DeferredCount"));
    }

    [Fact]
    public async Task Safe_response_match_control_waits_then_applies_and_acks_in_order()
    {
        var gate = CreateHeartbeatCommandTransactionGate();
        var response = new PluginHeartbeatResponse
        {
            MatchId = "safe-match-b",
            Commands =
            [
                new PluginCommand
                {
                    Id = "safe-b-configure",
                    Type = "RESET_LIVE_MATCH_STATS",
                    Payload = JsonSerializer.SerializeToElement(new { })
                },
                CreateServerCommand("mp_restartgame 1", "safe-b-restart")
            ]
        };
        var events = new List<string>();
        var sources = new List<(string? MatchId, long Generation)>();
        Func<HeartbeatPluginCommand, Task<PluginCommandExecutionResult>> applyAndAck = command =>
        {
            sources.Add((command.HeartbeatMatchId, command.BarrierGeneration));
            events.Add($"apply:{command.Id}");
            events.Add($"ack:{command.Id}");
            return Task.FromResult(PluginCommandExecutionResult.Completed);
        };
        Func<PluginCommand, Task<bool>> rejectAndAck = command =>
        {
            events.Add($"reject:{command.Id}");
            events.Add($"ack:{command.Id}");
            return Task.FromResult(true);
        };
        Func<PluginCommand, Task<bool>> ackOnly = _ => Task.FromResult(true);

        await InvokeTask(
            gate,
            "ProcessResponseAsync",
            response,
            ReadEnum("CaorenCupPlugin.HeartbeatResponseDisposition", "Deferred"),
            applyAndAck,
            rejectAndAck,
            ackOnly,
            42L);

        Assert.Empty(events);
        Assert.Equal(2, ReadInt(gate, "DeferredCount"));

        await InvokeTask(
            gate,
            "DrainAsync",
            (Func<bool>)(() => true),
            applyAndAck,
            ackOnly);

        Assert.Equal(
            [
                "apply:safe-b-configure",
                "ack:safe-b-configure",
                "apply:safe-b-restart",
                "ack:safe-b-restart"
            ],
            events);
        Assert.Equal(
            [("safe-match-b", 42L), ("safe-match-b", 42L)],
            sources);
        Assert.Equal(0, ReadInt(gate, "DeferredCount"));
    }

    [Fact]
    public async Task Retransmitted_deferred_command_is_queued_and_applied_only_once()
    {
        var gate = CreateHeartbeatCommandTransactionGate();
        var response = new PluginHeartbeatResponse
        {
            MatchId = "safe-match-b",
            Commands = [CreateServerCommand("mp_restartgame 1", "safe-b-restart")]
        };
        var events = new List<string>();
        Func<HeartbeatPluginCommand, Task<PluginCommandExecutionResult>> applyAndAck = command =>
        {
            events.Add($"apply:{command.Id}");
            events.Add($"ack:{command.Id}");
            return Task.FromResult(PluginCommandExecutionResult.Completed);
        };
        Func<PluginCommand, Task<bool>> rejectAndAck = _ => Task.FromResult(true);
        Func<PluginCommand, Task<bool>> ackOnly = _ => Task.FromResult(true);
        var deferred = ReadEnum("CaorenCupPlugin.HeartbeatResponseDisposition", "Deferred");

        await InvokeTask(gate, "ProcessResponseAsync", response, deferred, applyAndAck, rejectAndAck, ackOnly, 0L);
        await InvokeTask(gate, "ProcessResponseAsync", response, deferred, applyAndAck, rejectAndAck, ackOnly, 0L);

        Assert.Equal(1, ReadInt(gate, "DeferredCount"));

        await InvokeTask(gate, "DrainAsync", (Func<bool>)(() => true), applyAndAck, ackOnly);

        Assert.Equal(["apply:safe-b-restart", "ack:safe-b-restart"], events);
        Assert.Equal(0, ReadInt(gate, "DeferredCount"));
    }

    [Fact]
    public async Task Concurrent_heartbeat_command_transactions_are_serialized_in_arrival_order()
    {
        var gate = new HeartbeatCommandTransactionGate();
        var firstResponse = new PluginHeartbeatResponse
        {
            Commands = [CreateServerCommand("mp_restartgame 1", "first-command")]
        };
        var secondResponse = new PluginHeartbeatResponse
        {
            Commands = [CreateServerCommand("mp_roundtime 2", "second-command")]
        };
        var firstApplyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstApply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Func<HeartbeatPluginCommand, Task<PluginCommandExecutionResult>> applyAndAck = async command =>
        {
            if (command.Id == "first-command")
            {
                firstApplyStarted.TrySetResult();
                await releaseFirstApply.Task;
            }
            return PluginCommandExecutionResult.Completed;
        };
        Func<PluginCommand, Task<bool>> acknowledge = _ => Task.FromResult(true);

        var first = gate.ProcessResponseAsync(
            firstResponse,
            HeartbeatResponseDisposition.Ready,
            applyAndAck,
            acknowledge,
            acknowledge);
        await firstApplyStarted.Task;
        var second = gate.ProcessResponseAsync(
            secondResponse,
            HeartbeatResponseDisposition.Deferred,
            applyAndAck,
            acknowledge,
            acknowledge);
        await Task.Yield();

        Assert.False(second.IsCompleted);

        releaseFirstApply.TrySetResult();
        await Task.WhenAll(first, second);
        Assert.Equal(1, gate.DeferredCount);
    }

    [Fact]
    public async Task Delayed_server_command_completion_waits_for_the_actual_timer_callback()
    {
        Action? delayedCallback = null;
        var executionCount = 0;

        var completion = WebCommandGameThreadDispatcher.ScheduleDelayedExecution(
            callback => delayedCallback = callback,
            () =>
            {
                executionCount++;
                return true;
            });

        Assert.NotNull(delayedCallback);
        Assert.False(completion.IsCompleted);
        Assert.Equal(0, executionCount);

        delayedCallback!();

        Assert.True(await completion);
        Assert.Equal(1, executionCount);
    }

    [Fact]
    public void Production_delayed_server_command_path_returns_the_awaitable_completion()
    {
        var pluginType = typeof(global::CaorenCupPlugin.CaorenCupPlugin);
        var apply = pluginType.GetMethod(
            "ApplyPluginCommandOnGameThreadAsync",
            BindingFlags.Instance | BindingFlags.NonPublic);
        var execute = pluginType.GetMethod(
            "ExecuteAllowedServerCommandAsync",
            BindingFlags.Instance | BindingFlags.NonPublic);
        var delayed = typeof(WebCommandGameThreadDispatcher).GetMethod(
            "ScheduleDelayedExecution",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        var sourceCurrent = pluginType.GetMethod(
            "IsHeartbeatCommandSourceCurrent",
            BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.NotNull(apply);
        Assert.NotNull(execute);
        Assert.NotNull(delayed);
        Assert.NotNull(sourceCurrent);
        Assert.Equal(typeof(Task<bool>), apply!.ReturnType);
        Assert.Equal(typeof(Task<bool>), execute!.ReturnType);
        Assert.Equal(typeof(HeartbeatPluginCommand), apply.GetParameters()[0].ParameterType);
        Assert.Equal(typeof(HeartbeatPluginCommand), execute.GetParameters()[2].ParameterType);

        var applyIl = apply.GetMethodBody()?.GetILAsByteArray();
        var executeIl = execute.GetMethodBody()?.GetILAsByteArray();
        Assert.NotNull(applyIl);
        Assert.NotNull(executeIl);
        Assert.True(applyIl.AsSpan().IndexOf(BitConverter.GetBytes(execute.MetadataToken)) >= 0);
        Assert.True(executeIl.AsSpan().IndexOf(BitConverter.GetBytes(delayed!.MetadataToken)) >= 0);
        var sourceCurrentToken = BitConverter.GetBytes(sourceCurrent!.MetadataToken);
        Assert.True(applyIl.AsSpan().IndexOf(sourceCurrentToken) >= 0);
        Assert.True(executeIl.AsSpan().IndexOf(sourceCurrentToken) >= 0);
    }

    [Fact]
    public async Task Ack_failure_retries_only_ack_without_reapplying_the_command()
    {
        var gate = new HeartbeatCommandTransactionGate();
        var response = new PluginHeartbeatResponse
        {
            Commands = [CreateServerCommand("mp_restartgame 1", "ack-retry-command")]
        };
        var applicationCount = 0;
        var ackOnlyCount = 0;
        Func<HeartbeatPluginCommand, Task<PluginCommandExecutionResult>> applyAndAck = _ =>
        {
            applicationCount++;
            return Task.FromResult(PluginCommandExecutionResult.FinalizedAwaitingAck);
        };
        Func<PluginCommand, Task<bool>> ackOnly = _ =>
        {
            ackOnlyCount++;
            return Task.FromResult(true);
        };

        await gate.ProcessResponseAsync(
            response,
            HeartbeatResponseDisposition.Ready,
            applyAndAck,
            _ => Task.FromResult(true),
            ackOnly);

        Assert.Equal(1, applicationCount);
        Assert.Equal(1, gate.DeferredCount);

        await gate.DrainAsync(() => true, applyAndAck, ackOnly);

        Assert.Equal(1, applicationCount);
        Assert.Equal(1, ackOnlyCount);
        Assert.Equal(0, gate.DeferredCount);
    }

    [Fact]
    public async Task Deferred_command_retransmitted_by_stale_response_is_not_rejected_or_acked_early()
    {
        var gate = new HeartbeatCommandTransactionGate();
        var response = new PluginHeartbeatResponse
        {
            MatchId = "safe-match-b",
            Commands = [CreateServerCommand("mp_restartgame 1", "deferred-retransmit")]
        };
        var staleRetransmission = new PluginHeartbeatResponse
        {
            MatchId = "taken-over-match-a",
            Commands = response.Commands
        };
        var applicationCount = 0;
        var rejectionCount = 0;
        var ackOnlyCount = 0;
        HeartbeatPluginCommand? appliedCommand = null;
        Func<HeartbeatPluginCommand, Task<PluginCommandExecutionResult>> applyAndAck = command =>
        {
            appliedCommand = command;
            applicationCount++;
            return Task.FromResult(PluginCommandExecutionResult.Completed);
        };
        Func<PluginCommand, Task<bool>> rejectAndAck = _ =>
        {
            rejectionCount++;
            return Task.FromResult(true);
        };
        Func<PluginCommand, Task<bool>> ackOnly = _ =>
        {
            ackOnlyCount++;
            return Task.FromResult(true);
        };

        await gate.ProcessResponseAsync(
            response,
            HeartbeatResponseDisposition.Deferred,
            applyAndAck,
            rejectAndAck,
            ackOnly,
            7L);
        await gate.ProcessResponseAsync(
            staleRetransmission,
            HeartbeatResponseDisposition.Stale,
            applyAndAck,
            rejectAndAck,
            ackOnly,
            8L);

        Assert.Equal(0, applicationCount);
        Assert.Equal(0, rejectionCount);
        Assert.Equal(0, ackOnlyCount);
        Assert.Equal(1, gate.DeferredCount);

        await gate.DrainAsync(() => true, applyAndAck, ackOnly);

        Assert.Equal(1, applicationCount);
        Assert.NotNull(appliedCommand);
        Assert.Equal("safe-match-b", appliedCommand!.HeartbeatMatchId);
        Assert.Equal(7L, appliedCommand.BarrierGeneration);
        Assert.Equal(0, rejectionCount);
        Assert.Equal(0, ackOnlyCount);
        Assert.Equal(0, gate.DeferredCount);
    }

    [Fact]
    public async Task Same_batch_delayed_commands_are_all_registered_before_waiting_for_completion()
    {
        var gate = new HeartbeatCommandTransactionGate();
        var response = new PluginHeartbeatResponse
        {
            Commands =
            [
                CreateServerCommand("mp_freezetime 3", "delayed-first"),
                CreateServerCommand("mp_roundtime 2", "delayed-second"),
                CreateServerCommand("mp_restartgame 1", "delayed-third")
            ]
        };
        var registrations = new List<string?>();
        var completions = new Dictionary<string, TaskCompletionSource<PluginCommandExecutionResult>>(
            StringComparer.Ordinal);
        Func<HeartbeatPluginCommand, Task<PluginCommandExecutionResult>> applyAndAck = command =>
        {
            registrations.Add(command.Id);
            var completion = new TaskCompletionSource<PluginCommandExecutionResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            completions.Add(command.Id!, completion);
            return completion.Task;
        };
        Func<PluginCommand, Task<bool>> acknowledge = _ => Task.FromResult(true);

        var processing = gate.ProcessResponseAsync(
            response,
            HeartbeatResponseDisposition.Ready,
            applyAndAck,
            acknowledge,
            acknowledge);
        await Task.Yield();

        Assert.Equal(
            ["delayed-first", "delayed-second", "delayed-third"],
            registrations);

        foreach (var completion in completions.Values)
        {
            completion.TrySetResult(PluginCommandExecutionResult.Completed);
        }
        await processing;
    }

    [Fact]
    public async Task Deferred_batch_starts_every_application_before_awaiting_any_completion()
    {
        var gate = new HeartbeatCommandTransactionGate();
        var response = new PluginHeartbeatResponse
        {
            MatchId = "safe-match-b",
            Commands =
            [
                CreateServerCommand("mp_freezetime 3", "deferred-first"),
                CreateServerCommand("mp_roundtime 2", "deferred-second"),
                CreateServerCommand("mp_restartgame 1", "deferred-third")
            ]
        };
        var registrations = new List<string?>();
        var completions = new Dictionary<string, TaskCompletionSource<PluginCommandExecutionResult>>(
            StringComparer.Ordinal);
        Func<HeartbeatPluginCommand, Task<PluginCommandExecutionResult>> applyAndAck = command =>
        {
            registrations.Add(command.Id);
            var completion = new TaskCompletionSource<PluginCommandExecutionResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            completions.Add(command.Id!, completion);
            return completion.Task;
        };
        Func<PluginCommand, Task<bool>> acknowledge = _ => Task.FromResult(true);

        await gate.ProcessResponseAsync(
            response,
            HeartbeatResponseDisposition.Deferred,
            applyAndAck,
            acknowledge,
            acknowledge);

        var draining = gate.DrainAsync(() => true, applyAndAck, acknowledge);
        await Task.Yield();

        Assert.Equal(
            ["deferred-first", "deferred-second", "deferred-third"],
            registrations);

        foreach (var completion in completions.Values)
        {
            completion.TrySetResult(PluginCommandExecutionResult.Completed);
        }
        await draining;
        Assert.Equal(0, gate.DeferredCount);
    }

    [Fact]
    public void Command_ack_not_found_is_terminal_but_server_errors_remain_retryable()
    {
        var method = typeof(global::CaorenCupPlugin.CaorenCupPlugin).GetMethod(
            "IsTerminalCommandAckStatus",
            BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(method);

        Assert.True(Assert.IsType<bool>(method!.Invoke(
            null,
            [System.Net.HttpStatusCode.OK])));
        Assert.True(Assert.IsType<bool>(method.Invoke(
            null,
            [System.Net.HttpStatusCode.NotFound])));
        Assert.False(Assert.IsType<bool>(method.Invoke(
            null,
            [System.Net.HttpStatusCode.InternalServerError])));
    }

    private static PluginCommand CreateServerCommand(
        string serverCommand,
        string commandId = "server-command") => new()
    {
        Id = commandId,
        Type = "EXECUTE_SERVER_COMMAND",
        Payload = JsonSerializer.SerializeToElement(new { command = serverCommand })
    };

    private static object CreateHeartbeatResponseOrder()
    {
        var type = typeof(PluginCommand).Assembly.GetType("CaorenCupPlugin.HeartbeatResponseOrder");
        Assert.NotNull(type);
        var instance = Activator.CreateInstance(type!);
        Assert.NotNull(instance);
        return instance!;
    }

    private static object CreateHeartbeatCommandTransactionGate()
    {
        var type = typeof(PluginCommand).Assembly
            .GetType("CaorenCupPlugin.HeartbeatCommandTransactionGate");
        Assert.NotNull(type);
        var instance = Activator.CreateInstance(type!);
        Assert.NotNull(instance);
        return instance!;
    }

    private static object ReadEnum(string typeName, string value)
    {
        var type = typeof(PluginCommand).Assembly.GetType(typeName);
        Assert.NotNull(type);
        return Enum.Parse(type!, value);
    }

    private static async Task InvokeTask(object target, string methodName, params object?[] arguments)
    {
        var method = target.GetType().GetMethod(methodName);
        Assert.NotNull(method);
        var task = Assert.IsAssignableFrom<Task>(method!.Invoke(target, arguments));
        await task;
    }

    private static void Invoke(object target, string methodName, params object?[] arguments)
    {
        var method = target.GetType().GetMethod(methodName);
        Assert.NotNull(method);
        method.Invoke(target, arguments);
    }

    private static object? InvokeResult(object target, string methodName, params object?[] arguments)
    {
        var method = target.GetType().GetMethod(methodName);
        Assert.NotNull(method);
        return method!.Invoke(target, arguments);
    }

    private static long InvokeLong(object target, string methodName, params object?[] arguments)
    {
        var method = target.GetType().GetMethod(methodName);
        Assert.NotNull(method);
        return Assert.IsType<long>(method!.Invoke(target, arguments));
    }

    private static bool InvokeBool(object target, string methodName, params object?[] arguments)
    {
        var method = target.GetType().GetMethod(methodName);
        Assert.NotNull(method);
        return Assert.IsType<bool>(method!.Invoke(target, arguments));
    }

    private static int ReadInt(object target, string propertyName)
    {
        var property = target.GetType().GetProperty(propertyName);
        Assert.NotNull(property);
        return Assert.IsType<int>(property.GetValue(target));
    }

    private static object? ReadProperty(object target, string propertyName)
    {
        var property = target.GetType().GetProperty(propertyName);
        Assert.NotNull(property);
        return property!.GetValue(target);
    }
}
