using System.Text.Json;
using Xunit;

namespace CaotaiCupPlugin.Tests;

public sealed class GameAbilityMenuBridgeTests
{
    [Fact]
    public void Heartbeat_reads_the_web_menu_projection_and_tolerates_older_web_replies()
    {
        var options = CaotaiCupPlugin.CreatePluginJsonOptions();
        var old = JsonSerializer.Deserialize<PluginHeartbeatResponse>("{}", options);
        Assert.Null(old!.GameAbilityMenu);
        var response = JsonSerializer.Deserialize<PluginHeartbeatResponse>("""
            {
              "matchId":"match-02",
              "gameAbilityMenu":{
                "matchId":"match-02","turn":"turn-2","phase":"AbilityDraft","banned":["tank"],
                "catalog":[{"id":"medic","name":"医师","passive":"治疗队友","active":"群体治疗","available":true,"globalUnique":false}],
                "seats":[{"steamId":"76561198000000001","mode":"pick","canAct":true,"confirmed":false,"deadline":12345678,
                  "limit":1,"batch":2,"batchCount":4,"selected":["medic"],"blocked":["tank"],
                  "teammates":[{"name":"队友","choices":[],"confirmed":false}]}]
              }
            }
            """, options);
        var menu = Assert.IsType<CaotaiCup.Contracts.GameAbilityMenuSnapshot>(response!.GameAbilityMenu);
        Assert.Equal("turn-2", menu.Turn);
        Assert.Equal("医师", Assert.Single(menu.Catalog).Name);
        var seat = Assert.Single(menu.Seats);
        Assert.Equal("76561198000000001", seat.SteamId);
        Assert.Equal(2, seat.Batch);
        Assert.Equal(["medic"], seat.Selected);
        Assert.Equal("队友", Assert.Single(seat.Teammates).Name);
    }
}
