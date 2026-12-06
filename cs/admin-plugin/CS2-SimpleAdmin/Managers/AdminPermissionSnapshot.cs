using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using CounterStrikeSharp.API.Modules.Admin;
using CS2_SimpleAdmin.Database;
using Dapper;

namespace CS2_SimpleAdmin.Managers;

internal sealed class AdminPermissionSnapshot
{
    internal sealed record PlayerGrant(string Identity, string Name, uint Immunity, string[] Flags,
        string[] Groups, IReadOnlyDictionary<string, bool> Overrides);
    internal sealed record GroupGrant(uint Immunity, string[] Flags);
    internal sealed class AdminRow
    {
        public string PlayerSteamId { get; set; } = "";
        public string PlayerName { get; set; } = "";
        public string Flag { get; set; } = "";
        public int Immunity { get; set; }
        public DateTime? Ends { get; set; }
    }

    internal sealed class GroupRow
    {
        public string GroupName { get; set; } = "";
        public string Flag { get; set; } = "";
        public int Immunity { get; set; }
    }

    public required IReadOnlyList<PlayerGrant> Players { get; init; }
    public required IReadOnlyDictionary<string, GroupGrant> DatabaseGroups { get; init; }
    public DateTime? NextExpiration { get; init; }

    private AdminRow[] SourceAdmins { get; init; } = [];
    private GroupRow[] SourceGroups { get; init; } = [];
    private IReadOnlyDictionary<string, AdminGroupData> NativeGroups { get; init; } = new Dictionary<string, AdminGroupData>();

    internal AdminPermissionSnapshot At(DateTime now) => Project(SourceAdmins, SourceGroups, now, NativeGroups);

    internal static async Task<Dictionary<string, AdminGroupData>> ReadNativeGroups(string path)
    {
        if (!File.Exists(path)) return new(StringComparer.Ordinal);
        using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<Dictionary<string, AdminGroupData>>(
            stream, new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip })
            ?? throw new InvalidDataException("Invalid CounterStrikeSharp admin group settings.");
    }

    internal static async Task<AdminPermissionSnapshot> Read(DbConnection connection, IDatabaseProvider provider,
        int? serverId, DateTime now, IReadOnlyDictionary<string, AdminGroupData> nativeGroups)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        var groups = await connection.QueryAsync<GroupRow>(provider.GetGroupsQuery(), new { serverid = serverId }, transaction);
        var admins = await connection.QueryAsync<AdminRow>(
            provider.GetAdminsQuery(), new { CurrentTime = now, serverid = serverId }, transaction);
        await transaction.CommitAsync();
        return Project(admins, groups, now, nativeGroups);
    }

    internal static AdminPermissionSnapshot Project(IEnumerable<AdminRow> admins, IEnumerable<GroupRow> rows,
        DateTime now, IReadOnlyDictionary<string, AdminGroupData> nativeGroups)
    {
        var groupRows = rows.ToArray();
        var groups = groupRows.Where(row => IsGroup(row.GroupName))
            .GroupBy(row => row.GroupName, StringComparer.Ordinal)
            .ToDictionary(group => group.Key,
                group => new GroupGrant((uint)Math.Max(0, group.Max(row => row.Immunity)),
                    group.Where(row => IsFlag(row.Flag)).Select(row => row.Flag)
                        .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray()),
                StringComparer.Ordinal);
        var active = admins.Where(row => row.Ends is null || row.Ends > now)
            .Select(row => (Row: row, Id: ParseIdentity(row.PlayerSteamId)))
            .Where(item => item.Id is not null).ToArray();
        var players = new List<PlayerGrant>();

        foreach (var identity in active.GroupBy(item => item.Id!, StringComparer.Ordinal))
        {
            var grants = identity.Select(item => item.Row).ToArray();
            var flags = grants.Select(row => row.Flag).Where(IsFlag).ToHashSet(StringComparer.Ordinal);
            var names = grants.Select(row => row.Flag).Where(IsGroup).Distinct(StringComparer.Ordinal)
                .Where(group => groups.ContainsKey(group) || nativeGroups.ContainsKey(group))
                .Order(StringComparer.Ordinal).ToArray();
            var immunity = (uint)Math.Max(0, grants.Max(grant => grant.Immunity));
            var overrides = new Dictionary<string, bool>(StringComparer.Ordinal);
            foreach (var name in names)
            {
                if (groups.TryGetValue(name, out var group))
                {
                    flags.UnionWith(group.Flags);
                    immunity = Math.Max(immunity, group.Immunity);
                }
                if (nativeGroups.TryGetValue(name, out var native))
                {
                    flags.UnionWith(native.Flags.Where(IsFlag));
                    immunity = Math.Max(immunity, native.Immunity);
                    foreach (var item in native.CommandOverrides)
                        overrides[item.Key] = overrides.GetValueOrDefault(item.Key, true) && item.Value;
                }
            }

            // The label is informational. Entitlements are scoped to the canonical Steam identity.
            var nameForDisplay = grants.Select(grant => grant.PlayerName)
                .Order(StringComparer.Ordinal).FirstOrDefault(name => !string.IsNullOrWhiteSpace(name))
                ?? identity.Key;
            players.Add(new(identity.Key, nameForDisplay, immunity,
                flags.Order(StringComparer.Ordinal).ToArray(), names, overrides));
        }

        return new()
        {
            Players = players.OrderBy(player => player.Identity, StringComparer.Ordinal).ToArray(),
            DatabaseGroups = groups,
            NextExpiration = active.Select(item => item.Row.Ends).Min(),
            SourceAdmins = active.Select(item => item.Row).ToArray(),
            SourceGroups = groupRows,
            NativeGroups = nativeGroups,
        };
    }

    private static string? ParseIdentity(string value) =>
        ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id != 0
            ? id.ToString(CultureInfo.InvariantCulture)
            : null;

    private static bool IsFlag(string value) => !string.IsNullOrWhiteSpace(value) && value.StartsWith('@');
    private static bool IsGroup(string value) => !string.IsNullOrWhiteSpace(value) && value.StartsWith('#');
}
