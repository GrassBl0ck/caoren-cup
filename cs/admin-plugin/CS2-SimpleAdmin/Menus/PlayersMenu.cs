using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Admin;
using System.Web;

namespace CS2_SimpleAdmin.Menus;

public static class PlayersMenu
{
    public static void OpenRealPlayersMenu(CCSPlayerController admin, string menuName, Action<CCSPlayerController, CCSPlayerController> onSelectAction, Func<CCSPlayerController, bool>? enableFilter = null)
    {
        OpenMenu(admin, menuName, onSelectAction, p => !p.IsBot);
    }

    public static void OpenAdminPlayersMenu(CCSPlayerController admin, string menuName, Action<CCSPlayerController, CCSPlayerController> onSelectAction, Func<CCSPlayerController?, bool>? enableFilter = null)
    {
        OpenMenu(admin, menuName, onSelectAction, p => AdminManager.GetPlayerAdminData(p)?.Flags.Count > 0);
    }

    public static void OpenAliveMenu(CCSPlayerController admin, string menuName, Action<CCSPlayerController, CCSPlayerController> onSelectAction, Func<CCSPlayerController, bool>? enableFilter = null)
    {
        OpenMenu(admin, menuName, onSelectAction, p => p.PlayerPawn?.Value?.LifeState == (int)LifeState_t.LIFE_ALIVE);
    }

    public static void OpenDeadMenu(CCSPlayerController admin, string menuName, Action<CCSPlayerController?, CCSPlayerController> onSelectAction, Func<CCSPlayerController, bool>? enableFilter = null)
    {
        OpenMenu(admin, menuName, onSelectAction, p => p.PlayerPawn?.Value?.LifeState != (int)LifeState_t.LIFE_ALIVE);
    }

    internal static bool CheckSelection(CCSPlayerController caller, CCSPlayerController target,
        int? userId, ulong account, Func<CCSPlayerController, bool>? filter)
    {
        if (target.IsValid && target.Connected == PlayerConnectedState.Connected &&
            target.UserId == userId && target.SteamID == account && (filter == null || filter(target)))
            return true;

        CaorenCup.Contracts.CaorenCupChat.Reply(caller, "目标已离开或状态已变化，请重新打开玩家列表。");
        return false;
    }

    public static void OpenMenu(CCSPlayerController admin, string menuName, Action<CCSPlayerController, CCSPlayerController> onSelectAction, Func<CCSPlayerController, bool>? enableFilter = null)
    {
        var menu = AdminMenu.CreateMenu(menuName);

        var players = Helper.GetValidPlayersWithBots();

        foreach (var player in players)
        {
            if (!player.IsValid || player.Connected != PlayerConnectedState.Connected ||
                (enableFilter != null && !enableFilter(player))) continue;

            var playerName = player.PlayerName.Length > 26 ? player.PlayerName[..26] : player.PlayerName;
            var userId = player.UserId;
            var account = player.SteamID;
            menu?.AddMenuOption(HttpUtility.HtmlEncode(playerName), (caller, _) =>
            {
                if (CheckSelection(caller, player, userId, account, enableFilter) && caller.CanTarget(player))
                    onSelectAction(caller, player);
            }, !admin.CanTarget(player));
        }

        if (menu != null) AdminMenu.OpenMenu(admin, menu);
    }
}