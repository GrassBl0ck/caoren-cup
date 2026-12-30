using CaotaiCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Entities;
using CounterStrikeSharp.API.ValveConstants.Protobuf;
using CS2_SimpleAdmin.Managers;
using CS2_SimpleAdmin.Menus;
using CS2_SimpleAdminApi;

namespace CS2_SimpleAdmin;

public partial class CS2_SimpleAdmin
{
    internal PenaltyQueue Penalties { get; } = new();

    // Game thread only. Overlapping delayed bans share the original player state.
    internal sealed class PendingBanKick
    {
        internal int Remaining;
        internal List<Action> Undo { get; } = [];
    }

    internal Dictionary<(ulong SteamId, int UserId), PendingBanKick> PendingBanKicks { get; } = new();

    private static void NotifyPenalty(CCSPlayerController? player, string? name, string callerName,
        PenaltyType type, int time, string reason, bool announce)
    {
        var key = type.ToString().ToLowerInvariant();
        var suffix = time == 0 ? "perm" : "time";
        if (player != null)
        {
            object[] personal = time == 0 ? [reason, "CALLER"] : [reason, time, "CALLER"];
            Helper.DisplayCenterMessage(player, $"sa_player_{key}_message_{suffix}", callerName, personal);
        }

        if (!announce || string.IsNullOrWhiteSpace(name)) return;
        object[] activity = time == 0 ? ["CALLER", name, reason] : ["CALLER", name, reason, time];
        Helper.ShowAdminActivity($"sa_admin_{key}_message_{suffix}", callerName, false, activity);
    }

    private void QueueBanOrWarn(CCSPlayerController? caller, PlayerInfo? target, SteamID id,
        PenaltyType type, int time, string reason, string callerName, bool issueBanId = false)
    {
        var issuer = caller?.SteamID;
        var admin = caller != null && caller.UserId.HasValue ? PlayersInfo.GetValueOrDefault(caller.SteamID) : null;
        if (caller != null && caller.UserId.HasValue && admin == null)
        {
            CaotaiCupChat.Reply(caller, "管理员资料正在加载，请稍后重试。");
            return;
        }

        var announce = caller == null || !SilentPlayers.Contains(caller.Slot);
        var steamId = id.SteamId64;
        var ban = type == PenaltyType.Ban;
        var label = ban ? "封禁" : "警告";
        var name = target?.Name ?? steamId.ToString();
        _ = Penalties.Enqueue(async () =>
        {
            int? penaltyId;
            if (ban)
                penaltyId = target == null
                    ? await BanManager.AddBanBySteamid(steamId, admin, reason, time)
                    : await BanManager.BanPlayer(target, admin, reason, time);
            else
                penaltyId = target == null
                    ? await WarnManager.AddWarnBySteamid(steamId, admin, reason, time)
                    : await WarnManager.WarnPlayer(target, admin, reason, time);

            if (penaltyId == null)
            {
                await Server.NextWorldUpdateAsync(() =>
                    ReplyToIssuer(issuer, $"{name} 的{label}保存失败，请检查数据库后重试。"));
                return;
            }

            var refreshed = !ban || (CacheManager != null && await CacheManager.RefreshCacheAsync());
            var count = ban ? 0 : await WarnManager.GetPlayerWarnsCount(steamId);
            await Server.NextWorldUpdateAsync(() =>
            {
                if (!refreshed)
                    ReplyToIssuer(issuer, $"{name} 的封禁已保存，但缓存刷新失败，请用 /reloadbans 重试。");
                var player = Helper.GetPlayerFromSteamid64(steamId);
                var displayName = player?.PlayerName ?? target?.Name ??
                    DisconnectedPlayers.FirstOrDefault(p => p.SteamId.SteamId64 == steamId)?.Name;
                NotifyPenalty(player, displayName, callerName, type, time, reason, announce);
                if (player != null)
                {
                    if (!announce && refreshed) ReplyToIssuer(issuer, $"{player.PlayerName} 的{label}已保存。");
                    Helper.SendDiscordPenaltyMessage(issuer, callerName, player, reason, time, type, _localizer);
                    if (ban && player.UserId.HasValue)
                        Helper.KickPlayer(player.UserId.Value, NetworkDisconnectionReason.NETWORK_DISCONNECT_KICKBANADDED,
                            Config.OtherSettings.KickTime, penaltyId);
                    else if (!ban && player.PawnIsAlive &&
                             AdminPlayerFreeze.Acquire(player, keepExisting: true) is { } thaw)
                        AddTimer(5.0f, thaw, CounterStrikeSharp.API.Modules.Timers.TimerFlags.STOP_ON_MAPCHANGE);
                }
                else
                {
                    if (refreshed && (!announce || string.IsNullOrWhiteSpace(displayName)))
                        ReplyToIssuer(issuer, $"{name} 的{label}已保存。");
                    Helper.SendDiscordPenaltyMessage(issuer, callerName, steamId.ToString(), reason, time, type, _localizer);
                }

                if (issueBanId && UnlockedCommands)
                    Server.ExecuteCommand($"banid 1 {id.SteamId3}");
                if (!ban && count > 0 && Config.WarnThreshold.Count > 0 &&
                    Config.WarnThreshold.TryGetValue(Math.Min(count, Config.WarnThreshold.Keys.Max()), out var action) &&
                    !string.IsNullOrEmpty(action))
                {
                    if (action.Contains("USERID") && player?.UserId == null)
                        ReplyToIssuer(issuer, $"{name} 已离线，未执行需要在线玩家的警告处罚。");
                    else
                        Server.ExecuteCommand(action.Replace("USERID", player?.UserId?.ToString())
                            .Replace("STEAMID64", steamId.ToString()));
                }

                if (target == null)
                    SimpleAdminApi?.OnPlayerPenaltiedAddedEvent(id, admin, type, reason, time, penaltyId);
                else
                    SimpleAdminApi?.OnPlayerPenaltiedEvent(target, admin, type, reason, time, penaltyId);
            });
        });
    }

    /// <summary>
    /// Handles the 'ban' command, allowing admins to ban one or more valid connected players.
    /// </summary>
    /// <param name="caller">The player issuing the ban command, or null for console.</param>
    /// <param name="command">The command information including arguments.</param>
    [RequiresPermissions("@css/ban")]
    [CommandHelper(minArgs: 1, usage: "<#userid or name> [time in minutes/0 perm] [reason]", whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void OnBanCommand(CCSPlayerController? caller, CommandInfo command)
    {
        var callerName = caller == null ? _localizer?["sa_console"] ?? "Console" : caller.PlayerName;
        if (command.ArgCount < 2)
            return;
        
        var targets = GetTarget(command);
        if (targets == null) return;
        var playersToTarget = targets.Players.Where(player => player is { IsValid: true, Connected: PlayerConnectedState.Connected, IsHLTV: false }).ToList();

        if (playersToTarget.Count > 1 && Config.OtherSettings.DisableDangerousCommands || playersToTarget.Count == 0)
        {
            return;
        }
        
        var reason = command.ArgCount >= 3
            ? string.Join(" ", Enumerable.Range(3, command.ArgCount - 3).Select(command.GetArg)).Trim()
            : _localizer?["sa_unknown"] ?? "Unknown";

        reason = string.IsNullOrWhiteSpace(reason) ? _localizer?["sa_unknown"] ?? "Unknown" : reason;
        if (!PenaltyDuration.TryRead(caller, command, out var time)) return;

        playersToTarget.ForEach(player =>
        {
            if (!caller.CanTarget(player)) return;
            
            if (time < 0 && caller != null && caller.IsValid && Config.OtherSettings.ShowBanMenuIfNoTime)
            {
                DurationMenu.OpenMenu(caller, $"{_localizer?["sa_ban"] ?? "Ban"}: {player.PlayerName}", player,
                    ManagePlayersMenu.BanMenu);
                return;
            }

            Ban(caller, player, time, reason, callerName, BanManager, command);
        });
    }

    /// <summary>
    /// Core logic to ban a specific player, scheduling database updates, notifications, and kicks.
    /// </summary>
    /// <param name="caller">The player issuing the ban, or null for console.</param>
    /// <param name="player">The player to be banned.</param>
    /// <param name="time">Ban duration in minutes; 0 means permanent.</param>
    /// <param name="reason">Reason for the ban.</param>
    /// <param name="callerName">Optional caller name string. If null, defaults to player name or console.</param>
    /// <param name="banManager">Optional BanManager to handle ban persistence.</param>
    /// <param name="command">Optional command info object for logging.</param>
    /// <param name="silent">If true, suppresses command logging.</param>
    internal void Ban(CCSPlayerController? caller, CCSPlayerController player, int time, string reason, string? callerName = null, BanManager? banManager = null, CommandInfo? command = null, bool silent = false)
    {
        if (DatabaseProvider == null || !player.IsValid || !player.UserId.HasValue) return;
        if (!caller.CanTarget(player)) return;
        if (!CheckValidBan(caller, time)) return;

        // Set default caller name if not provided
        callerName = !string.IsNullOrEmpty(caller?.PlayerName) 
            ? caller.PlayerName 
            : (_localizer?["sa_console"] ?? "Console");
        
        if (!PlayersInfo.TryGetValue(player.SteamID, out var target))
        {
            CaotaiCupChat.Reply(caller, "玩家资料正在加载，请稍后重试。");
            return;
        }

        if (!silent)
        {
            if (command == null)
                Helper.LogCommand(caller, $"css_ban {(string.IsNullOrEmpty(player.PlayerName) ? player.SteamID.ToString() : player.PlayerName)} {time} {reason}");
            else
                Helper.LogCommand(caller, command);
        }

        QueueBanOrWarn(caller, target, target.SteamId, PenaltyType.Ban, time, reason, callerName, issueBanId: true);
    }

    /// <summary>
    /// Adds a ban for a player by their SteamID, including offline bans.
    /// </summary>
    /// <param name="caller">The player issuing the ban command.</param>
    /// <param name="steamid">SteamID of the player to ban.</param>
    /// <param name="time">Ban duration in minutes (0 means permanent).</param>
    /// <param name="reason">Reason for banning.</param>
    /// <param name="banManager">Optional ban manager for database operations.</param>
    internal void AddBan(CCSPlayerController? caller, SteamID steamid, int time, string reason, BanManager? banManager = null)
    {
        // Set default caller name if not provided
        var callerName = !string.IsNullOrEmpty(caller?.PlayerName) 
            ? caller.PlayerName 
            : (_localizer?["sa_console"] ?? "Console");
        
        var player = Helper.GetPlayerFromSteamid64(steamid.SteamId64);
        if (player != null && player.IsValid)
        {
            if (!caller.CanTarget(player))
                return;
            Ban(caller, player, time, reason, callerName, silent: true);
            //command.ReplyToCommand($"Banned player {player.PlayerName}.");
        }
        else
        {
            if (!caller.CanTarget(steamid))
                return;
            QueueBanOrWarn(caller, null, steamid, PenaltyType.Ban, time, reason, callerName);
        }
    }

    /// <summary>
    /// Handles banning a player by specifying their SteamID via command.
    /// </summary>
    /// <param name="caller">The player issuing the command, or null if console.</param>
    /// <param name="command">Command information including arguments (SteamID, time, reason).</param>
    [RequiresPermissions("@css/ban")]
    [CommandHelper(minArgs: 1, usage: "<steamid> [time in minutes/0 perm] [reason]", whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void OnAddBanCommand(CCSPlayerController? caller, CommandInfo command)
    {
        if (DatabaseProvider == null) return;
        var callerName = caller?.PlayerName ?? _localizer?["sa_console"] ?? "Console";
        if (command.ArgCount < 2 || string.IsNullOrEmpty(command.GetArg(1))) return;
        if (!Helper.ValidateSteamId(command.GetArg(1), out var steamId) || steamId == null)
        {
            CaotaiCupChat.Reply(caller, "玩家编号无效，请输入 SteamID64。");
            return;
        }

        var steamid = steamId.SteamId64;
        var reason = command.ArgCount >= 3
            ? string.Join(" ", Enumerable.Range(3, command.ArgCount - 3).Select(command.GetArg)).Trim()
            : _localizer?["sa_unknown"] ?? "Unknown";
        
        reason = string.IsNullOrWhiteSpace(reason) ? _localizer?["sa_unknown"] ?? "Unknown" : reason;

        if (!PenaltyDuration.TryRead(caller, command, out var time, omitted: 0)) return;
        if (!CheckValidBan(caller, time)) return;

        var player = Helper.GetPlayerFromSteamid64(steamid);
        if (player != null && player.IsValid)
        {
            if (!caller.CanTarget(player))
                return;

            Ban(caller, player, time, reason, callerName, silent: true);
            //command.ReplyToCommand($"Banned player {player.PlayerName}.");
        }
        else
        {
            if (!caller.CanTarget(new SteamID(steamId.SteamId64)))
                return;
            
            QueueBanOrWarn(caller, null, steamId, PenaltyType.Ban, time, reason, callerName, issueBanId: true);
        }

        Helper.LogCommand(caller, command);
    }

    /// <summary>
    /// Handles banning a player by their IP address, supporting offline banning if player is not online.
    /// </summary>
    /// <param name="caller">The player issuing the ban command.</param>
    /// <param name="command">The command containing the IP, time, and reason arguments.</param>
    [RequiresPermissions("@css/ban")]
    [CommandHelper(minArgs: 1, usage: "<ip> [time in minutes/0 perm] [reason]", whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void OnBanIpCommand(CCSPlayerController? caller, CommandInfo command)
    {
        if (DatabaseProvider == null) return;
        var callerName = caller?.PlayerName ?? _localizer?["sa_console"] ?? "Console";
        if (command.ArgCount < 2 || string.IsNullOrEmpty(command.GetArg(1))) return;
        var ipAddress = command.GetArg(1);

        if (!Helper.IsValidIp(ipAddress))
        {
            CaotaiCupChat.Reply(caller, "IP 地址无效，请检查后重试。");
            return;
        }

        var reason = command.ArgCount >= 3
            ? string.Join(" ", Enumerable.Range(3, command.ArgCount - 3).Select(command.GetArg)).Trim()
            : _localizer?["sa_unknown"] ?? "Unknown";
        
        reason = string.IsNullOrWhiteSpace(reason) ? _localizer?["sa_unknown"] ?? "Unknown" : reason;

        if (!PenaltyDuration.TryRead(caller, command, out var time, omitted: 0)) return;

        if (!CheckValidBan(caller, time)) return;

        var adminInfo = caller != null && caller.UserId.HasValue
            ? PlayersInfo[caller.SteamID]
            : null;

        var players = Helper.GetPlayerFromIp(ipAddress);
        if (players.Count >= 1)
        {
            foreach (var player in players)
            {
                if (player == null || !player.IsValid) continue;
                if (!caller.CanTarget(player))
                    return;

                Ban(caller, player, time, reason, callerName, silent: true);
            }
        }
        else
        {
            var issuer = caller?.SteamID;
            _ = Penalties.Enqueue(async () =>
            {
                var saved = await BanManager.AddBanByIp(ipAddress, adminInfo, reason, time);
                var refreshed = saved && CacheManager != null && await CacheManager.RefreshCacheAsync();
                await Server.NextWorldUpdateAsync(() => ReplyToIssuer(issuer,
                    !saved ? "IP 封禁保存失败，请检查数据库后重试。" :
                    refreshed ? "离线 IP 封禁已保存。" : "IP 封禁已保存，但缓存刷新失败，请用 /reloadbans 重试。"));
            });
        }

        Helper.LogCommand(caller, command);
    }

    /// <summary>
    /// Checks whether the ban duration is valid based on the caller's permissions and configured limits.
    /// </summary>
    /// <param name="caller">The player issuing the ban command.</param>
    /// <param name="duration">Requested ban duration in minutes.</param>
    /// <returns>True if ban duration is valid; otherwise, false.</returns>
    private bool CheckValidBan(CCSPlayerController? caller, int duration)
    {
        if (caller == null) return true;

        var canPermBan = AdminManager.PlayerHasPermissions(new SteamID(caller.SteamID), "@css/permban");

        if (duration <= 0 && !canPermBan)
        {
            caller.PrintToChat($"{_localizer!["sa_prefix"]} {_localizer["sa_ban_perm_restricted"]}");
            return false;
        }

        if (duration <= Config.OtherSettings.MaxBanDuration || canPermBan) return true;

        caller.PrintToChat($"{_localizer!["sa_prefix"]} {_localizer["sa_ban_max_duration_exceeded", Config.OtherSettings.MaxBanDuration]}");
        return false;
    }

    /// <summary>
    /// Handles unbanning players by pattern (steamid, name, or IP).
    /// </summary>
    /// <param name="caller">The player issuing the unban command.</param>
    /// <param name="command">Command containing target pattern and optional reason.</param>
    [RequiresPermissions("@css/unban")]
    [CommandHelper(minArgs: 1, usage: "<steamid or name or ip> [reason]", whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void OnUnbanCommand(CCSPlayerController? caller, CommandInfo command)
    {
        if (DatabaseProvider == null) return;
        var callerSteamId = caller?.SteamID.ToString() ?? _localizer?["sa_console"] ?? "Console";
        if (command.GetArg(1).Length <= 1)
        {
            CaotaiCupChat.Reply(caller, "查找内容至少需要两个字符。");
            return;
        }

        var pattern = command.GetArg(1);
        var reason = command.ArgCount >= 2
            ? string.Join(" ", Enumerable.Range(2, command.ArgCount - 2).Select(command.GetArg)).Trim()
            : _localizer?["sa_unknown"] ?? "Unknown";
        
        reason = string.IsNullOrWhiteSpace(reason) ? _localizer?["sa_unknown"] ?? "Unknown" : reason;
        Helper.LogCommand(caller, command);
        var issuer = caller?.SteamID;
        var byId = Helper.ValidateSteamId(pattern, out var id) && id != null;
        if (byId) pattern = id!.SteamId64.ToString();
        _ = Penalties.Enqueue(async () =>
        {
            var changed = await BanManager.UnbanPlayer(pattern, callerSteamId, reason, byId);
            var refreshed = changed > 0 && CacheManager != null && await CacheManager.RefreshCacheAsync();
            await Server.NextWorldUpdateAsync(() => ReplyToIssuer(issuer, changed switch
            {
                > 0 when !refreshed => $"已在数据库解除 {changed} 条封禁，但缓存刷新失败，请用 /reloadbans 重试。",
                > 0 => $"已解除 {changed} 条封禁。",
                0 => "未找到匹配的有效封禁。",
                _ => "解除封禁失败，请查看服务器日志。",
            }));
        });
    }

    /// <summary>
    /// Handles warning players, supporting multiple targets and warning durations.
    /// </summary>
    /// <param name="caller">The player issuing the warn command.</param>
    /// <param name="command">The command containing target, time, and reason parameters.</param>
    [RequiresPermissions("@css/kick")]
    [CommandHelper(minArgs: 1, usage: "<#userid or name> [time in minutes/0 perm] [reason]", whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void OnWarnCommand(CCSPlayerController? caller, CommandInfo command)
    {
        if (DatabaseProvider == null)
            return;
        var callerName = caller == null ? _localizer?["sa_console"] ?? "Console" : caller.PlayerName;
        if (command.ArgCount < 2)
            return;
        
        var targets = GetTarget(command);
        if (targets == null) return;
        var playersToTarget = targets.Players.Where(player => player.IsValid && player.Connected == PlayerConnectedState.Connected && !player.IsHLTV).ToList();

        if (playersToTarget.Count > 1 && Config.OtherSettings.DisableDangerousCommands || playersToTarget.Count == 0)
        {
            return;
        }

        if (!PenaltyDuration.TryRead(caller, command, out var time, omitted: 0)) return;
        var reason = command.ArgCount >= 3
            ? string.Join(" ", Enumerable.Range(3, command.ArgCount - 3).Select(command.GetArg)).Trim()
            : _localizer?["sa_unknown"] ?? "Unknown";
        
        reason = string.IsNullOrWhiteSpace(reason) ? _localizer?["sa_unknown"] ?? "Unknown" : reason;

        playersToTarget.ForEach(player =>
        {
            if (caller!.CanTarget(player))
            {
                Warn(caller, player, time, reason, callerName, command);
            }
        });
    }

    /// <summary>
    /// Issues a warning penalty to a specific player with optional duration and reason.
    /// </summary>
    /// <param name="caller">The player issuing the warning.</param>
    /// <param name="player">The player to warn.</param>
    /// <param name="time">Duration of the warning in minutes.</param>
    /// <param name="reason">Reason for the warning.</param>
    /// <param name="callerName">Optional display name of the caller.</param>
    /// <param name="command">Optional command info for logging.</param>
    internal void Warn(CCSPlayerController? caller, CCSPlayerController player, int time, string reason, string? callerName = null, CommandInfo? command = null)
    {
        if (DatabaseProvider == null || !player.IsValid || !player.UserId.HasValue) return;
        if (!caller.CanTarget(player)) return;
        if (!CheckValidBan(caller, time)) return;

        // Set default caller name if not provided
        callerName = !string.IsNullOrEmpty(caller?.PlayerName) 
            ? caller.PlayerName 
            : (_localizer?["sa_console"] ?? "Console");

        if (!PlayersInfo.TryGetValue(player.SteamID, out var target))
        {
            CaotaiCupChat.Reply(caller, "玩家资料正在加载，请稍后重试。");
            return;
        }

        // Log the warning command
        if (command == null)
            Helper.LogCommand(caller, $"css_warn {(string.IsNullOrEmpty(player.PlayerName) ? player.SteamID.ToString() : player.PlayerName)} {time} {reason}");
        else
            Helper.LogCommand(caller, command);

        QueueBanOrWarn(caller, target, target.SteamId, PenaltyType.Warn, time, reason, callerName);
    }
    
    /// <summary>
    /// Adds a warning to a player by their SteamID, including support for offline players.
    /// </summary>
    /// <param name="caller">The player issuing the warn command.</param>
    /// <param name="steamid">SteamID of the player to warn.</param>
    /// <param name="time">Warning duration in minutes.</param>
    /// <param name="reason">Reason for the warning.</param>
    /// <param name="warnManager">Optional warn manager instance.</param>
    internal void AddWarn(CCSPlayerController? caller, SteamID steamid, int time, string reason, WarnManager? warnManager = null)
    {
        // Set default caller name if not provided
        var callerName = !string.IsNullOrEmpty(caller?.PlayerName) 
            ? caller.PlayerName 
            : (_localizer?["sa_console"] ?? "Console");
        
        var player = Helper.GetPlayerFromSteamid64(steamid.SteamId64);

        if (player != null && player.IsValid)
        {
            if (!caller.CanTarget(player))
                return;

            Warn(caller, player, time, reason, callerName);
            //command.ReplyToCommand($"Banned player {player.PlayerName}.");
        }
        else
        {
            if (!caller.CanTarget(steamid))
                return;
            
            QueueBanOrWarn(caller, null, steamid, PenaltyType.Warn, time, reason, callerName);
        }
    }
    
    /// <summary>
    /// Handles removing a warning (unwarn) by a pattern string.
    /// </summary>
    /// <param name="caller">The player issuing the unwarn command.</param>
    /// <param name="command">The command containing target pattern.</param>
    [RequiresPermissions("@css/kick")]
    [CommandHelper(minArgs: 1, usage: "<steamid or name or ip>", whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void OnUnwarnCommand(CCSPlayerController? caller, CommandInfo command)
    {
        if (DatabaseProvider == null) return;

        if (command.GetArg(1).Length <= 1)
        {
            CaotaiCupChat.Reply(caller, "查找内容至少需要两个字符。");
            return;
        }

        var pattern = command.GetArg(1);
        Helper.LogCommand(caller, command);
        var issuer = caller?.SteamID;
        if (Helper.ValidateSteamId(pattern, out var id) && id != null)
            pattern = id.SteamId64.ToString();
        else
        {
            var matches = Helper.GetPlayerFromName(pattern);
            if (matches.Count == 1) pattern = matches[0].SteamID.ToString();
        }

        _ = Penalties.Enqueue(async () =>
        {
            var changed = await WarnManager.UnwarnPlayer(pattern);
            await Server.NextWorldUpdateAsync(() => ReplyToIssuer(issuer, changed switch
            {
                > 0 => "已解除最近一条有效警告。",
                0 => "未找到有效警告，请核对玩家编号。",
                _ => "解除警告失败，请检查数据库后重试。"
            }));
        });
    }
}