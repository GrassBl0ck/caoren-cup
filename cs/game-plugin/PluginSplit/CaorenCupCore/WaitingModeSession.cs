using CaorenCup.Contracts;
using CaorenCup.Features;

namespace CaorenCup.Core;

internal sealed class WaitingModeSession(ManagedCvarScope cvars, GameModeRuntimeContext context, ModeCvarLayers layers)
{
    private ICaorenCupWaitingModeProvider? _active;
    internal GameModeDescriptor? Running => _active?.Descriptor;

    internal GameModeResult SwitchTo(ICaorenCupWaitingModeProvider candidate)
    {
        if (ReferenceEquals(_active, candidate)) return GameModeResult.Ok($"当前已在{candidate.Descriptor.DisplayName}。");
        var previous = _active;
        var request = new GameModeStartRequest(candidate.Descriptor.Id, context.GetCurrentMap(), 0,
            new Dictionary<string, string>());
        GameModeResult valid;
        try { valid = candidate.ValidateStart(request, context); }
        catch (Exception ex) { return GameModeResult.Fail($"无法启用{candidate.Descriptor.DisplayName}：{ex.Message}"); }
        if (!valid.Success) return valid;

        var stopped = Stop();
        if (!stopped.Success || stopped.Pending) return stopped;
        var started = Start(candidate);
        if (started.Success) return started;

        // A failed switch must not discard a working waiting activity.
        if (previous is not null && _active is null)
        {
            var restored = Start(previous);
            if (!restored.Success) return GameModeResult.Fail($"{started.Message} 原模式也未能恢复：{restored.Message}");
        }
        return started;
    }

    private GameModeResult Start(ICaorenCupWaitingModeProvider provider)
    {
        // Retain ownership even if cleanup fails so the caller never starts another activity on top.
        _active = provider;
        GameModeResult result;
        try
        {
            layers.Begin(provider.Descriptor.ConfigFileName);
            ApplySettings(provider);
            result = provider.OnLiveStarted(context);
            if (result.Success && !result.Pending) return result;
        }
        catch (Exception ex) { result = GameModeResult.Fail(ex.Message); }
        var rollback = Stop();
        return GameModeResult.Fail(rollback.Success && !rollback.Pending ? result.Message : $"{result.Message} {rollback.Message}");
    }

    internal GameModeResult Stop()
    {
        if (_active is not { } provider) return GameModeResult.Ok("没有等人模式需要停止。");
        try
        {
            var result = provider.OnStopped(context);
            if (!result.Success || result.Pending) return result;
            ResetManaged(cvars, provider.Descriptor, context.ExecuteServerCommand);
            layers.End();
            _active = null;
            return result;
        }
        catch (Exception ex) { return GameModeResult.Fail($"无法停止{provider.Descriptor.DisplayName}：{ex.Message}"); }
    }

    internal GameModeResult DetachStaleProvider(out string? previousMode)
    {
        previousMode = null;
        if (_active is not { } provider || ReferenceEquals(CaorenCupGameModeRegistry.Find(provider.Descriptor.Id), provider))
            return GameModeResult.Ok("等人模式的注册未变化。");

        try
        {
            // The framework has unloaded this provider; do not call its callbacks again.
            ResetManaged(cvars, provider.Descriptor, context.ExecuteServerCommand);
            layers.End();
            _active = null;
            previousMode = provider.Descriptor.Id;
            return GameModeResult.Ok("已释放旧等人模式。");
        }
        catch (Exception ex)
        {
            return GameModeResult.Fail($"旧等人模式的设置无法恢复：{ex.Message}");
        }
    }

    internal GameModeResult Reapply()
    {
        if (_active is not { } provider) return GameModeResult.Ok("当前没有等人模式。");
        try
        {
            layers.Reapply();
            ApplySettings(provider);
            var result = provider.OnLiveStarted(context);
            if (result.Success) layers.FinishMapChange();
            return result;
        }
        catch (Exception ex) { return GameModeResult.Fail($"无法恢复{provider.Descriptor.DisplayName}：{ex.Message}"); }
    }

    private void ApplySettings(ICaorenCupWaitingModeProvider provider)
    {
        foreach (var setting in provider.Descriptor.Cvars)
        {
            string value = layers.DefaultFor(setting);
            layers.Track(setting.Name, value);
            cvars.Set(Owner(provider.Descriptor), setting.Name, value, setting.DefaultValue, context.ExecuteServerCommand);
        }
    }

    internal static void ResetManaged(ManagedCvarScope managed, GameModeDescriptor? waiting, Action<string> execute)
    {
        if (waiting is not null) managed.ResetOwner(Owner(waiting), execute);
    }

    private static string Owner(GameModeDescriptor descriptor) => $"waiting:{descriptor.Id}";
}
