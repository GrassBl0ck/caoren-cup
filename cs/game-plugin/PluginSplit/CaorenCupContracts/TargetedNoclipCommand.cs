using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;

namespace CaorenCup.Contracts;

public static class TargetedNoclipCommand
{
    private sealed record Registration(object Owner, CommandInfo.CommandCallback Callback);
    private static Registration? _registered;

    public static void Register(object owner, CommandInfo.CommandCallback callback)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(callback);
        if (Interlocked.CompareExchange(ref _registered, new(owner, callback), null) is { } existing &&
            !ReferenceEquals(existing.Owner, owner))
            throw new InvalidOperationException("目标 noclip 已有一个处理者。");
    }

    public static void Unregister(object owner)
    {
        if (Volatile.Read(ref _registered) is { } existing && ReferenceEquals(existing.Owner, owner))
            Interlocked.CompareExchange(ref _registered, null, existing);
    }

    public static bool TryInvoke(CCSPlayerController? player, CommandInfo info)
    {
        if (Volatile.Read(ref _registered) is not { } current) return false;
        current.Callback(player, info);
        return true;
    }
}
