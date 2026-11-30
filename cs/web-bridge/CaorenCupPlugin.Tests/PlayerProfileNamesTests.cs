using Xunit;

namespace CaorenCupPlugin.Tests;

public sealed class PlayerProfileNamesTests
{
    [Fact]
    public void MatchLocksWarmupNameAcrossEditsAndReconnectThenUnfreezes()
    {
        var names = new PlayerProfileNames();
        names.ObserveMatch("match-a");
        Assert.Equal("候场名字", names.Resolve("steam-a", 1, "Steam A", true, false, "候场名字"));
        Assert.Equal("候场名字", names.Resolve("steam-a", 1, "候场名字", true, true, "资料已更新"));
        names.Prune(new HashSet<string>());
        Assert.Equal("候场名字", names.Resolve("steam-a", 2, "Steam A", true, true, "资料已更新"));
        Assert.Equal("资料已更新", names.Resolve("steam-a", 2, "候场名字", true, false, "资料已更新"));
        Assert.Equal("Steam A", names.Resolve("steam-a", 2, "资料已更新", false, false, null));
    }

    [Fact]
    public void ANewMatchAndConnectionDoNotReuseThePreviousOverride()
    {
        var names = new PlayerProfileNames();
        names.ObserveMatch("a");
        names.Resolve("steam-a", 1, "Steam A", true, false, "旧名");
        names.ObserveMatch("b");
        Assert.Equal("新局锁名", names.Resolve("steam-a", 2, "Steam A", true, true, "新局锁名"));
        Assert.Equal("Steam B", names.Resolve("steam-b", 1, "Steam B", true, false, new string('测', 64)));
    }

    [Fact]
    public void AProfileFirstEditedDuringTheMatchKeepsTheOriginalSteamName()
    {
        var names = new PlayerProfileNames();
        names.ObserveMatch("a");
        Assert.Equal("Steam B", names.Resolve("steam-b", 1, "Steam B", true, false, null));
        Assert.Equal("Steam B", names.Resolve("steam-b", 1, "Steam B", true, true, "刚保存"));
        Assert.Equal("刚保存", names.Resolve("steam-b", 1, "Steam B", true, false, "刚保存"));
    }
}
