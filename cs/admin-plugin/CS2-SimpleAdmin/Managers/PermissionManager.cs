using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Modules.Entities;
using Dapper;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using CounterStrikeSharp.API.Modules.Admin;
using CS2_SimpleAdmin.Database;

namespace CS2_SimpleAdmin.Managers;

public class PermissionManager(IDatabaseProvider? databaseProvider)
{
    private sealed record AppliedAdmin(AdminData Data, string[] Flags, string[] Groups,
        IReadOnlyDictionary<string, bool> Overrides, uint PreviousImmunity, uint AssignedImmunity, bool Created);

    private readonly Dictionary<SteamID, AppliedAdmin> _applied = [];

    internal async Task<AdminPermissionSnapshot> ReadPermissions(string nativeGroupsPath, DateTime now)
    {
        if (databaseProvider is null) throw new InvalidOperationException("Admin database is not configured.");
        var nativeGroups = await AdminPermissionSnapshot.ReadNativeGroups(nativeGroupsPath);
        await using var connection = await databaseProvider.CreateConnectionAsync();
        return await AdminPermissionSnapshot.Read(connection, databaseProvider, CS2_SimpleAdmin.ServerId, now, nativeGroups);
    }

    internal async Task WritePermissionFiles(AdminPermissionSnapshot snapshot, string moduleDirectory)
    {
        var options = new JsonSerializerOptions { WriteIndented = true };
        var data = Path.Combine(moduleDirectory, "data");
        var admins = snapshot.Players.ToDictionary(item => item.Identity, item => new
        {
            identity = item.Identity,
            name = item.Name,
            immunity = item.Immunity,
            flags = item.Flags,
            groups = item.Groups,
        });
        var groups = snapshot.DatabaseGroups.ToDictionary(item => item.Key, item => new
        {
            immunity = item.Value.Immunity,
            flags = item.Value.Flags,
        });
        await WritePermissionFile(Path.Combine(data, "admins.json"), JsonSerializer.Serialize(admins, options));
        await WritePermissionFile(Path.Combine(data, "groups.json"), JsonSerializer.Serialize(groups, options));
    }

    private static async Task WritePermissionFile(string path, string json)
    {
        var temporary = path + ".pending";
        await File.WriteAllTextAsync(temporary, json);
        File.Move(temporary, path, overwrite: true);
    }

    internal void ApplyPermissions(AdminPermissionSnapshot snapshot)
    {
        ClearAppliedPermissions();
        foreach (var grant in snapshot.Players)
        {
            if (!SteamID.TryParse(grant.Identity, out var steamId) || steamId is null) continue;
            var existing = AdminManager.GetPlayerAdminData(steamId);
            var baseFlags = existing?.GetAllFlags() ?? [];
            var flags = grant.Flags.Where(flag => !baseFlags.Contains(flag)).ToArray();
            AdminManager.AddPlayerPermissions(steamId, flags);
            var data = AdminManager.GetPlayerAdminData(steamId)!;
            var groups = grant.Groups.Where(group => data.Groups.Add(group)).ToArray();
            var overrides = grant.Overrides.Where(item => data.CommandOverrides.TryAdd(item.Key, item.Value))
                .ToDictionary(item => item.Key, item => item.Value);
            var previousImmunity = data.Immunity;
            data.Immunity = Math.Max(previousImmunity, grant.Immunity);
            _applied.Add(steamId, new(data, flags, groups, overrides, previousImmunity, data.Immunity, existing is null));
        }
    }

    internal void ClearAppliedPermissions()
    {
        foreach (var (steamId, grant) in _applied)
        {
            if (!ReferenceEquals(AdminManager.GetPlayerAdminData(steamId), grant.Data)) continue;
            var data = grant.Data;
            data.RemoveFlags(grant.Flags.ToHashSet(StringComparer.Ordinal));
            data.Groups.ExceptWith(grant.Groups);
            foreach (var (key, value) in grant.Overrides)
                if (data.CommandOverrides.TryGetValue(key, out var current) && current == value)
                    data.CommandOverrides.Remove(key);
            if (data.Immunity == grant.AssignedImmunity) data.Immunity = grant.PreviousImmunity;
            if (grant.Created && data.Flags.Count == 0 && data.Groups.Count == 0 &&
                data.CommandOverrides.Count == 0 && data.Immunity == 0)
                AdminManager.RemovePlayerAdminData(steamId);
        }
        _applied.Clear();
    }

    /// <summary>
    /// Deletes an admin by their SteamID from the database asynchronously.
    /// </summary>
    /// <param name="playerSteamId">The SteamID of the admin to delete.</param>
    /// <param name="globalDelete">Whether to delete the admin globally or only for the current server.</param>
    public async Task<bool> DeleteAdminBySteamId(string playerSteamId, bool globalDelete = false)
    {
        var serverId = CS2_SimpleAdmin.ServerId;
        if (databaseProvider is null || string.IsNullOrEmpty(playerSteamId) || (!globalDelete && serverId is null)) return false;
        await using var connection = await databaseProvider.CreateConnectionAsync();
        var sql = databaseProvider.GetDeleteAdminQuery(globalDelete);
        return await connection.ExecuteAsync(sql, new { PlayerSteamID = playerSteamId, ServerId = serverId }) > 0;
    }

    /// <summary>
    /// Adds a new admin with specified details asynchronously.
    /// </summary>
    /// <param name="playerSteamId">SteamID of the admin.</param>
    /// <param name="playerName">Name of the admin.</param>
    /// <param name="flagsList">List of flags assigned to the admin.</param>
    /// <param name="immunity">Immunity level.</param>
    /// <param name="time">Duration in minutes for admin expiration; 0 means permanent.</param>
    /// <param name="globalAdmin">Whether the admin is global or server-specific.</param>
    public async Task<bool> AddAdminBySteamId(string playerSteamId, string playerName, List<string> flagsList,
        int immunity = 0, int time = 0, bool globalAdmin = false)
    {
        var serverId = CS2_SimpleAdmin.ServerId;
        if (databaseProvider is null || string.IsNullOrEmpty(playerSteamId) || flagsList.Count == 0 || (!globalAdmin && serverId is null)) return false;
        var now = Time.ActualDateTime();
        DateTime? ends = time > 0 ? now.AddMinutes(time) : null;

        await using var connection = await databaseProvider.CreateConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        var adminId = await connection.ExecuteScalarAsync<int>(databaseProvider.GetAddAdminQuery(), new
        {
            playerSteamId,
            playerName,
            immunity,
            ends,
            created = now,
            serverid = globalAdmin ? null : serverId,
        }, transaction);
        if (adminId <= 0) throw new InvalidDataException("Admin insert did not return an identity.");

        var sql = databaseProvider.GetAddAdminFlagsQuery();
        foreach (var flag in flagsList.Distinct(StringComparer.Ordinal))
            await connection.ExecuteAsync(sql, new { adminId, flag }, transaction);
        await transaction.CommitAsync();
        return true;
    }

    /// <summary>
    /// Adds a new group with flags and immunity asynchronously.
    /// </summary>
    /// <param name="groupName">Name of the group.</param>
    /// <param name="flagsList">List of flags assigned to the group.</param>
    /// <param name="immunity">Immunity level of the group.</param>
    /// <param name="globalGroup">Whether the group is global or server-specific.</param>
    public async Task<bool> AddGroup(string groupName, List<string> flagsList, int immunity = 0, bool globalGroup = false)
    {
        var serverId = CS2_SimpleAdmin.ServerId;
        if (databaseProvider is null || string.IsNullOrEmpty(groupName) || flagsList.Count == 0 || (!globalGroup && serverId is null)) return false;
        await using var connection = await databaseProvider.CreateConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        var groupId = await connection.ExecuteScalarAsync<int>(databaseProvider.GetAddGroupQuery(),
            new { groupName, immunity }, transaction);
        if (groupId <= 0) throw new InvalidDataException("Admin group insert did not return an identity.");

        var sql = databaseProvider.GetAddGroupFlagsQuery();
        foreach (var flag in flagsList.Distinct(StringComparer.Ordinal))
            await connection.ExecuteAsync(sql, new { groupId, flag }, transaction);
        await connection.ExecuteAsync(databaseProvider.GetAddGroupServerQuery(),
            new { groupId, server_id = globalGroup ? null : serverId }, transaction);
        await transaction.CommitAsync();
        return true;
    }

    /// <summary>
    /// Deletes a group by name asynchronously.
    /// </summary>
    /// <param name="groupName">Name of the group to delete.</param>
    public async Task<bool> DeleteGroup(string groupName)
    {
        if (databaseProvider is null || string.IsNullOrEmpty(groupName)) return false;
        await using var connection = await databaseProvider.CreateConnectionAsync();
        var sql = databaseProvider.GetDeleteGroupQuery();
        return await connection.ExecuteAsync(sql, new { groupName }) > 0;
    }

    /// <summary>
    /// Deletes admins whose permissions have expired asynchronously.
    /// </summary>
    public async Task DeleteOldAdmins()
    {
	    if (databaseProvider == null) return;

        try
        {
            await using var connection = await databaseProvider.CreateConnectionAsync();

            var sql = databaseProvider.GetDeleteOldAdminsQuery();
            await connection.ExecuteAsync(sql, new { CurrentTime = Time.ActualDateTime() });
        }
        catch (Exception)
        {
            CS2_SimpleAdmin._logger?.LogCritical("Unable to remove expired admins");
        }
    }
}