using Dapper;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CaorenCup.Admin.Tests;

public sealed class PenaltyHistoryTests
{
    [Fact]
    public async Task History_preserves_all_three_record_types_and_filters_person_and_server()
    {
        const ulong player = 76561198000000001;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        foreach (var table in new[] { "sa_bans", "sa_warns", "sa_mutes" })
            await connection.ExecuteAsync($"""
                CREATE TABLE {table} (player_steamid INTEGER, server_id INTEGER, type TEXT,
                    status TEXT, reason TEXT, admin_name TEXT, created TEXT, ends TEXT, duration INTEGER);
                """);
        await connection.ExecuteAsync("""
            INSERT INTO sa_bans VALUES (@Player, 1, '', 'UNBANNED', 'Ban reason', 'Moderator', '2026-01-01 12:00:00', '2026-01-01 12:10:00', 10);
            INSERT INTO sa_warns VALUES (@Player, 1, '', 'EXPIRED', 'Warning reason', 'Moderator', '2026-01-02 12:00:00', '2026-01-02 12:20:00', 20);
            INSERT INTO sa_mutes VALUES (@Player, 1, 'GAG', 'ACTIVE', 'Permanent gag', 'Moderator', '2026-01-03 12:00:00', '2026-01-03 12:00:00', 0);
            INSERT INTO sa_mutes VALUES (@Player, 2, 'MUTE', 'ACTIVE', 'Other server', 'Moderator', '2026-01-04 12:00:00', NULL, 0);
            INSERT INTO sa_mutes VALUES (@Other, 1, 'SILENCE', 'ACTIVE', 'Other player', 'Moderator', '2026-01-05 12:00:00', NULL, 0);
            """, new { Player = player, Other = player + 1 });
        var rows = await CS2_SimpleAdmin.CS2_SimpleAdmin.ReadPenaltyHistory(connection, player, false, 1);
        Assert.Equal(new[] { "GAG", "WARN", "BAN" }, rows.Select(row => row.Kind));
        Assert.Equal(new[] { "生效中", "已结束", "已解除" }, rows.Select(row => row.StateLabel));
        Assert.Null(rows[0].EndsAt);
        Assert.Equal("Ban reason", rows[2].Reason);
        Assert.Equal("Moderator", rows[2].Operator);
        var acrossServers = await CS2_SimpleAdmin.CS2_SimpleAdmin.ReadPenaltyHistory(connection, player, true, null);
        Assert.Equal(new[] { "MUTE", "GAG", "WARN", "BAN" }, acrossServers.Select(row => row.Kind));
        Assert.Empty(await CS2_SimpleAdmin.CS2_SimpleAdmin.ReadPenaltyHistory(connection, player + 2, true, null));
    }
}
