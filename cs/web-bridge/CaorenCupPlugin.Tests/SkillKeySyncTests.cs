using System.Text.Json;
using CaorenCup.Contracts;
using Xunit;

namespace CaorenCupPlugin.Tests;

[Collection("Match authority")]
public sealed class SkillKeySyncTests
{
    [Fact]
    public void Heartbeat_keys_are_per_player_replaced_atomically_and_expire()
    {
        const ulong first = 76561198000000111;
        const ulong second = 76561198000000222;
        var packet = JsonSerializer.Deserialize<PluginHeartbeatResponse>("""
            {"playerProfiles":{"skillKeys":{
                "76561198000000111":["MOUSE4","KP_2","F10"],
                "76561198000000222":["K","MWHEELUP",null]
            }}}
            """)!.PlayerProfiles!.SkillKeys!;
        var owner = new object();
        try
        {
            RandomSkillKeyDirectory.Update(owner, packet, Environment.TickCount64 + 15_000);
            Assert.Equal("鼠标4", RandomSkillKeyDirectory.Read(first).Label(1));
            Assert.Equal("小键2", RandomSkillKeyDirectory.Read(first).Label(2));
            Assert.Equal("F10", RandomSkillKeyDirectory.Read(first).Label(3));
            Assert.Equal("K", RandomSkillKeyDirectory.Read(second).Label(1));
            Assert.Equal("滚轮↑", RandomSkillKeyDirectory.Read(second).Label(2));
            Assert.Equal("槽位3", RandomSkillKeyDirectory.Read(second).Label(3));
            packet.Remove(first.ToString());
            RandomSkillKeyDirectory.Update(owner, packet, Environment.TickCount64 + 15_000);
            Assert.Equal(default, RandomSkillKeyDirectory.Read(first));
            RandomSkillKeyDirectory.Clear(new object());
            Assert.Equal("K", RandomSkillKeyDirectory.Read(second).First);
            RandomSkillKeyDirectory.Update(owner, packet, Environment.TickCount64 - 1);
            Assert.Equal(default, RandomSkillKeyDirectory.Read(second));
        }
        finally { RandomSkillKeyDirectory.Clear(owner); }
    }

    [Fact]
    public void Invalid_key_reports_never_render_untrusted_text()
    {
        Assert.Equal(default, RandomSkillKeys.FromClient(["F", "F", "K"]));
        Assert.Equal(default, RandomSkillKeys.FromClient(["J"]));
        var keys = RandomSkillKeys.FromClient(["<font>", "MOUSE1", "X; quit"]);
        Assert.Equal(default, keys);
    }
}
