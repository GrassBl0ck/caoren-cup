using CounterStrikeSharp.API.Core;

namespace CaotaiCup.Contracts;

public sealed record AdminToolOption(string Label, bool Disabled, Action<CCSPlayerController> Invoke, bool Informational = false);

public interface ICaotaiCupAdminToolMenu
{
    bool TryOpen(CCSPlayerController player, string title, IReadOnlyList<AdminToolOption> options);
    bool TryReplace(CCSPlayerController player, IReadOnlyList<AdminToolOption> pending, IReadOnlyList<AdminToolOption> options);
    bool TryClose(CCSPlayerController player);
}

public static class CaotaiCupAdminToolMenuAccess
{
    private static ICaotaiCupAdminToolMenu? _menu;

    public static ICaotaiCupAdminToolMenu? TryGet() => Volatile.Read(ref _menu);

    public static void Publish(ICaotaiCupAdminToolMenu menu)
    {
        if (Interlocked.CompareExchange(ref _menu, menu, null) is { } existing && !ReferenceEquals(existing, menu))
            throw new InvalidOperationException("管理员工具菜单已存在。");
    }

    public static void Withdraw(ICaotaiCupAdminToolMenu menu) => Interlocked.CompareExchange(ref _menu, null, menu);
}
