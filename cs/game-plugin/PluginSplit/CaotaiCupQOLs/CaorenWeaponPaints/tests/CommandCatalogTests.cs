using CaotaiCup.WeaponPaints.Menus;
using Xunit;

namespace CaotaiCup.WeaponPaints.Tests;

public sealed class CommandCatalogTests
{
    [Theory]
    [InlineData("\"/music\"", true)]
    [InlineData("!SKIN", true)]
    [InlineData(".ws", true)]
    [InlineData("!1", false)]
    [InlineData("0.12", false)]
    [InlineData("/musicbox", false)]
    [InlineData("取消", false)]
    public void OnlyExactSkinCommandsInterruptPendingInput(string text, bool expected)
    {
        Assert.Equal(expected, SkinCommandCatalog.IsPlayerCommand(text, ["/", "!", "."]));
    }

    [Fact]
    public void ReleaseVersion_DoesNotContainDevelopmentSuffix()
    {
        Assert.Equal("1.9.0", CaorenWeaponPaintsPlugin.ReleaseVersion);
    }

    [Fact]
    public void PlayerAliases_KeepApprovedLegacyCommandsAndExcludeKill()
    {
        Assert.Contains("skin", SkinCommandCatalog.PlayerCommands.Keys);
        Assert.Contains("wp", SkinCommandCatalog.PlayerCommands.Keys);
        Assert.Contains("ws", SkinCommandCatalog.PlayerCommands.Keys);
        Assert.Contains("knife", SkinCommandCatalog.PlayerCommands.Keys);
        Assert.Contains("gloves", SkinCommandCatalog.PlayerCommands.Keys);
        Assert.Contains("agents", SkinCommandCatalog.PlayerCommands.Keys);
        Assert.Contains("music", SkinCommandCatalog.PlayerCommands.Keys);
        Assert.Contains("pin", SkinCommandCatalog.PlayerCommands.Keys);
        Assert.Contains("pins", SkinCommandCatalog.PlayerCommands.Keys);
        Assert.Contains("coin", SkinCommandCatalog.PlayerCommands.Keys);
        Assert.Contains("coins", SkinCommandCatalog.PlayerCommands.Keys);
        Assert.Contains("stattrak", SkinCommandCatalog.PlayerCommands.Keys);
        Assert.Contains("st", SkinCommandCatalog.PlayerCommands.Keys);
        Assert.DoesNotContain("kill", SkinCommandCatalog.PlayerCommands.Keys);
    }
}
