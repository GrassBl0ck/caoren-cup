using CounterStrikeSharp.API.Core;

namespace CaorenCup.Contracts;

public sealed record AdminToolOption(string Label, bool Disabled, Action<CCSPlayerController> Invoke, bool Informational = false);

public interface ICaorenCupAdminToolMenu
{
    bool TryOpen(CCSPlayerController player, string title, IReadOnlyList<AdminToolOption> options);
    bool TryReplace(CCSPlayerController player, IReadOnlyList<AdminToolOption> pending, IReadOnlyList<AdminToolOption> options);
    bool TryClose(CCSPlayerController player);
}

public static class CaorenCupAdminToolMenuAccess
{
    private static ICaorenCupAdminToolMenu? _menu;

    public static ICaorenCupAdminToolMenu? TryGet() => Volatile.Read(ref _menu);

    public static void Publish(ICaorenCupAdminToolMenu menu)
    {
        if (Interlocked.CompareExchange(ref _menu, menu, null) is { } existing && !ReferenceEquals(existing, menu))
            throw new InvalidOperationException("管理员工具菜单已存在。");
    }

    public static void Withdraw(ICaorenCupAdminToolMenu menu) => Interlocked.CompareExchange(ref _menu, null, menu);
}
