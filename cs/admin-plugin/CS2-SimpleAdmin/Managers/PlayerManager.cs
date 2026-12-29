using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Entities;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.ValveConstants.Protobuf;
using CS2_SimpleAdminApi;
using Dapper;
using Microsoft.Extensions.Logging;
using ZLinq;

namespace CS2_SimpleAdmin.Managers;

internal class PlayerManager
{
    private readonly SemaphoreSlim _loadPlayerSemaphore = new(10);
    private readonly CS2_SimpleAdminConfig _config = CS2_SimpleAdmin.Instance.Config;

    /// <summary>
    /// Loads and initializes player data when a client connects.
    /// </summary>
    /// <param name="player">The <see cref="CCSPlayerController"/> instance representing the connecting player.</param>
    /// <param name="fullConnect">
    /// Determines whether to perform a full synchronization of player data.
    /// If true, full checks (bans, IP history, penalties, warns, mutes) will be loaded and applied.
    /// </param>
    /// <remarks>
    /// This method validates the player's identity, checks for bans, updates the IP history table,
    /// loads penalties (mutes/gags/warns), and optionally notifies admin players about the connecting player's penalties.
    /// </remarks>
    public void LoadPlayerData(CCSPlayerController player, bool fullConnect = false)
    {
        if (!player.UserId.HasValue)
        {
            Helper.KickPlayer(player, NetworkDisconnectionReason.NETWORK_DISCONNECT_REJECT_INVALIDCONNECTION);
            return;
        }

        var userId = player.UserId.Value;
        var slot = player.Slot;
        var steamId = player.SteamID;
        var playerName = !string.IsNullOrEmpty(player.PlayerName)
            ? player.PlayerName
            : CS2_SimpleAdmin._localizer?["sa_unknown"] ?? "Unknown";
        var ipAddress = player.IpAddress?.Split(":")[0];

        if (CS2_SimpleAdmin.DatabaseProvider == null || CS2_SimpleAdmin.Instance.CacheManager == null) return;

        Task.Run(async () =>
        {
            try
            {
                await _loadPlayerSemaphore.WaitAsync();
                if (!CS2_SimpleAdmin.PlayersInfo.ContainsKey(steamId))
                {
                    bool IsBanned() => CS2_SimpleAdmin.Instance.CacheManager is { } cache && CS2_SimpleAdmin.Instance.Config.OtherSettings.BanType switch
                    {
                        0 => cache.IsPlayerBanned(playerName, steamId, null),
                        _ => CS2_SimpleAdmin.Instance.Config.OtherSettings.CheckMultiAccountsByIp
                            ? cache.IsPlayerOrAnyIpBanned(playerName, steamId,
                                ipAddress)
                            : cache.IsPlayerBanned(playerName, steamId, ipAddress)
                    };

                    if (IsBanned())
                    {
                        var rejected = false;
                        await Server.NextWorldUpdateAsync(() =>
                        {
                            if (!player.IsValid || player.UserId != userId || player.SteamID != steamId ||
                                !IsBanned()) return;
                            Helper.KickPlayer(userId, NetworkDisconnectionReason.NETWORK_DISCONNECT_REJECT_BANNED);
                            rejected = true;
                        });
                        if (rejected) return;
                    }
                }

                if (fullConnect)
                {
                    var playerInfo = new PlayerInfo(userId, slot, new SteamID(steamId), playerName, ipAddress);
                    await Server.NextWorldUpdateAsync(() =>
                    {
                        if (player.IsValid && player.UserId == userId && player.SteamID == steamId)
                            CS2_SimpleAdmin.PlayersInfo[steamId] = playerInfo;
                    });
                    if (!CS2_SimpleAdmin.PlayersInfo.TryGetValue(steamId, out var loaded) ||
                        !ReferenceEquals(loaded, playerInfo)) return;
                    
                    if (_config.OtherSettings.CheckMultiAccountsByIp && ipAddress != null &&
                        CS2_SimpleAdmin.PlayersInfo[steamId] != null)
                    {
                        try
                        {
                            await using var connection = await CS2_SimpleAdmin.DatabaseProvider.CreateConnectionAsync();

                            // Eliminates the need for SELECT COUNT and duplicate UPDATE queries
                            var steamId64 = CS2_SimpleAdmin.PlayersInfo[steamId].SteamId.SteamId64;
                            var ipUint = IpHelper.IpToUint(ipAddress);

                            // Use database-specific UPSERT query (handles MySQL vs SQLite syntax differences)
                            var upsertQuery = CS2_SimpleAdmin.DatabaseProvider.GetUpsertPlayerIpQuery();

                            await connection.ExecuteAsync(upsertQuery, new
                            {
                                SteamID = steamId64,
                                playerName,
                                IPAddress = ipUint
                            });

                            // // Cache will be updated on next refresh cycle
                            // if (!CS2_SimpleAdmin.Instance.CacheManager.HasIpForPlayer(steamId, ipAddress))
                            // {
                            //     // IP association will be reflected after cache refresh
                            // }
                        }
                        catch (Exception ex)
                        {
                            CS2_SimpleAdmin._logger?.LogError(
                                $"Unable to save ip address for {playerInfo.Name} ({ipAddress}): {ex.Message}");
                        }

                        playerInfo.AccountsAssociated =
                            CS2_SimpleAdmin.Instance.CacheManager?.GetAccountsByIp(ipAddress).AsValueEnumerable()
                                .Select(x => (x.SteamId, x.PlayerName)).ToList() ?? [];
                    }

                    try
                    {
                        // var isBanned = CS2_SimpleAdmin.Instance.Config.OtherSettings.BanType == 0
                        //     ? CS2_SimpleAdmin.Instance.CacheManager.IsPlayerBanned(
                        //         CS2_SimpleAdmin.PlayersInfo[userId].SteamId.SteamId64.ToString(), null)
                        //     : CS2_SimpleAdmin.Instance.Config.OtherSettings.CheckMultiAccountsByIp
                        //         ? CS2_SimpleAdmin.Instance.CacheManager.IsPlayerOrAnyIpBanned(CS2_SimpleAdmin
                        //             .PlayersInfo[userId].SteamId.SteamId64)
                        //         : CS2_SimpleAdmin.Instance.CacheManager.IsPlayerBanned(CS2_SimpleAdmin.PlayersInfo[userId].SteamId.SteamId64.ToString(), ipAddress);

                        if (CS2_SimpleAdmin.PlayersInfo.TryGetValue(steamId, out PlayerInfo? value)) // Temp skip
                        {
                            var warns = await CS2_SimpleAdmin.Instance.WarnManager.GetPlayerWarns(value, false);
                            var manager = CS2_SimpleAdmin.Instance.MuteManager;
                            await manager.Queue.Enqueue(async () =>
                            {
                                var totals = await manager.GetPlayerMutes(value);
                                var active = await manager.IsPlayerMuted(steamId.ToString());
                                await Server.NextWorldUpdateAsync(() =>
                                {
                                    if (!CS2_SimpleAdmin.PlayersInfo.TryGetValue(steamId, out var current) ||
                                        !ReferenceEquals(current, playerInfo)) return;
                                    current.TotalMutes = totals.TotalMutes;
                                    current.TotalGags = totals.TotalGags;
                                    current.TotalSilences = totals.TotalSilences;
                                    MuteManager.Restore(steamId, userId, slot, active);
                                });
                            });
                            value.TotalBans = CS2_SimpleAdmin.Instance.CacheManager
                                ?.GetPlayerBansBySteamId(value.SteamId.SteamId64)
                                .Count ?? 0;
                            value.TotalWarns = warns.Count;

                            if (CS2_SimpleAdmin.Instance.Config.OtherSettings.NotifyPenaltiesToAdminOnConnect)
                            {
                                await Server.NextWorldUpdateAsync(() =>
                                {
                                    if (!player.IsValid || player.UserId != userId || player.SteamID != steamId ||
                                        !CS2_SimpleAdmin.PlayersInfo.TryGetValue(steamId, out var info) ||
                                        !ReferenceEquals(info, playerInfo)) return;

                                    foreach (var admin in Helper.GetValidPlayers()
                                                 .Where(p => (AdminManager.PlayerHasPermissions(
                                                                  new SteamID(p.SteamID),
                                                                  "@css/kick") ||
                                                              AdminManager.PlayerHasPermissions(
                                                                  new SteamID(p.SteamID),
                                                                  "@css/ban")) &&
                                                             p.Connected == PlayerConnectedState.Connected &&
                                                             !CS2_SimpleAdmin.AdminDisabledJoinComms
                                                                 .Contains(p.SteamID)))
                                    {
                                        if (CS2_SimpleAdmin._localizer == null || admin == player) continue;
                                        admin.SendLocalizedMessage(CS2_SimpleAdmin._localizer,
                                            "sa_admin_penalty_info",
                                            player.PlayerName,
                                            CS2_SimpleAdmin.PlayersInfo[steamId].TotalBans,
                                            CS2_SimpleAdmin.PlayersInfo[steamId].TotalGags,
                                            CS2_SimpleAdmin.PlayersInfo[steamId].TotalMutes,
                                            CS2_SimpleAdmin.PlayersInfo[steamId].TotalSilences,
                                            CS2_SimpleAdmin.PlayersInfo[steamId].TotalWarns
                                        );

                                        if (CS2_SimpleAdmin.PlayersInfo[steamId].AccountsAssociated.Count >= 2)
                                        {
                                            var associatedAcccountsChunks =
                                                CS2_SimpleAdmin.PlayersInfo[steamId].AccountsAssociated.ChunkBy(5)
                                                    .ToList();
                                            foreach (var chunk in associatedAcccountsChunks)
                                            {
                                                admin.SendLocalizedMessage(CS2_SimpleAdmin._localizer,
                                                    "sa_admin_associated_accounts",
                                                    player.PlayerName,
                                                    string.Join(", ",
                                                        chunk.Select(a => $"{a.PlayerName} ({a.SteamId})"))
                                                );
                                            }
                                        }
                                    }
                                });
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        CS2_SimpleAdmin._logger?.LogError("Error processing player connection: {exception}",
                            ex.Message);
                    }
                }
            }
            finally
            {
                _loadPlayerSemaphore.Release();
            }
        });
        
        if (CS2_SimpleAdmin.RenamedPlayers.TryGetValue(player.SteamID, out var name))
        {
            player.Rename(name);
        }
    }

    /// <summary>
    /// Periodically checks the status of online players and applies timers for speed, gravity,
    /// and penalty expiration validation.
    /// </summary>
    /// <remarks>
    /// This method registers two repeating timers:
    /// <list type="bullet">
    ///   <item><description>One short-interval timer to update speed/gravity modifications applied to players.</description></item>
    ///   <item><description>
    ///   One long-interval timer (default 61 seconds) to expire bans, mutes, warns, refresh caches,
    ///   and remove outdated penalties from connected players.
    ///   </description></item>
    /// </list>
    /// Additionally, banned players still online are kicked, and admins may be updated about mute statuses based on the configured time mode.
    /// </remarks>
    public void CheckPlayersTimer()
    {
        CS2_SimpleAdmin.Instance.PlayersTimer = CS2_SimpleAdmin.Instance.AddTimer(61.0f, () =>
        {
#if DEBUG
            CS2_SimpleAdmin._logger?.LogCritical("[OnMapStart] Expired check");
#endif
            if (CS2_SimpleAdmin.DatabaseProvider == null)
                return;
            
            // Optimization: Get players once and avoid allocating anonymous types
            var validPlayers = Helper.GetValidPlayers();
            // Use ValueTuple instead of anonymous type - better performance and less allocations
            var tempPlayers = new List<(string PlayerName, ulong SteamID, string? IpAddress, int? UserId, int Slot)>(validPlayers.Count);
            foreach (var p in validPlayers)
            {
                tempPlayers.Add((p.PlayerName, p.SteamID, p.IpAddress, p.UserId, p.Slot));
            }

            var pluginInstance = CS2_SimpleAdmin.Instance;
            var config = _config.OtherSettings; // Cache config access

            var manager = pluginInstance.MuteManager;
            _ = manager.Queue.Enqueue(async () =>
            {
                if (config.TimeMode == 0 && tempPlayers.Count > 0)
                {
                    var online = tempPlayers.Select(p => (p.SteamID, p.UserId, p.Slot)).ToList();
                    await manager.CheckOnlineModeMutes(online);
                }
                await manager.ExpireOldMutes();
            });

            _ = Task.Run(async () =>
            {
                try
                {
                    // Run all expire tasks in parallel
                    var expireTasks = new[]
                    {
                        pluginInstance.Penalties.Enqueue(async () =>
                        {
                            await pluginInstance.BanManager.ExpireOldBans();
                            await pluginInstance.WarnManager.ExpireOldWarns();
                            if (pluginInstance.CacheManager != null)
                                await pluginInstance.CacheManager.RefreshCacheAsync();
                        }),
                        pluginInstance.PermissionManager.DeleteOldAdmins()
                    };

                    await Task.WhenAll(expireTasks);
                }
                catch (Exception ex)
                {
                    CS2_SimpleAdmin._logger?.LogError($"Error processing players timer tasks: {ex.Message}");

                    if (ex is AggregateException aggregate)
                    {
                        foreach (var inner in aggregate.InnerExceptions)
                        {
                            CS2_SimpleAdmin._logger?.LogError($"Inner exception: {inner.Message}");
                        }
                    }
                }

                if (pluginInstance.CacheManager == null)
                    return;

                // Optimization: Cache ban type and multi-account check to avoid repeated config access
                var banType = config.BanType;
                var checkMultiAccounts = config.CheckMultiAccountsByIp;

                foreach (var player in tempPlayers)
                {
                    if (!player.UserId.HasValue) continue;
                    var ip = player.IpAddress?.Split(':')[0];
                    bool IsBanned() => pluginInstance.CacheManager is { } cache && banType switch
                    {
                        0 => cache.IsPlayerBanned(player.PlayerName, player.SteamID, null),
                        _ => checkMultiAccounts
                            ? cache.IsPlayerOrAnyIpBanned(player.PlayerName, player.SteamID, ip)
                            : cache.IsPlayerBanned(player.PlayerName, player.SteamID, ip)
                    };

                    if (!IsBanned()) continue;
                    await Server.NextWorldUpdateAsync(() =>
                    {
                        if (Helper.GetPlayerFromSteamid64(player.SteamID)?.UserId == player.UserId && IsBanned())
                            Helper.KickPlayer(player.UserId.Value,
                                NetworkDisconnectionReason.NETWORK_DISCONNECT_REJECT_BANNED);
                    });
                }
                
            });

            try
            {
                // Optimization: Process penalties without LINQ allocations
                var players = Helper.GetValidPlayers();
                foreach (var player in players)
                {
                    if (!PlayerPenaltyManager.IsSlotInPenalties(player.Slot))
                        continue;

                    var isMuted = PlayerPenaltyManager.IsPenalized(player.Slot, PenaltyType.Mute, out _);
                    var isSilenced = PlayerPenaltyManager.IsPenalized(player.Slot, PenaltyType.Silence, out _);

                    // Only reset voice flags if not muted or silenced
                    if (!isMuted && !isSilenced)
                    {
                        player.VoiceFlags = VoiceFlags.Normal;
                    }
                }

                PlayerPenaltyManager.RemoveExpiredPenalties();
            }
            catch (Exception ex)
            {
                CS2_SimpleAdmin._logger?.LogError($"Unable to remove old penalties: {ex.Message}");
            }
        }, TimerFlags.REPEAT);
    }
}