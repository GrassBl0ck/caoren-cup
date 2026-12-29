using System;
using CaorenDuel;
using Xunit;

namespace CaorenDuel.Tests;

public sealed class DuelCommandLifecycleTests
{
    [Fact]
    public void Rounds_reject_out_of_range_values_and_all_zero_then_accept_boundaries()
    {
        var session = new DuelGameSession();
        var original = session.Config;

        Reject(session, "rounds", "-1", "16", "12");
        Reject(session, "rounds", "8", "100", "12");
        Reject(session, "rounds", "0", "0", "0");

        Apply(session, "rounds", "0", "99", "1");
        Assert.Equal(original with { PistolRounds = 0, RifleRounds = 99, SniperRounds = 1 }, session.Config);
    }

    [Fact]
    public void Time_rejects_nonfinite_and_out_of_range_values_then_accepts_both_limits()
    {
        var session = new DuelGameSession();
        var original = session.Config;

        foreach (var value in new[] { "NaN", "Infinity", "0.249", "5.001" })
            Reject(session, "time", value);

        Apply(session, "time", "0.25");
        Assert.Equal(original with { RoundTimeMinutes = 0.25 }, session.Config);
        Apply(session, "time", "5");
        Assert.Equal(original with { RoundTimeMinutes = 5 }, session.Config);
    }

    [Fact]
    public void Unsupported_nades_preserves_previous_mode_and_corrected_input_applies()
    {
        var session = new DuelGameSession();
        Apply(session, "nades", "random3");
        Assert.Equal("random3", session.Config.UtilityMode);
        var previous = session.Config;

        Reject(session, "nades", "random4");
        Apply(session, "nades", "FULL");
        Assert.Equal(previous with { UtilityMode = "full" }, session.Config);
    }

    [Fact]
    public void Failed_start_leaves_config_editable_but_successful_start_locks_it()
    {
        var session = new DuelGameSession();
        var t = new DuelParticipant("1", "T", DuelTeam.Terrorist);
        var ct = new DuelParticipant("2", "CT", DuelTeam.CounterTerrorist);

        Assert.False(session.TryStart([t], out var startError));
        Assert.False(string.IsNullOrWhiteSpace(startError));
        Assert.Equal(DuelLifecycle.Idle, session.Lifecycle);
        Apply(session, "time", "2");
        Assert.Equal(2d, session.Config.RoundTimeMinutes);

        Assert.True(session.TryStart([t, ct], out startError), startError);
        Assert.Equal(DuelLifecycle.Running, session.Lifecycle);
        Reject(session, "time", "3");
        Assert.Equal(2d, session.Config.RoundTimeMinutes);
    }

    private static void Apply(DuelGameSession session, params string[] args)
    {
        Assert.True(session.TryUpdateConfig(ParseConfig(session.Config, args), out var error), error);
    }

    private static void Reject(DuelGameSession session, params string[] args)
    {
        var previous = session.Config;
        Assert.False(session.TryUpdateConfig(ParseConfig(previous, args), out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.Equal(previous, session.Config);
    }

    private static DuelGameConfig ParseConfig(DuelGameConfig current, string[] args) =>
        DuelAdminCommandParser.Parse(args) switch
        {
            { Kind: DuelAdminCommandKind.Rounds, Rounds: { } rounds } => current with
            {
                PistolRounds = rounds.Pistol, RifleRounds = rounds.Rifle, SniperRounds = rounds.Sniper
            },
            { Kind: DuelAdminCommandKind.Time, RoundTimeMinutes: { } minutes } => current with { RoundTimeMinutes = minutes },
            { Kind: DuelAdminCommandKind.Nades, Value: { } mode } => current with { UtilityMode = mode },
            var command => throw new InvalidOperationException($"无法将 {string.Join(" ", args)} 应用为配置：{command.Kind} {command.Error}")
        };
}
