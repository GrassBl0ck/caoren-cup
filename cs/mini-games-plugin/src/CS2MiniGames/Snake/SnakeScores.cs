using System.Globalization;
using Microsoft.Data.Sqlite;

namespace CS2MiniGames.Snake;

internal sealed record SnakeScore(ulong SteamId, string Name, int Score);

internal sealed class SnakeScores(string databasePath) : IDisposable
{
    private SqliteConnection? _connection;
    private static readonly int[] DemoScores = [400, 300, 150, 120, 100, 75, 50, 0];

    internal void Initialize(string legacyPath, bool placeholders)
    {
        if (!File.Exists(databasePath) && File.Exists(legacyPath))
            Migrate(legacyPath, databasePath);

        _connection = Open(databasePath, SqliteOpenMode.ReadWriteCreate);
        using var command = _connection.CreateCommand();
        command.CommandText =
            """
            CREATE TABLE IF NOT EXISTS highscores (
                steamid INTEGER NOT NULL PRIMARY KEY,
                score INT NOT NULL DEFAULT 0,
                name VARCHAR(64)
            );
            CREATE TABLE IF NOT EXISTS meta (lastReset DATETIME DEFAULT CURRENT_TIMESTAMP);
            INSERT INTO meta (lastReset) SELECT CURRENT_TIMESTAMP WHERE NOT EXISTS (SELECT 1 FROM meta);
            """;
        command.ExecuteNonQuery();
        if (placeholders) AddPlaceholders();
    }

    private static void Migrate(string legacyPath, string target)
    {
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".migration";
        try
        {
            using (var source = Open(legacyPath, SqliteOpenMode.ReadOnly))
            using (var copy = Open(temporary, SqliteOpenMode.ReadWriteCreate))
            {
                // SQLite copies committed data including changes in the write-ahead log.
                source.BackupDatabase(copy);
                using var validate = copy.CreateCommand();
                validate.CommandText = "SELECT steamid, score, name FROM highscores LIMIT 0; SELECT lastReset FROM meta LIMIT 0;";
                validate.ExecuteNonQuery();
            }
            File.Move(temporary, target);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = mode,
            Pooling = false
        }.ToString());
        try { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }

    internal IReadOnlyList<SnakeScore> Top(int limit = 8)
    {
        using var command = _connection!.CreateCommand();
        command.CommandText = "SELECT steamid, name, score FROM highscores ORDER BY score DESC, steamid ASC LIMIT $limit;";
        command.Parameters.AddWithValue("$limit", limit);
        using var rows = command.ExecuteReader();
        var result = new List<SnakeScore>();
        while (rows.Read())
            result.Add(new((ulong)rows.GetInt64(0), rows.IsDBNull(1) ? "玩家" : rows.GetString(1), rows.GetInt32(2)));
        return result;
    }

    internal int Best(ulong steamId)
    {
        using var command = _connection!.CreateCommand();
        command.CommandText = "SELECT score FROM highscores WHERE steamid = $id;";
        command.Parameters.AddWithValue("$id", (long)steamId);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    internal void Save(SnakeScore score, SqliteTransaction? transaction = null)
    {
        using var command = _connection!.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            INSERT INTO highscores (steamid, name, score) VALUES ($id, $name, $score)
            ON CONFLICT(steamid) DO UPDATE SET score=excluded.score, name=excluded.name
            WHERE excluded.score > highscores.score;
            """;
        command.Parameters.AddWithValue("$id", (long)score.SteamId);
        command.Parameters.AddWithValue("$name", score.Name);
        command.Parameters.AddWithValue("$score", score.Score);
        command.ExecuteNonQuery();
    }

    internal DateTimeOffset LastReset()
    {
        using var command = _connection!.CreateCommand();
        command.CommandText = "SELECT lastReset FROM meta LIMIT 1;";
        if (command.ExecuteScalar() is string timestamp && DateTimeOffset.TryParse(timestamp,
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var reset)) return reset;
        throw new InvalidDataException("贪吃蛇榜单的重置时间无效。");
    }

    internal void Reset(bool placeholders, DateTimeOffset now)
    {
        using var transaction = _connection!.BeginTransaction();
        using var command = _connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM highscores; UPDATE meta SET lastReset = $date;";
        command.Parameters.AddWithValue("$date", now.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
        if (placeholders) AddPlaceholders(transaction);
        transaction.Commit();
    }

    private void AddPlaceholders(SqliteTransaction? transaction = null)
    {
        for (var i = 0; i < DemoScores.Length; i++)
        {
            var steamId = (ulong)(i + 1);
            using var command = _connection!.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT OR IGNORE INTO highscores (steamid, name, score) VALUES ($id, $name, $score);";
            command.Parameters.AddWithValue("$id", (long)steamId);
            command.Parameters.AddWithValue("$name", $"示范成绩 {i + 1}");
            command.Parameters.AddWithValue("$score", DemoScores[i]);
            command.ExecuteNonQuery();
        }
    }

    public void Dispose() => _connection?.Dispose();
}
