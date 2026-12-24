using CaorenCup.Contracts;
using CaorenCup.Gamemodes.Chaos;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class ChaosSecretTests
{
    [Theory]
    [InlineData(1, 38)]
    [InlineData(2, 36)]
    [InlineData(3, 32)]
    [InlineData(4, 7)]
    [InlineData(5, 29)]
    [InlineData(6, 35)]
    [InlineData(7, 26)]
    [InlineData(8, 21)]
    [InlineData(9, 41)]
    [InlineData(10, 25)]
    [InlineData(11, 32)]
    [InlineData(12, 1)]
    [InlineData(13, 34)]
    [InlineData(14, 28)]
    [InlineData(15, 22)]
    public void Real_trigger_and_near_miss_are_distinct(int number, int game)
    {
        var key = $"chaos.hidden.{number:00}";
        Assert.DoesNotContain(Replay(false), e => e.Key == key);
        var trigger = Assert.Single(Replay(true), e => e.Key == key);
        Assert.True(trigger.Hidden);
        Assert.Equal(number is 7 or 8 or 9 or 12 or 13 or 14 ? 3 : 4, trigger.Priority);
        Assert.NotEmpty(trigger.Text);

        IReadOnlyList<Moment> Replay(bool valid)
        {
            var log = new ChaosEvidence(game, "bomb", ["H05", "M14", "W07", "H06"]);
            var a = log.Get("A", "甲", 2);
            var b = log.Get("B", "乙", 3);
            var c = log.Get("C", "丙", 2);
            var d = log.Get("D", "丁", 3);
            var e = log.Get("E", "戊", 2);
            switch (number)
            {
                case 1:
                    log.Save(a, valid ? .199 : .2);
                    break;
                case 2:
                    log.StrikeKill(a, b, valid ? b.Id : d.Id, true);
                    break;
                case 3:
                    log.BladeKill(a, b, new("blade", 11, valid ? 3 : 2, true));
                    break;
                case 4:
                    log.Ice(a, c, true, true);
                    log.Ice(a, e, true, false);
                    if (!valid) log.Ice(b, a, false, false);
                    log.Ice(a, log.Get("F", "己", 2), true, false);
                    break;
                case 5:
                    log.Exam(b, 60);
                    log.LateDefuse(valid ? .01 : 0);
                    break;
                case 6:
                    log.Revenge(b, a);
                    log.Revenge(a, valid ? b : d);
                    break;
                case 7:
                    log.Pulled(a, b);
                    log.Time = valid ? 1 : 1.001;
                    log.KnifeKill(b, a);
                    break;
                case 8:
                    a.Add("healing", valid ? 333 : 334);
                    a.Healed[c.Id] = 300;
                    c.Kills = 3;
                    break;
                case 9:
                    log.Crown(a);
                    log.Regicide(a, b, false);
                    log.Crown(c);
                    log.Time = valid ? 2 : 2.001;
                    log.Regicide(c, b, false);
                    break;
                case 10:
                    b.Add("fake", 2);
                    b.Add("defuse");
                    b.Add("plantDuration", valid ? 60.01 : 60);
                    break;
                case 11:
                    log.LastStand(a, b.Id, true, 1);
                    log.Time = valid ? .99 : 1;
                    log.BladeKill(a, b, new("blade"));
                    break;
                case 12:
                    log.Hover(a, 1.2);
                    log.HoverKill(a);
                    if (!valid) log.Hover(a, 3);
                    log.HoverKill(a);
                    break;
                case 13:
                    log.BladeKill(a, b, new("blade", Oxygen: true));
                    log.BladeKill(a, d, new("blade", Oxygen: true));
                    log.BladeKill(a, log.Get("F", "己", 3), new("blade", Oxygen: valid));
                    break;
                case 14:
                    log.Retaliation(b, a, valid ? a.Id : c.Id);
                    break;
                case 15:
                    log.Chain(a, b);
                    log.Chain(a, d);
                    log.Chain(b, c);
                    log.Chain(valid ? d : log.Get("F", "己", 3), e);
                    break;
            }
            return log.Secrets(2);
        }
    }

    [Theory]
    [InlineData(29, 23)]
    [InlineData(22, 24)]
    [InlineData(3, 25)]
    [InlineData(41, 27)]
    [InlineData(38, 28)]
    public void Hidden_awards_that_require_victory_do_not_unlock_on_a_draw(int game, int title)
    {
        var log = new ChaosEvidence(game, "bomb", []);
        var p = log.Get("A", "甲", 2);
        p.JoinedAtStart = p.Alive = true;
        switch (game)
        {
            case 29:
                p.Add("quizStreak", 3);
                log.Exam(p, 60);
                break;
            case 22:
                for (int n = 1; n <= 3; n++) log.Chain(p, log.Get(n.ToString(), "敌人", 3));
                break;
            case 3:
                p.Kills = 3;
                p.Add("lights", 3);
                break;
            case 41:
                log.Crown(p);
                for (int n = 1; n <= 3; n++) log.Regicide(log.Get(n.ToString(), "国王", 3), p, true);
                break;
            case 38:
                log.Save(p, 2);
                log.Save(p, .9);
                log.Save(p, 4);
                break;
        }
        log.Secrets(0);
        Assert.Empty(p.Achievements);
        log.Secrets(2);
        Assert.Equal(title, Assert.Single(p.Achievements));
    }

    [Fact]
    public void Golden_wave_requires_three_distinct_victims_and_one_after_the_third_wall()
    {
        var log = new ChaosEvidence(32, "kills", []);
        var player = log.Get("A", "甲", 2);
        var b = log.Get("B", "乙", 3);
        var c = log.Get("C", "丙", 3);
        var d = log.Get("D", "丁", 3);
        log.BladeKill(player, b, new("blade", 1, 0, true));
        log.BladeKill(player, c, new("blade", 1, 1, true));
        log.BladeKill(player, d, new("blade", 2, 3, true));
        Assert.DoesNotContain(26, player.Achievements);
        log.BladeKill(player, d, new("blade", 1, 3, true));
        Assert.Contains(26, player.Achievements);
    }

    [Fact]
    public void All_players_variant_requires_everyone_to_die()
    {
        var log = new ChaosEvidence(22, "bomb", []);
        var actors = Enumerable.Range(1, 5).Select(i => log.Get(i.ToString(), i.ToString(), 2 + i % 2)).ToArray();
        for (int i = 1; i < 5; i++) log.Chain(actors[i - 1], actors[i]);
        foreach (var p in actors) p.Deaths = 1;
        actors[^1].Alive = true;
        Assert.Contains("一挂鞭炮", Assert.Single(log.Secrets(2)).Text);
    }

    [Fact]
    public void Match_awards_exclude_retired_numbers_and_use_logical_sides_and_real_qualifiers()
    {
        var totals = new ChaosAwards();
        for (int round = 1; round <= 5; round++)
        {
            int side = round <= 2 ? 2 : 3;
            var log = new ChaosEvidence(round, round == 1 ? "kills" : "bomb", []);
            var p = log.Get("A", "甲", side);
            p.Kills = 20;
            p.Deaths = 2;
            p.Assists = 2;
            p["clutch"] = 3;
            p["defuse"] = 1;
            p.CarnivalKills = 3;
            p.Add("special", 2);
            p.Methods.Add(round.ToString());
            p.Killers["B"] = 2;
            log.Get("B", "乙", 5 - side);
            totals.Record(round, side, side == 3, 2, "A", log,
                [new Moment("s", "A", "隐藏", 4, true)]);
        }
        var awards = totals.Candidates(2, _ => 3).ToArray();
        Assert.DoesNotContain(awards, offer => offer.Number is 2 or 10 or 19 or 20 or 29);
        foreach (int n in new[] { 1, 3, 4, 5, 6, 7, 8, 9, 12, 16, 22, 30 })
            Assert.Contains(awards, offer => offer.Number == n && offer.Actor == "A");
        Assert.DoesNotContain(totals.Candidates(3, _ => 3), offer => offer.Number == 30);
        Assert.DoesNotContain(totals.Candidates(0, _ => 3), offer => offer.Number == 30);
    }
}
