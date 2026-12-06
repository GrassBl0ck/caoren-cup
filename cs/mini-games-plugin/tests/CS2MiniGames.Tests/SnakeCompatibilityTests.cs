using System.Security.Cryptography;
using CS2MiniGames.Framework;
using CS2MiniGames.Snake;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CS2MiniGames.Tests;

public sealed class SnakeCompatibilityTests
{
    [Fact]
    public void Board_wraps_at_the_edge_and_awards_ten_points_for_food()
    {
        var tick = TimeSpan.FromMilliseconds(100);
        using var game = new SessionFixture(tick, new FixedRandom(72));
        for (var step = 0; step < 9; step++) game.Session.Update(tick);
        Assert.Contains("0 分", game.Session.Render());
        game.Session.Update(tick);
        Assert.Contains("10 分", game.Session.Render());
        Assert.Empty(game.Results);
    }

    [Fact]
    public void Self_collision_saves_once_and_rank_names_cannot_inject_markup()
    {
        var tick = TimeSpan.FromMilliseconds(100);
        using var game = new SessionFixture(tick, new FixedRandom(65));
        game.Session.Update(tick);
        game.Session.HandleActions([MiniGameAction.Hold]);
        game.Session.Update(tick);
        game.Session.HandleActions([MiniGameAction.MoveRight]);
        game.Session.Update(tick);
        game.Session.HandleActions([MiniGameAction.SoftDrop]);
        game.Session.Update(tick);
        game.Session.Update(tick);
        Assert.Equal([10], game.Results);
        Assert.Contains("&lt;b&gt;", game.Session.Render());
        Assert.DoesNotContain("<b>player", game.Session.Render());
        game.Session.HandleActions([MiniGameAction.RotateCounterClockwise]);
        Assert.Contains("0 分", game.Session.Render());
    }

    [Fact]
    public void Migrating_old_sqlite_includes_committed_wal_scores_without_reimporting_after_clear()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "snake-fixtures", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var legacy = Path.Combine(directory, "database.db");
        var target = Path.Combine(directory, "snake.db");
        const ulong steamId = 76561198000000001;
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = legacy, Pooling = false }.ToString());
        connection.Open();
        using (var command = connection.CreateCommand())
        {
            command.CommandText =
                """
                PRAGMA journal_mode=WAL;
                PRAGMA wal_autocheckpoint=0;
                CREATE TABLE highscores (steamid UNSIGNED BIG INT NOT NULL PRIMARY KEY, score INT, name VARCHAR(64));
                CREATE TABLE meta(lastReset DATETIME);
                INSERT INTO highscores VALUES (76561198000000001, 50, 'old player');
                INSERT INTO meta VALUES ('2026-11-01 01:04:03');
                """;
            command.ExecuteNonQuery();
        }
        var original = HashOpenDatabaseFile(legacy);
        Assert.True(new FileInfo(legacy + "-wal").Length > 0);
        var originalJournal = HashOpenDatabaseFile(legacy + "-wal");
        var date = new DateTimeOffset(2026, 11, 1, 1, 4, 3, TimeSpan.Zero);
        using (var scores = new SnakeScores(target))
        {
            scores.Initialize(legacy, false);
            Assert.Equal(50, scores.Best(steamId));
            Assert.Equal(date, scores.LastReset());
            scores.Save(new(steamId, "same player", 40));
            Assert.Equal("old player", Assert.Single(scores.Top()).Name);
            scores.Save(new(steamId, "same player", 80));
            Assert.Equal(80, scores.Best(steamId));
            scores.Reset(true, date.AddDays(7));
            Assert.Equal(8, scores.Top().Count);
            Assert.Equal(date.AddDays(7), scores.LastReset());
        }
        using var reopened = new SnakeScores(target);
        reopened.Initialize(legacy, false);
        Assert.Equal(0, reopened.Best(steamId));
        Assert.Equal(original, HashOpenDatabaseFile(legacy));
        Assert.Equal(originalJournal, HashOpenDatabaseFile(legacy + "-wal"));
    }

    [Fact]
    public void Legacy_speed_range_and_both_schedule_options_are_supported()
    {
        var date = new DateTimeOffset(2026, 1, 31, 0, 0, 0, TimeSpan.Zero);
        var settings = new SnakeSettings { GameSpeed = 400, ResetScoresMonthly = true, ResetScoresWeekly = true };
        Assert.Equal(TimeSpan.FromMilliseconds(60), settings.MoveInterval);
        Assert.Equal(date.AddMonths(1), settings.NextReset(date));
        settings.ResetScoresMonthly = false;
        Assert.Equal(date.AddDays(7), settings.NextReset(date));
        settings.GameSpeed = 0;
        Assert.Equal(TimeSpan.FromMilliseconds(400), settings.MoveInterval);
    }

    private static byte[] HashOpenDatabaseFile(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return SHA256.HashData(stream);
    }

    private sealed class SessionFixture(TimeSpan tick, Random random) : IDisposable
    {
        internal List<int> Results { get; } = [];
        private SnakeSession? _session;
        internal SnakeSession Session => _session ??= new(0, 76561198000000001, tick, false, random,
            () => [new(76561198000000001, "<b>player", 10)], () => 10, Results.Add, () => { });
        public void Dispose() => _session?.Close();
    }

    private sealed class FixedRandom(int sample) : Random
    {
        public override int Next(int maxValue) => Math.Min(sample, maxValue - 1);
    }
}
