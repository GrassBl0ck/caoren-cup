using CaorenCup.Contracts;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Translations;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.Utils;
using System.Text;
using CounterStrikeSharp.API.Modules.Entities;

namespace CS2_SimpleAdmin;

public partial class CS2_SimpleAdmin
{
    /// <summary>
    /// Sends a chat message only to admins that have chat permission.
    /// The message is encoded properly to handle UTF-8 characters.
    /// </summary>
    /// <param name="caller">The admin player sending the message, or null for console.</param>
    /// <param name="command">The command input containing the message.</param>
    [CommandHelper(1, "<message>")]
    [RequiresPermissions("@css/chat")]
    public void OnAdminToAdminSayCommand(CCSPlayerController? caller, CommandInfo command)
    {
        Helper.LogCommand(caller, command);

        var utf8BytesString = Encoding.UTF8.GetBytes(command.GetCommandString[command.GetCommandString.IndexOf(' ')..]);
        var utf8String = Encoding.UTF8.GetString(utf8BytesString);

        foreach (var player in Helper.GetValidPlayers()
                     .Where(p => AdminManager.PlayerHasPermissions(new SteamID(p.SteamID), "@css/chat")))
        {
            if (_localizer != null)
                CaorenCupChat.Send(CaorenCupChat.StripChatColors(_localizer["sa_adminchat_template_admin",
                    caller == null ? _localizer["sa_console"] : caller.PlayerName,
                    utf8String]), CaorenCupChatAudience.Group, player.PrintToChat);
        }
    }

    /// <summary>
    /// Sends a custom chat message to all players with color tags processed.
    /// </summary>
    /// <param name="caller">The admin or console sending the message.</param>
    /// <param name="command">The command input containing the message.</param>
    [CommandHelper(1, "<message>")]
    [RequiresPermissions("@css/chat")]
    public void OnAdminCustomSayCommand(CCSPlayerController? caller, CommandInfo command)
    {
        if (command.GetCommandString[command.GetCommandString.IndexOf(' ')..].Length == 0) return;

        var utf8BytesString = Encoding.UTF8.GetBytes(command.GetCommandString[command.GetCommandString.IndexOf(' ')..]);
        var utf8String = Encoding.UTF8.GetString(utf8BytesString);

        Helper.LogCommand(caller, command);

        foreach (var player in Helper.GetValidPlayers())
        {
            CaorenCupChat.Send(utf8String.ReplaceColorTags(), CaorenCupChatAudience.Global, player.PrintToChat);
        }
    }

    /// <summary>
    /// Sends a chat message to all players with localization prefix and color tags handled.
    /// </summary>
    /// <param name="caller">The admin or console sending the message.</param>
    /// <param name="command">The command input containing the message.</param>
    [CommandHelper(1, "<message>")]
    [RequiresPermissions("@css/chat")]
    public void OnAdminSayCommand(CCSPlayerController? caller, CommandInfo command)
    {
        if (command.GetCommandString[command.GetCommandString.IndexOf(' ')..].Length == 0) return;

        var utf8BytesString = Encoding.UTF8.GetBytes(command.GetCommandString[command.GetCommandString.IndexOf(' ')..]);
        var utf8String = Encoding.UTF8.GetString(utf8BytesString);

        Helper.LogCommand(caller, command);
        foreach (var player in Helper.GetValidPlayers())
        {
            if (_localizer == null) return;
            using var culture = new WithTemporaryCulture(player.GetLanguage());
            CaorenCupChat.Send(CaorenCupChat.StripChatColors(_localizer["sa_adminsay_prefix", utf8String.ReplaceColorTags()]),
                CaorenCupChatAudience.Global, player.PrintToChat);
        }
    }

    /// <summary>
    /// Sends a private chat message from the caller to the specified target player(s).
    /// </summary>
    /// <param name="caller">The admin or console sending the private message.</param>
    /// <param name="command">The command input containing target and message.</param>
    [CommandHelper(2, "<#userid or name> <message>")]
    [RequiresPermissions("@css/chat")]
    public void OnAdminPrivateSayCommand(CCSPlayerController? caller, CommandInfo command)
    {
        var callerName = caller == null ? _localizer?["sa_console"] ?? "Console" : caller.PlayerName;

        var targets = GetTarget(command);
        if (targets == null) return;
        var playersToTarget = targets.Players.Where(player => player is { IsValid: true, IsHLTV: false }).ToList();

        //Helper.LogCommand(caller, command);

        var message = string.Join(" ", Enumerable.Range(2, command.ArgCount - 2).Select(command.GetArg)).Trim();
        if (playersToTarget.Count == 0 || message.Length == 0)
        {
            CaorenCupChat.Reply(caller, "请选择在线玩家并输入私信内容。");
            return;
        }

        foreach (var player in playersToTarget)
            CaorenCupChat.PrintToChat(player, $"({callerName}) {message}".ReplaceColorTags());

        CaorenCupChat.Reply(caller, "私信已发送。");
    }

    /// <summary>
    /// Broadcasts a center-screen message to all players.
    /// </summary>
    /// <param name="caller">The admin or console sending the message.</param>
    /// <param name="command">The command input containing the message.</param>
    [CommandHelper(1, "<message>")]
    [RequiresPermissions("@css/chat")]
    public void OnAdminCenterSayCommand(CCSPlayerController? caller, CommandInfo command)
    {
        var utf8BytesString = Encoding.UTF8.GetBytes(command.GetCommandString[command.GetCommandString.IndexOf(' ')..]);
        var utf8String = Encoding.UTF8.GetString(utf8BytesString);

        Helper.LogCommand(caller, command);
        Helper.PrintToCenterAll(utf8String.ReplaceColorTags());
    }

    /// <summary>
    /// Sends a HUD alert message to all players.
    /// </summary>
    /// <param name="caller">The admin or console sending the message.</param>
    /// <param name="command">The command input containing the message.</param>
    [CommandHelper(1, "<message>")]
    [RequiresPermissions("@css/chat")]
    public void OnAdminHudSayCommand(CCSPlayerController? caller, CommandInfo command)
    {
        var utf8BytesString = Encoding.UTF8.GetBytes(command.GetCommandString[command.GetCommandString.IndexOf(' ')..]);
        var utf8String = Encoding.UTF8.GetString(utf8BytesString);

        Helper.LogCommand(caller, command);

        VirtualFunctions.ClientPrintAll(
            HudDestination.Alert,
            utf8String.ReplaceColorTags(),
            0, 0, 0, 0, 0);
    }
}