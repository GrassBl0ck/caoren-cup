using CaotaiCup.Features;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

public sealed class DoubleJumpCommandTests
{
    private readonly CaotaiCupConfig _config = new()
    {
        DoubleJump = new() { Target = "ct", MaxJumps = 4, Velocity = 275, AllowInstantJump = true }
    };
    private readonly DoubleJumpFeature _feature = new();
    private readonly List<string> _broadcasts = new();
    private int _saves;
    private int _help;

    public DoubleJumpCommandTests() => _feature.OnConfigParsed(_config);

    private void Run(params string[] args) =>
        _feature.ExecuteCommand(args, () => _help++, () => _saves++, _broadcasts.Add);

    [Theory]
    [InlineData(false, "tc")]
    [InlineData(true, "atl")]
    [InlineData(true, "VIP")]
    public void Invalid_target_replies_without_changing_saving_or_broadcasting(bool enabled, string target)
    {
        var settings = _config.DoubleJump;
        settings.Enabled = enabled;
        Run(target, "7", "500", "false");
        Assert.Equal(1, _help);
        Assert.Empty(_broadcasts);
        Assert.Equal(0, _saves);
        Assert.Equal((enabled, "ct", 4, 275f, true),
            (settings.Enabled, settings.Target, settings.MaxJumps, settings.Velocity, settings.AllowInstantJump));
    }

    [Theory]
    [InlineData("T", "t")]
    [InlineData("ct", "ct")]
    [InlineData("All", "all")]
    public void Valid_targets_keep_optional_defaults_and_save_and_broadcast_once(string input, string target)
    {
        Run(input, "3");
        var settings = _config.DoubleJump;
        Assert.Equal((true, target, 3, 300f, false),
            (settings.Enabled, settings.Target, settings.MaxJumps, settings.Velocity, settings.AllowInstantJump));
        SettledOnce();
    }

    [Fact]
    public void Explicit_optional_arguments_keep_their_meanings()
    {
        Run("all", "4", "225", "true");
        var settings = _config.DoubleJump;
        Assert.Equal((4, 225f, true), (settings.MaxJumps, settings.Velocity, settings.AllowInstantJump));
        SettledOnce();
    }

    [Fact]
    public void Zero_disables_and_preserves_other_values()
    {
        var settings = _config.DoubleJump;
        settings.Enabled = true;
        Run("0");
        Assert.Equal((false, "ct", 4, 275f, true),
            (settings.Enabled, settings.Target, settings.MaxJumps, settings.Velocity, settings.AllowInstantJump));
        SettledOnce();
    }

    [Theory]
    [InlineData("")]
    [InlineData("t")]
    [InlineData("all bad")]
    [InlineData("all 1")]
    [InlineData("ct 0")]
    [InlineData("t -3")]
    [InlineData("all 2 bad")]
    [InlineData("all 2 Infinity")]
    [InlineData("all 2 300 yes")]
    [InlineData("all 2 300 false extra")]
    [InlineData("0 ignored")]
    public void Bare_or_illegal_input_only_shows_help(string input)
    {
        var settings = _config.DoubleJump;
        settings.Enabled = true;
        Run(input.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal(1, _help);
        Assert.Empty(_broadcasts);
        Assert.Equal(0, _saves);
        Assert.Equal((true, "ct", 4, 275f, true),
            (settings.Enabled, settings.Target, settings.MaxJumps, settings.Velocity, settings.AllowInstantJump));
    }

    private void SettledOnce()
    {
        Assert.Equal(1, _saves);
        Assert.Single(_broadcasts);
        Assert.Equal(0, _help);
    }
}
