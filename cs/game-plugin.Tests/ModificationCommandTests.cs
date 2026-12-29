using CaorenCup.Contracts;
using CaorenCup.Features;
using CounterStrikeSharp.API.Modules.Utils;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public class ModificationCommandTests
{
    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    [InlineData("1e99")]
    [InlineData("bad")]
    public void Rejects_values_that_cannot_be_applied_as_finite_numbers(string text)
    {
        Assert.False(CaorenCupUtils.TryParseFiniteFloat(text, out _));
        Assert.False(CaorenCupUtils.TryParseOptionalFloat(text, 2, out _));
    }

    [Fact]
    public void Optional_number_supports_zero_and_keeps_the_current_value()
    {
        Assert.True(CaorenCupUtils.TryParseOptionalFloat("0", 2, out float zero));
        Assert.Equal(0, zero);
        Assert.True(CaorenCupUtils.TryParseOptionalFloat("-", 2, out float previous));
        Assert.Equal(2, previous);
    }

    [Theory]
    [InlineData("0", true, false)]
    [InlineData("1", false, true)]
    [InlineData("-", true, true)]
    [InlineData("-", false, false)]
    public void Optional_switch_supports_original_tokens(string text, bool current, bool expected)
    {
        Assert.True(CaorenCupUtils.TryParseOptionalSwitch(text, current, out bool value));
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("2")]
    [InlineData("off")]
    [InlineData("on")]
    [InlineData("")]
    public void Optional_switch_does_not_treat_a_typo_as_off(string text)
    {
        Assert.False(CaorenCupUtils.TryParseOptionalSwitch(text, true, out _));
    }

    [Theory]
    [InlineData("/bleed", "血量限制")]
    [InlineData("/1hp", "爆炸半径")]
    [InlineData("/lhimm", "额外速度")]
    [InlineData("/combat", "grenade-damage")]
    [InlineData("/loadout", "healthshot")]
    [InlineData("/preset", "reload")]
    public void Detailed_chat_help_exposes_actual_arguments(string command, string exampleArgument)
    {
        string[] output = CaorenCupCommandHelp.Lines(command).ToArray();
        Assert.StartsWith(command + " ·", output[0]);
        Assert.Contains(output, line => line.Contains(exampleArgument));
    }

    [Theory]
    [InlineData("bad")]
    [InlineData("12x")]
    [InlineData("147", "bad")]
    [InlineData("147", "10", "Infinity")]
    [InlineData("0", "10")]
    [InlineData("147", "10", "2", "extra")]
    public void Bomb_quiz_rejects_invalid_input_instead_of_enabling_type_one(params string[] args) =>
        Assert.False(CaorenCup.Features.BombQuizFeature.TryParseQuiz(args, out _, out _, out _));

    [Theory]
    [InlineData(CsTeam.Terrorist, false)]
    [InlineData(CsTeam.CounterTerrorist, true)]
    public void Bomb_quiz_accepts_only_the_first_correct_team_answer(CsTeam winner, bool survival)
    {
        var attempt = new BombQuizFeature.Attempt("12");
        Assert.False(attempt.TryAnswer(CsTeam.Spectator, "12"));
        Assert.False(attempt.TryAnswer(CsTeam.None, "12"));
        Assert.False(attempt.TryAnswer(winner, "10"));
        Assert.True(attempt.Pending);
        Assert.True(attempt.TryAnswer(winner, " 12 "));
        Assert.False(attempt.Pending);
        Assert.False(attempt.TryAnswer(CsTeam.CounterTerrorist, "12"));
        Assert.False(attempt.TryExpire());
        Assert.Equal(survival, attempt.Survival);
    }

    [Fact]
    public void Bomb_quiz_timeout_closes_only_its_own_attempt()
    {
        var first = new BombQuizFeature.Attempt("2");
        var second = new BombQuizFeature.Attempt("2");
        Assert.True(first.TryExpire());
        Assert.False(first.TryExpire());
        Assert.False(first.TryAnswer(CsTeam.Terrorist, "2"));
        Assert.True(first.Survival);
        Assert.True(second.TryAnswer(CsTeam.Terrorist, "2"));
        Assert.False(second.Survival);
    }

    [Fact]
    public void Bomb_quiz_keeps_the_actual_type_combination_and_times()
    {
        Assert.True(CaorenCup.Features.BombQuizFeature.TryParseQuiz(["147", "10", "2"], out int type, out float time, out float delay));
        Assert.Equal((147, 10f, 2f), (type, time, delay));
    }

    [Theory]
    [InlineData("/mod headshot 1; /mod reset", "/combat headshot 1; /combat reset")]
    [InlineData("/fh all 0.5; /MOD vampire 0.1", "/fh all 0.5; /combat vampire 0.1")]
    [InlineData("/mod; /mods; /modifications", "/mod; /mods; /modifications")]
    [InlineData("/combat vampire 0.1", "/combat vampire 0.1")]
    public void Stored_preset_hints_follow_combat_rename_without_changing_menu_aliases(string oldHint, string expected) =>
        Assert.Equal(expected, CaorenCup.Features.PresetFeature.NormalizeReplacementHint(oldHint));
}
