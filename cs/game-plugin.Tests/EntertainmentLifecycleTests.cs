using CaorenCup.Contracts;
using CaorenCup.Core;
using CaorenCup.Features.InGameMenu;
using CaorenCup.Gamemodes.Chaos;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class EntertainmentLifecycleTests
{
    [Fact]
    public void Only_first_time_participants_hold_the_round_and_the_full_custom_freeze_follows()
    {
        var clock = new FirstRoundGuideClock();
        var match = new FirstRoundGuideMatch("first", "random");
        var duration = FirstRoundGuideClock.Freeze("random", new Dictionary<string, string>
        {
            ["css_random_freeze"] = "60", ["css_random_upgrade"] = "1", ["css_random_extra"] = "30"
        });
        Assert.Equal(90, duration);
        Assert.Equal(125f, clock.Begin(match, 5, [1, 2], duration));
        Assert.True(clock.HoldsRoundPresentation("random"));
        Assert.Null(clock.ViewFor(3));
        long token = clock.ViewFor(1)!.Sequence;
        Assert.False(clock.Acknowledge(3, token, 7));
        Assert.True(clock.Acknowledge(1, token, 8));
        Assert.Null(clock.Update(8, [1, 2, 3]));
        Assert.Null(clock.ViewFor(1));
        Assert.Equal(99f, clock.Update(9, [1, 3]));
        Assert.False(clock.HoldsRoundPresentation("random"));
        Assert.Null(clock.Begin(match, 12, [2]));

        Assert.Null(clock.Begin(new("return", "chaos"), 150, []));
        Assert.False(clock.IsOpen);
        Assert.Equal(245f, clock.Begin(new("timeout", "chaos"), 200, [2]));
        Assert.False(clock.Acknowledge(2, token, 201));
        Assert.Null(clock.Update(229, [2]));
        Assert.Equal(245f, clock.Update(230, [2]));
        Assert.False(clock.IsOpen);
        Assert.Equal(355f, clock.Begin(new("skip", "random"), 300, [1]));
        Assert.True(clock.Acknowledge(1, clock.ViewFor(1)!.Sequence, 301));
        Assert.Equal(326f, clock.Update(301, [1]));
    }

    [Fact]
    public void Legacy_preferences_survive_per_player_per_mode_reset_and_restart()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """{"12":{"Volume":45}}""");
            var preferences = new PlayerPreferenceStore(path);
            Assert.False(preferences.Seen(12, "chaos"));
            Assert.False(preferences.Remember(0, "random"));
            Assert.False(preferences.Remember(12, "infection"));
            Assert.True(preferences.Remember(12, "chaos"));
            Assert.True(preferences.Remember(12, "chaos", "F32"));
            Assert.True(preferences.Remember(12, "random"));
            Assert.True(preferences.Remember(13, "chaos"));
            var reloaded = new PlayerPreferenceStore(path);
            Assert.False(reloaded.Remember(12, "chaos", "F32"));
            reloaded.ResetGuide(12, "chaos");
            var saved = new PlayerPreferenceStore(path);
            Assert.False(saved.Seen(12, "chaos"));
            Assert.False(saved.Seen(12, "chaos", "F32"));
            Assert.True(saved.Seen(12, "random"));
            Assert.True(saved.Seen(13, "chaos"));
            Assert.Equal(45, saved.Get("12").Volume);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Embedded_guide_resolves_each_link_and_restores_the_selected_card_and_page()
    {
        var guide = new FieldGuide("cards");
        Assert.Equal(71, guide.List.Length);
        Assert.All(guide.List, row => Assert.InRange(row.Levels.Length, 1, 3));
        Assert.Equal(42, new FieldGuide("games").List.Length);
        Assert.Equal(56, new FieldGuide("mods").List.Length);
        var ids = FieldGuide.Entries.Select(e => e.Id).ToHashSet();
        Assert.Equal(169, ids.Count);
        Assert.All(FieldGuide.Entries.SelectMany(e => e.Links), id => Assert.Contains(id, ids));
        Assert.True(guide.Navigate("grade"));
        Assert.All(guide.List, row => Assert.Equal("B", row.Quality));
        int index = Array.FindIndex(guide.List, FieldGuide.Rows, e => e.Links.Length != 0);
        Assert.True(index >= FieldGuide.Rows);
        while (guide.Page < index / FieldGuide.Rows) guide.Navigate("next");
        Assert.True(guide.Navigate("item" + index % FieldGuide.Rows));
        var source = guide.Selected!;
        Assert.True(guide.Navigate("related"));
        Assert.True(guide.Navigate("item0"));
        Assert.Equal(source.Links[0], guide.Selected!.Id);
        Assert.True(guide.Navigate("back"));
        Assert.Same(source, guide.Selected);
        Assert.Equal("蓝色", guide.Grade);
        Assert.Equal(index / FieldGuide.Rows, guide.Page);
        Assert.False(guide.Navigate("item8"));
        Assert.Equal("弹力忍者", Assert.Single(new FieldGuide("games", "f32").List).Name);
        Assert.NotEmpty(new FieldGuide("cards", "空中跳").List);
    }

    [Fact]
    public void Two_full_matches_swap_sides_reset_admin_changes_and_reject_stale_reports()
    {
        var ready = new DrawConditions(true, true, true, true, true, true, true, true, true);
        var draft = new ChaosDraft(new(), new Random(29));
        var book = new MatchBook();
        RoundReport? last = null;
        foreach (var mode in new[] { "chaos", "random", "chaos" })
        {
            book.Start(mode);
            if (last != null) Assert.False(book.Submit(last, _ => []));
            Assert.Null(book.Review);
            Assert.Equal(EntertainmentKind.Standard, book.Kind);
            Assert.True(draft.Allowed("F05"));
            if (mode == "chaos")
            {
                Assert.True(draft.Schedule("F05", [], ready));
                book.MarkCustom();
            }
            for (int number = 1; number <= 24; number++)
            {
                string game = "random";
                if (mode == "chaos")
                {
                    var pick = Assert.IsType<ChaosSelection>(draft.Next(ready));
                    draft.Commit(pick, 1, ready);
                    game = pick.Game.Id;
                    if (number <= 2) Assert.Equal("F05", game);
                    if (number == 1)
                    {
                        Assert.True(draft.Disable("F05", ready));
                        Assert.True(draft.Schedule("F32", ["H01", "H05"], ready));
                        book.MarkIntervention();
                        book.MarkCustom();
                    }
                    if (number == 3) Assert.Equal("F32", game);
                    if (number > 2) Assert.NotEqual("F05", game);
                }
                int team = number <= 12 ? 2 : 3;
                int winner = number % 2 == 1 ? team : 5 - team;
                last = new RoundReport(number, winner, game, game, "", "1", "",
                    [new("1", "甲", team, 1, 0, 0, 100), new("2", "乙", 5 - team, 0, 1, 0, 0)], [])
                    { Swapped = number > 12 };
                Assert.True(book.Submit(last, _ => []));
                Assert.False(book.Submit(last, _ => []));
            }
            Assert.Equal(24, book.Review!.Rounds.Count);
            Assert.Equal(12, book.Review.TeamA);
            Assert.Equal(12, book.Review.TeamB);
            Assert.Equal(mode == "chaos" ? EntertainmentKind.Intervention : EntertainmentKind.Standard, book.Review.Kind);
            book.Stop();
            draft.Reset();
            Assert.Null(book.Review);
            Assert.Null(draft.Current);
            Assert.Null(draft.Pending);
            Assert.False(draft.SwapNext);
            Assert.False(book.Submit(last!, _ => []));
        }
    }
}
