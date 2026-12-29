using CS2_SimpleAdmin.Database;
using CS2_SimpleAdmin.Managers;
using Dapper;
using Xunit;

namespace CaorenCup.Admin.Tests;

public class PenaltyPersistenceTests
{
    [Fact]
    public async Task Removal_waits_for_storage_and_world_callback()
    {
        var queue = new PenaltyQueue();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var events = new List<string>();
        var add = queue.Enqueue(async () =>
        {
            entered.SetResult();
            await release.Task;
            events.Add("write");
            await Task.Yield();
            events.Add("apply");
        });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var remove = queue.Enqueue(() =>
        {
            events.Add("remove");
            return Task.CompletedTask;
        });

        release.SetResult();
        await Task.WhenAll(add, remove).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new[] { "write", "apply", "remove" }, events);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Steam_id_does_not_match_another_players_name(bool multi)
    {
        var provider = new SqliteDatabaseProvider(":memory:");
        await using var db = await provider.CreateConnectionAsync();
        await db.ExecuteAsync("""
            CREATE TABLE sa_mutes(id INTEGER, player_steamid TEXT, player_name TEXT,
                type TEXT, status TEXT, server_id INTEGER, ends TIMESTAMP, duration INTEGER);
            INSERT INTO sa_mutes VALUES
                (1,'22','Bob','MUTE','ACTIVE',1,'2030-01-02 00:00:00',5),
                (2,'33','22','MUTE','ACTIVE',1,'2030-01-02 00:00:00',5);
            """);
        var ids = await db.QueryAsync<int>(provider.GetRetrieveMutesQuery(multi),
            new { pattern = "22", byId = true, muteType = "MUTE", serverid = 1 });
        Assert.Equal(new[] { 1 }, ids);
        var row = await db.QuerySingleAsync<MuteManager.ActiveMute>(provider.GetIsMutedQuery(multi, 1),
            new { PlayerSteamID = "22", CurrentTime = new DateTime(2030, 1, 1), serverid = 1 });
        Assert.Equal(new DateTime(2030, 1, 2), row.Ends);
        Assert.Equal(5, row.Duration);
    }

    [Theory]
    [InlineData(true, 3)]
    [InlineData(false, 2)]
    public async Task Unwarn_removes_only_latest_active_in_scope(bool multi, int expected)
    {
        var provider = new SqliteDatabaseProvider(":memory:");
        await using var db = await provider.CreateConnectionAsync();
        await db.ExecuteAsync("""
            CREATE TABLE sa_warns(id INTEGER, player_steamid TEXT, status TEXT, server_id INTEGER);
            INSERT INTO sa_warns VALUES (1,'22','ACTIVE',1),(2,'22','ACTIVE',1),
                (3,'22','ACTIVE',2),(4,'22','EXPIRED',1),(5,'33','ACTIVE',1);
            """);
        Assert.Equal(1, await db.ExecuteAsync(provider.GetUnwarnLastQuery(multi), new { steamid = "22", serverid = 1 }));
        Assert.Equal(expected, await db.QuerySingleAsync<int>("SELECT id FROM sa_warns WHERE status='EXPIRED' AND id<>4"));
    }
}
