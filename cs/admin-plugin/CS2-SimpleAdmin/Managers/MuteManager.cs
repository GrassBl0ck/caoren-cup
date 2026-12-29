using CounterStrikeSharp.API;
using CS2_SimpleAdmin.Database;
using CS2_SimpleAdminApi;
using Dapper;
using Microsoft.Extensions.Logging;

namespace CS2_SimpleAdmin.Managers;

internal class MuteManager(IDatabaseProvider? databaseProvider)
{
    internal PenaltyQueue Queue { get; } = new();

    internal sealed class ActiveMute
    {
        public string Type { get; init; } = "";
        public DateTime Ends { get; init; }
        public int Duration { get; init; }
    }

    /// <summary>
    /// Adds a mute entry for a specified player with detailed information.
    /// </summary>
    /// <param name="player">Player to be muted.</param>
    /// <param name="issuer">Admin issuing the mute; null if issued from console.</param>
    /// <param name="reason">Reason for muting the player.</param>
    /// <param name="time">Duration of the mute in minutes. Zero means permanent mute.</param>
    /// <param name="type">Mute type: 0 = GAG, 1 = MUTE, 2 = SILENCE.</param>
    /// <returns>Mute ID if successfully added, otherwise null.</returns>
    public async Task<int?> MutePlayer(PlayerInfo player, PlayerInfo? issuer, string reason, int time = 0, int type = 0, DateTime? started = null)
    {
        if (databaseProvider == null) return null;

        var now = started ?? Time.ActualDateTime();
        var futureTime = now.AddMinutes(time);

        var muteType = type switch
        {
            1 => "MUTE",
            2 => "SILENCE",
            _ => "GAG"
        };

        try
        {
            await using var connection = await databaseProvider.CreateConnectionAsync();
            var sql = databaseProvider.GetAddMuteQuery(true);

            var muteId = await connection.ExecuteScalarAsync<int?>(sql, new
            {
                playerSteamid = player.SteamId.SteamId64,
                playerName = player.Name,
                adminSteamid = issuer?.SteamId.SteamId64 ?? 0,
                adminName = issuer?.Name ?? CS2_SimpleAdmin._localizer?["sa_console"] ?? "Console",
                muteReason = reason,
                duration = time,
                ends = futureTime,
                created = now,
                type = muteType,
                serverid = CS2_SimpleAdmin.ServerId
            });

            return muteId;
        }
        catch (Exception ex)
        {
            CS2_SimpleAdmin._logger?.LogError(ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Adds a mute entry for a offline player identified by their SteamID.
    /// </summary>
    /// <param name="playerSteamId">SteamID64 of the player to mute.</param>
    /// <param name="issuer">Admin issuing the mute; can be null if from console.</param>
    /// <param name="reason">Reason for the mute.</param>
    /// <param name="time">Mute duration in minutes; 0 for permanent.</param>
    /// <param name="type">Mute type: 0 = GAG, 1 = MUTE, 2 = SILENCE.</param>
    /// <returns>Mute ID if successful, otherwise null.</returns>
    public async Task<int?> AddMuteBySteamid(ulong playerSteamId, PlayerInfo? issuer, string reason, int time = 0, int type = 0, DateTime? started = null)
    {
        if (databaseProvider == null) return null;

        var now = started ?? Time.ActualDateTime();
        var futureTime = now.AddMinutes(time);

        var muteType = type switch
        {
            1 => "MUTE",
            2 => "SILENCE",
            _ => "GAG"
        };

        try
        {
            await using var connection = await databaseProvider.CreateConnectionAsync();
            var sql = databaseProvider.GetAddMuteQuery(false);
            
            var muteId = await connection.ExecuteScalarAsync<int?>(sql, new
            {
                playerSteamid = playerSteamId,
                adminSteamid = issuer?.SteamId.SteamId64 ?? 0,
                adminName = issuer?.Name ?? CS2_SimpleAdmin._localizer?["sa_console"] ?? "Console",
                muteReason = reason,
                duration = time,
                ends = futureTime,
                created = now,
                type = muteType,
                serverid = CS2_SimpleAdmin.ServerId
            });

            return muteId;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Checks if a player with the given SteamID currently has any active mutes.
    /// </summary>
    /// <param name="steamId">SteamID64 of the player to check.</param>
    /// <returns>Active mute records. A failed read must not clear existing local penalties.</returns>
    public async Task<List<ActiveMute>> IsPlayerMuted(string steamId)
    {
        if (databaseProvider == null || string.IsNullOrEmpty(steamId)) return [];
        await using var connection = await databaseProvider.CreateConnectionAsync();
        return await ReadActive(connection, steamId);
    }

    /// <summary>
    /// Retrieves counts of total mutes, gags, and silences for a given player.
    /// </summary>
    /// <param name="playerInfo">Information about the player.</param>
    /// <returns>
    /// Tuple containing total mutes, total gags, and total silences respectively.
    /// Returns zeros if no data or on error.
    /// </returns>
    public async Task<(int TotalMutes, int TotalGags, int TotalSilences)> GetPlayerMutes(PlayerInfo playerInfo)
    {
        if (databaseProvider == null) return (0,0,0);

        try
        {
            await using var connection = await databaseProvider.CreateConnectionAsync();

            var sql = databaseProvider.GetMuteStatsQuery(CS2_SimpleAdmin.Instance.Config.MultiServerMode);
            var result = await connection.QuerySingleAsync<(int TotalMutes, int TotalGags, int TotalSilences)>(sql, new
            {
                PlayerSteamID = playerInfo.SteamId.SteamId64,
                CS2_SimpleAdmin.ServerId
            });

            return result;
        }
        catch (Exception)
        {
            return (0, 0, 0);
        }
    }
    
    /// <summary>
    /// Processes a batch of online players to update their mute status and remove expired penalties.
    /// </summary>
    /// <param name="players">List of tuples containing player SteamID, optional UserID, and slot index.</param>
    /// <returns>Task representing the asynchronous operation.</returns>
    public async Task CheckOnlineModeMutes(List<(ulong SteamID, int? UserId, int Slot)> players)
    {
        if (databaseProvider == null) return;

        try
        {
            const int batchSize = 20;
            await using var connection = await databaseProvider.CreateConnectionAsync();

            var sql = databaseProvider.GetUpdateMutePassedQuery(CS2_SimpleAdmin.Instance.Config.MultiServerMode);

            for (var i = 0; i < players.Count; i += batchSize)
            {
                var batch = players.Skip(i).Take(batchSize);
                var parametersList = new List<object>();

                foreach (var (steamId, _, _) in batch)
                {
                    parametersList.Add(new { PlayerSteamID = steamId, serverid = CS2_SimpleAdmin.ServerId });
                }

                await connection.ExecuteAsync(sql, parametersList);
            }

            sql = databaseProvider.GetCheckExpiredMutesQuery(CS2_SimpleAdmin.Instance.Config.MultiServerMode);
            var updates = new List<(ulong SteamId, int? UserId, int Slot, List<ActiveMute> Active)>();
            foreach (var (steamId, userId, slot) in players)
            {
                var expired = await connection.QueryFirstOrDefaultAsync<ActiveMute>(sql,
                    new { PlayerSteamID = steamId, serverid = CS2_SimpleAdmin.ServerId });
                if (expired == null) continue;

                // Different penalties may share the same timestamp. Reload the remaining rows.
                var active = await ReadActive(connection, steamId.ToString());
                updates.Add((steamId, userId, slot, active));
            }

            if (updates.Count == 0) return;
            await Server.NextWorldUpdateAsync(() =>
            {
                foreach (var update in updates)
                    Restore(update.SteamId, update.UserId, update.Slot, update.Active);
            });
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("Online mute check failed.", ex);
        }
    }

    private async Task<List<ActiveMute>> ReadActive(System.Data.Common.DbConnection connection, string steamId)
    {
        var config = CS2_SimpleAdmin.Instance.Config;
        var sql = databaseProvider!.GetIsMutedQuery(config.MultiServerMode, config.OtherSettings.TimeMode);
        return (await connection.QueryAsync<ActiveMute>(sql, new
        {
            PlayerSteamID = steamId, CurrentTime = Time.ActualDateTime(), serverid = CS2_SimpleAdmin.ServerId
        })).ToList();
    }

    internal static void Restore(ulong steamId, int? userId, int slot, List<ActiveMute> active)
    {
        var player = Helper.GetPlayerFromSteamid64(steamId);
        if (player == null || player.UserId != userId || player.Slot != slot) return;

        var hadVoice = PlayerPenaltyManager.GetPlayerPenalties(slot, [PenaltyType.Mute, PenaltyType.Silence]).Count > 0;
        foreach (var type in new[] { PenaltyType.Gag, PenaltyType.Mute, PenaltyType.Silence })
            PlayerPenaltyManager.RemovePenaltiesByType(slot, type);

        foreach (var mute in active)
        {
            var type = mute.Type switch
            {
                "GAG" => PenaltyType.Gag,
                "MUTE" => PenaltyType.Mute,
                _ => PenaltyType.Silence
            };
            PlayerPenaltyManager.AddPenalty(slot, type, mute.Ends, mute.Duration);
        }

        if (hadVoice || active.Any(m => m.Type != "GAG"))
            CS2_SimpleAdmin.RefreshVoice(player);
    }

    // null = failed, empty = no matching rows. Return the actual affected accounts
    // so a connection change or an offline name lookup cannot redirect the removal.
    public async Task<ulong[]?> UnmutePlayer(string playerPattern, string adminSteamId, string reason,
        int type = 0, bool byId = true)
    {
        if (databaseProvider == null || playerPattern.Length <= 1) return null;

        try
        {
            await using var connection = await databaseProvider.CreateConnectionAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            var muteType = type switch { 1 => "MUTE", 2 => "SILENCE", _ => "GAG" };
            var sql = databaseProvider.GetRetrieveMutesQuery(CS2_SimpleAdmin.Instance.Config.MultiServerMode);
            var mutes = (await connection.QueryAsync<(int Id, string SteamId)>(sql,
                new { pattern = playerPattern, byId, muteType, serverid = CS2_SimpleAdmin.ServerId },
                transaction)).ToArray();
            if (mutes.Length == 0) return [];

            var affected = mutes.Select(row => ulong.Parse(row.SteamId)).Distinct().ToArray();
            var adminId = await connection.ExecuteScalarAsync<int?>(databaseProvider.GetUnmuteAdminIdQuery(),
                new { adminSteamId }, transaction) ?? 0;
            var insert = databaseProvider.GetInsertUnmuteQuery(!string.IsNullOrEmpty(reason));
            var update = databaseProvider.GetUpdateMuteStatusQuery();
            foreach (var (muteId, _) in mutes)
            {
                var unmuteId = await connection.ExecuteScalarAsync<int>(insert,
                    new { muteId, adminId, reason }, transaction);
                if (await connection.ExecuteAsync(update, new { unmuteId, muteId }, transaction) != 1)
                    throw new InvalidOperationException("Mute status changed during removal.");
            }

            await transaction.CommitAsync();
            return affected;
        }
        catch (Exception ex)
        {
            CS2_SimpleAdmin._logger?.LogError($"Unmute failed: {ex}");
            return null;
        }
    }

    /// <summary>
    /// Expires all old mutes that have passed their duration according to current time.
    /// </summary>
    /// <returns>Task representing the asynchronous expiration operation.</returns>
    public async Task ExpireOldMutes()
    {
        if (databaseProvider == null) return;

        try
        {
            await using var connection = await databaseProvider.CreateConnectionAsync();
            var sql = databaseProvider.GetExpireMutesQuery(CS2_SimpleAdmin.Instance.Config.MultiServerMode, CS2_SimpleAdmin.Instance.Config.OtherSettings.TimeMode);
            await connection.ExecuteAsync(sql, new { CurrentTime = Time.ActualDateTime(), serverid = CS2_SimpleAdmin.ServerId });
        }
        catch (Exception)
        {
            CS2_SimpleAdmin._logger?.LogCritical("Unable to remove expired mutes");
        }
    }
}