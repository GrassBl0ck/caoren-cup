using System.Text.Json;
using Xunit;

namespace CaotaiCupPlugin.Tests;

public class AbilityHistoryTests
{
    [Fact]
    public void Round_usage_keeps_namesakes_separate_and_missing_role_unknown()
    {
        using var stream = new MemoryStream();
        RecordOutbox.Serialize(stream, CaotaiCupPlugin.RehearseAbilityHistory());
        using var doc = JsonDocument.Parse(stream.ToArray());
        Assert.Equal("ability", doc.RootElement.GetProperty("mode").GetString());
        var round = doc.RootElement.GetProperty("round");
        var lines = round.GetProperty("players");
        Assert.Equal(1, lines[0].GetProperty("metrics").GetProperty("abilityUses").GetInt32());
        Assert.Equal(1, lines[1].GetProperty("metrics").GetProperty("abilityPurchases").GetInt32());
        Assert.False(lines[2].TryGetProperty("detail", out _));
        var rules = round.GetProperty("rules");
        Assert.Equal("医师 · 已释放", rules.GetProperty("A 队 · warmup").GetString());
        Assert.Equal("坦克 · 未释放 · 已买充能", rules.GetProperty("A 队 · warmup (2)").GetString());
    }
}
