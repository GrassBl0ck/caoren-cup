package cn.caotaicup.bedwars;

import java.nio.file.Path;
import java.sql.Connection;
import java.sql.DriverManager;
import java.sql.SQLException;
import java.util.ArrayList;
import java.util.List;
import java.util.UUID;

/** One transaction covers the match key, per-player totals and the last fifty results. */
final class MatchHistory {
    enum Outcome { WIN, LOSS, DRAW, REMOVED }
    enum Ranking {
        WINS("wins", "胜场"), KILLS("kills", "击杀"), FINALS("finals", "最终击杀"), BEDS("beds", "拆床"),
        VOID("voids", "虚空死亡"), FIRE("fireballs", "使用火球"), TNT("tnt", "使用 TNT"),
        SURVIVAL("bedless", "无床生存秒数"), BLOCKS("placed", "搭建方块"), LOOT("loot", "拾取资源");

        final String column;
        final String label;
        Ranking(String column, String label) {
            this.column = column;
            this.label = label;
        }
    }

    record Score(UUID player, String name, Outcome outcome, int kills, int finals, int deaths,
                 int finalDeaths, int beds, int loot, int placed, int mined, int voids,
                 int fireballs, int tnt, int bedless) {}
    record Game(UUID id, String map, long ended, List<Score> scores) {
        Game { scores = List.copyOf(scores); }
    }
    record Summary(int wins, int losses, int draws, int kills, int finals, int deaths,
                   int finalDeaths, int beds, int loot, int placed, int mined, int voids,
                   int fireballs, int tnt, int bedless) {}
    record Recent(String map, long ended, Outcome outcome, int kills, int finals, int beds) {}
    record Leader(String name, int value) {}
    private final String url;

    MatchHistory(Path file) throws SQLException {
        url = "jdbc:sqlite:" + file.toAbsolutePath();
        try (Connection db = connect(); var statement = db.createStatement()) {
            statement.executeUpdate("CREATE TABLE IF NOT EXISTS settled(id TEXT PRIMARY KEY)");
            statement.executeUpdate("""
                    CREATE TABLE IF NOT EXISTS totals(
                        player TEXT PRIMARY KEY, name TEXT NOT NULL, wins INTEGER, losses INTEGER, draws INTEGER,
                        kills INTEGER, finals INTEGER, deaths INTEGER, finalDeaths INTEGER, beds INTEGER,
                        loot INTEGER, placed INTEGER, mined INTEGER, voids INTEGER, fireballs INTEGER,
                        tnt INTEGER, bedless INTEGER)
                    """);
            statement.executeUpdate("""
                    CREATE TABLE IF NOT EXISTS recent(
                        seq INTEGER PRIMARY KEY, game TEXT, player TEXT, map TEXT, ended INTEGER, outcome TEXT,
                        kills INTEGER, finals INTEGER, beds INTEGER, UNIQUE(game,player))
                    """);
            statement.executeUpdate("CREATE INDEX IF NOT EXISTS latest ON recent(player,seq DESC)");
        }
    }

    private Connection connect() throws SQLException {
        return DriverManager.getConnection(url);
    }

    boolean record(Game game) throws SQLException {
        try (Connection db = connect()) {
            db.setAutoCommit(false);
            try (var claim = db.prepareStatement("INSERT OR IGNORE INTO settled VALUES(?)")) {
                claim.setString(1, game.id().toString());
                if (claim.executeUpdate() == 0) {
                    db.rollback();
                    return false;
                }
                for (Score score : game.scores()) write(db, game, score);
                db.commit();
                return true;
            } catch (SQLException | RuntimeException error) {
                db.rollback();
                throw error;
            }
        }
    }

    private static void write(Connection db, Game game, Score score) throws SQLException {
        try (var totals = db.prepareStatement("""
                INSERT INTO totals VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)
                ON CONFLICT(player) DO UPDATE SET name=excluded.name,
                    wins=wins+excluded.wins, losses=losses+excluded.losses, draws=draws+excluded.draws,
                    kills=kills+excluded.kills, finals=finals+excluded.finals, deaths=deaths+excluded.deaths,
                    finalDeaths=finalDeaths+excluded.finalDeaths, beds=beds+excluded.beds, loot=loot+excluded.loot,
                    placed=placed+excluded.placed, mined=mined+excluded.mined, voids=voids+excluded.voids,
                    fireballs=fireballs+excluded.fireballs, tnt=tnt+excluded.tnt, bedless=bedless+excluded.bedless
                """);
             var recent = db.prepareStatement("""
                INSERT INTO recent(game,player,map,ended,outcome,kills,finals,beds) VALUES(?,?,?,?,?,?,?,?)
                """);
             var prune = db.prepareStatement("""
                DELETE FROM recent WHERE seq IN
                (SELECT seq FROM recent WHERE player=? ORDER BY seq DESC LIMIT -1 OFFSET 50)
                """)) {
            String id = score.player().toString();
            totals.setString(1, id);
            totals.setString(2, score.name());
            int[] fields = {score.outcome() == Outcome.WIN ? 1 : 0, score.outcome() == Outcome.LOSS ? 1 : 0,
                    score.outcome() == Outcome.DRAW ? 1 : 0, score.kills(), score.finals(), score.deaths(),
                    score.finalDeaths(), score.beds(), score.loot(), score.placed(), score.mined(), score.voids(),
                    score.fireballs(), score.tnt(), score.bedless()};
            for (int i = 0; i < fields.length; i++) totals.setInt(i + 3, fields[i]);
            totals.executeUpdate();

            recent.setString(1, game.id().toString());
            recent.setString(2, id);
            recent.setString(3, game.map());
            recent.setLong(4, game.ended());
            recent.setString(5, score.outcome().name());
            recent.setInt(6, score.kills());
            recent.setInt(7, score.finals());
            recent.setInt(8, score.beds());
            recent.executeUpdate();
            prune.setString(1, id);
            prune.executeUpdate();
        }
    }

    Summary totals(UUID id) throws SQLException {
        try (var db = connect(); var query = db.prepareStatement("SELECT * FROM totals WHERE player=?")) {
            query.setString(1, id.toString());
            try (var row = query.executeQuery()) {
                if (!row.next()) return new Summary(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
                return new Summary(row.getInt("wins"), row.getInt("losses"), row.getInt("draws"),
                        row.getInt("kills"), row.getInt("finals"), row.getInt("deaths"), row.getInt("finalDeaths"),
                        row.getInt("beds"), row.getInt("loot"), row.getInt("placed"), row.getInt("mined"),
                        row.getInt("voids"), row.getInt("fireballs"), row.getInt("tnt"), row.getInt("bedless"));
            }
        }
    }

    List<Recent> recent(UUID id) throws SQLException {
        try (var db = connect(); var query = db.prepareStatement("""
                SELECT map,ended,outcome,kills,finals,beds FROM recent WHERE player=? ORDER BY seq DESC LIMIT 50
                """)) {
            query.setString(1, id.toString());
            List<Recent> result = new ArrayList<>();
            try (var row = query.executeQuery()) {
                while (row.next()) result.add(new Recent(row.getString(1), row.getLong(2),
                        Outcome.valueOf(row.getString(3)), row.getInt(4), row.getInt(5), row.getInt(6)));
            }
            return result;
        }
    }

    List<Leader> best(Ranking ranking) throws SQLException {
        String query = "SELECT name," + ranking.column + " AS value FROM totals ORDER BY value DESC,player LIMIT 10";
        try (var db = connect(); var statement = db.createStatement(); var row = statement.executeQuery(query)) {
            List<Leader> result = new ArrayList<>();
            while (row.next()) result.add(new Leader(row.getString(1), row.getInt(2)));
            return result;
        }
    }
}
