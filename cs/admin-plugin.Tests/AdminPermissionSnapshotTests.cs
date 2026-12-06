using CounterStrikeSharp.API.Core.Logging;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Entities;
using CS2_SimpleAdmin.Database;
using CS2_SimpleAdmin.Managers;
using Dapper;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CaorenCup.Admin.Tests;

public sealed class AdminPermissionSnapshotTests
{
    private const string First = "76561198000000041";
    private const string Second = "76561198000000042";
    private const string Third = "76561198000000043";
    private static readonly DateTime Now = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Reads_sqlite_immunity_group_scope_and_independent_same_name_identities()
    {
        var provider = new SqliteDatabaseProvider(":memory:");
        await using var database = await provider.CreateConnectionAsync();
        await database.ExecuteAsync("""
            CREATE TABLE sa_admins (id INTEGER PRIMARY KEY, player_steamid TEXT, player_name TEXT, immunity INTEGER, ends TEXT, server_id INTEGER);
            CREATE TABLE sa_admins_flags (admin_id INTEGER, flag TEXT);
            CREATE TABLE sa_groups (id INTEGER PRIMARY KEY, name TEXT, immunity INTEGER);
            CREATE TABLE sa_groups_flags (group_id INTEGER, flag TEXT);
            CREATE TABLE sa_groups_servers (group_id INTEGER, server_id INTEGER);

            INSERT INTO sa_admins VALUES
                (1, @First, 'Same name', 20, @End, 10),
                (2, @First, 'Same name', 8, NULL, NULL),
                (3, @Second, 'Same name', 12, NULL, 10),
                (4, @Third, 'Other server', 90, NULL, 11),
                (5, @Second, 'Same name', 90, @Past, 10);
            INSERT INTO sa_admins_flags VALUES
                (1, '#fixture/scope'), (2, '@fixture/base'), (3, '@fixture/second'),
                (4, '@fixture/other-server'), (5, '@fixture/expired');
            INSERT INTO sa_groups VALUES (21, '#fixture/scope', 30), (22, '#fixture/scope', 99);
            INSERT INTO sa_groups_flags VALUES (21, '@fixture/local-group'), (22, '@fixture/other-group');
            INSERT INTO sa_groups_servers VALUES (21, 10), (22, 11);
            """, new { First, Second, Third, End = Now.AddSeconds(20), Past = Now.AddSeconds(-1) });
        var projection = await AdminPermissionSnapshot.Read(database, provider, 10, Now,
            new Dictionary<string, AdminGroupData>());

        Assert.Equal(2, projection.Players.Count);
        var first = Assert.Single(projection.Players, player => player.Identity == First);
        var second = Assert.Single(projection.Players, player => player.Identity == Second);
        Assert.Equal(first.Name, second.Name);
        Assert.Equal(30u, first.Immunity);
        Assert.Equal(new[] { "@fixture/base", "@fixture/local-group" }, first.Flags);
        Assert.Equal(new[] { "#fixture/scope" }, first.Groups);
        Assert.Equal(12u, second.Immunity);
        Assert.Equal(new[] { "@fixture/second" }, second.Flags);
        Assert.Equal(Now.AddSeconds(20), projection.NextExpiration);

        var afterExpiry = projection.At(Now.AddSeconds(20));
        var remaining = Assert.Single(afterExpiry.Players, player => player.Identity == First);
        Assert.Equal(8u, remaining.Immunity);
        Assert.Equal(new[] { "@fixture/base" }, remaining.Flags);
        Assert.Empty(remaining.Groups);
        Assert.Null(afterExpiry.NextExpiration);
    }

    [Fact]
    public void Removed_database_group_does_not_leave_membership_or_erase_independent_native_grants()
    {
        // Only the engine logging bootstrap is absent in this test process.
        typeof(CoreLogging).GetProperty(nameof(CoreLogging.Factory))!.SetValue(null, NullLoggerFactory.Instance);
        var id = new SteamID(ulong.Parse(First));
        var manager = new PermissionManager(null);
        var native = new Dictionary<string, AdminGroupData>();
        AdminManager.AddPlayerPermissions(id, "@fixture/native", "@fixture/overlap");
        AdminManager.SetPlayerImmunity(id, 19);
        try
        {
            var rows = new[]
            {
                new AdminPermissionSnapshot.AdminRow { PlayerSteamId = First, Flag = "#fixture/team", Immunity = 11 },
                new AdminPermissionSnapshot.AdminRow { PlayerSteamId = First, Flag = "@fixture/overlap", Immunity = 11 },
            };
            var groups = new[]
            {
                new AdminPermissionSnapshot.GroupRow { GroupName = "#fixture/team", Flag = "@fixture/managed", Immunity = 25 },
            };
            manager.ApplyPermissions(AdminPermissionSnapshot.Project(rows, groups, Now, native));
            Assert.True(AdminManager.PlayerHasPermissions(id, "@fixture/native", "@fixture/overlap", "@fixture/managed"));
            Assert.True(AdminManager.PlayerInGroup(id, "#fixture/team"));
            Assert.Equal(25u, AdminManager.GetPlayerAdminData(id)!.Immunity);

            manager.ApplyPermissions(AdminPermissionSnapshot.Project(rows, [], Now, native));
            Assert.False(AdminManager.PlayerInGroup(id, "#fixture/team"));
            Assert.False(AdminManager.PlayerHasPermissions(id, "@fixture/managed"));
            Assert.True(AdminManager.PlayerHasPermissions(id, "@fixture/native", "@fixture/overlap"));
            Assert.Equal(19u, AdminManager.GetPlayerAdminData(id)!.Immunity);
        }
        finally
        {
            manager.ClearAppliedPermissions();
            AdminManager.RemovePlayerAdminData(id);
        }
    }
}
