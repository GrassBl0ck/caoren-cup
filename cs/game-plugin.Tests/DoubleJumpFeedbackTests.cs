using System.Collections.Generic;
using CaotaiCup.Features;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

public sealed class DoubleJumpFeedbackTests
{
    private readonly CaotaiCupConfig _config = new() { DoubleJump = new() };
    private readonly DoubleJumpFeature _feature = new();
    private readonly List<string> _broadcasts = new();
    private int _saves;
    private int _help;

    public DoubleJumpFeedbackTests() => _feature.OnConfigParsed(_config);

    [Fact]
    public void RepeatedSettingsReplaceThePreviousValues()
    {
        Run("all", "5", "410", "true");
        AssertUpdate(1, "all", 5, 410, true);
        Run("all", "3", "225", "false");
        AssertUpdate(2, "all", 3, 225, false);
    }

    [Fact]
    public void ReopeningUsesDefaultsInsteadOfTheClosedSettings()
    {
        Run("ct", "6", "480", "true");
        AssertUpdate(1, "ct", 6, 480, true);
        Run("0");
        Assert.False(_config.DoubleJump.Enabled);
        Assert.Null(_feature.GetPublicConfigInfo());
        AssertCounts(2);
        Assert.Contains("已禁用", _broadcasts[^1]);
        Run("ct", "2");
        AssertUpdate(3, "ct", 2, 300, false);
    }

    [Fact]
    public void SwitchingTargetsUpdatesBothPublicOutputs()
    {
        Run("t", "3", "275", "false");
        AssertUpdate(1, "t", 3, 275, false);
        Assert.Contains("(T阵营)", _feature.GetPublicConfigInfo());
        Run("ct", "3", "275", "false");
        AssertUpdate(2, "ct", 3, 275, false);
        Assert.Contains("(CT阵营)", _feature.GetPublicConfigInfo());
        Run("all", "3", "275", "false");
        AssertUpdate(3, "all", 3, 275, false);
        Assert.Contains("(所有人)", _feature.GetPublicConfigInfo());
    }

    [Fact]
    public void RejectedTargetBetweenUpdatesDoesNotSaveOrAnnounce()
    {
        Run("t", "4", "320", "true");
        AssertUpdate(1, "t", 4, 320, true);
        Run("spectator", "8", "500", "false");
        AssertUpdate(1, "t", 4, 320, true);
        Assert.Equal(1, _help);
        Run("ct", "2", "260", "false");
        AssertUpdate(2, "ct", 2, 260, false);
        Assert.Equal(1, _help);
    }

    [Fact]
    public void ChangingOnlyAscentPermissionChangesTheAnnouncement()
    {
        Run("ct", "3", "275", "true");
        AssertUpdate(1, "ct", 3, 275, true);
        string previous = _broadcasts[^1];
        Run("ct", "3", "275", "false");
        AssertUpdate(2, "ct", 3, 275, false);
        Assert.Contains("上升期起跳:允许", previous);
        Assert.Contains("上升期起跳:禁止", _broadcasts[^1]);
        Assert.Contains("上升期起跳:禁止", _feature.GetStatusInfo());
        Assert.Contains("上升期起跳：禁止", _feature.GetPublicConfigInfo());
    }

    private void Run(params string[] args) =>
        _feature.ExecuteCommand(args, () => _help++, () => _saves++, _broadcasts.Add);

    private void AssertUpdate(int count, string target, int jumps, int velocity, bool allowInstant)
    {
        var settings = _config.DoubleJump;
        Assert.Equal((true, target, jumps, (float)velocity, allowInstant),
            (settings.Enabled, settings.Target, settings.MaxJumps, settings.Velocity, settings.AllowInstantJump));
        AssertCounts(count);
        string message = _broadcasts[^1].Replace("\u0004", "").Replace("\u0001", "");
        Assert.Contains($"目标:{target.ToUpperInvariant()}", message);
        Assert.Contains($"次数:{jumps}", message);
        Assert.Contains($"力度:{velocity}", message);
    }

    private void AssertCounts(int count)
    {
        Assert.Equal(count, _saves);
        Assert.Equal(count, _broadcasts.Count);
    }
}
