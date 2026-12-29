using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;

namespace CaorenCup.QOL.AdminConsole;

public sealed class AdminConsolePlugin : BasePlugin
{
    public override string ModuleName => "Caotai Cup Admin Console";
    public override string ModuleVersion => "2.8.7";

    public override void Load(bool hotReload)
    {
        // css_r belongs to match readiness. Only register the literal console command.
        AddCommand("r", "管理员控制台：r <服务器命令>", Forward);
    }

    private static void Forward(CCSPlayerController? player, CommandInfo command)
    {
        if (player is not { IsValid: true, IsBot: false }
            || command.CallingContext != CommandCallingContext.Console)
            return;

        if (!AdminManager.PlayerHasPermissions(player, "@css/rcon"))
        {
            CaorenCupChat.PrintToPlayerConsole(player, "需要 RCON 权限。");
            return;
        }

        var args = command.ArgString;
        if (string.IsNullOrWhiteSpace(args) || args.IndexOfAny(['\r', '\n', '\0']) >= 0)
        {
            CaorenCupChat.PrintToPlayerConsole(player, "用法：r <服务器命令>，例如 r bot_add");
            return;
        }

        // Keep admin logging and execution outside the network message time budget.
        var slot = player.Slot;
        var userId = player.UserId;
        var steamId = player.SteamID;
        Server.NextFrame(() =>
        {
            var caller = Utilities.GetPlayerFromSlot(slot);
            if (caller is not { IsValid: true, IsBot: false }
                || caller.UserId != userId || caller.SteamID != steamId
                || !AdminManager.PlayerHasPermissions(caller, "@css/rcon"))
                return;

            caller.ExecuteClientCommandFromServer("css_rcon " + args);
        });
    }
}
