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
    // Only enum literals reach SQL identifiers. Keep the original tables for old, unclassified games.
    enum Scope {
        ALL("", "总战绩"), CLASSIC("classic_", "经典"), RETRO("retro_", "复古");

        final String prefix;
        final String label;
        Scope(String prefix, String label) {
            this.prefix = prefix;
            this.label = label;
        }
    }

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
    record Game(UUID id, String map, long ended, Scope mode, List<Score> scores) {
        Game {
            if (mode == null || mode == Scope.ALL) throw new IllegalArgumentException("未指定起床模式");
            scores = List.copyOf(scores);
        }
    }
    record Summary(int wins, int losses, int draws, int kills, int finals, int deaths,
                   int finalDeaths, int beds, int loot, int placed, int mined, int voids,
                   int fireballs, int tnt, int bedless) {}
    record Recent(String map, long ended, Outcome outcome, int kills, int finals, int beds) {
        String mapLabel() {
            // Keep stored names intact. The old prefix is display text, not evidence of a match mode.
            String legacy = "复古 · ";
            return map.startsWith(legacy) ? "复古：" + map.substring(legacy.length()) : map;
        }
    }
    record Leader(String name, int value) {}
    private final String url;

    MatchHistory(Path file) throws SQLException {
        url = "jdbc:sqlite:" + file.toAbsolutePath();
        try (Connection db = connect(); var statement = db.createStatement()) {
            statement.executeUpdate("CREATE TABLE IF NOT EXISTS settled(id TEXT PRIMARY KEY)");
            for (Scope scope : Scope.values()) createTables(statement, scope.prefix);
        }
    }

    private static void createTables(java.sql.Statement statement, String prefix) throws SQLException {
        statement.executeUpdate("""
                    CREATE TABLE IF NOT EXISTS %stotals(
                        player TEXT PRIMARY KEY, name TEXT NOT NULL, wins INTEGER, losses INTEGER, draws INTEGER,
                        kills INTEGER, finals INTEGER, deaths INTEGER, finalDeaths INTEGER, beds INTEGER,
                        loot INTEGER, placed INTEGER, mined INTEGER, voids INTEGER, fireballs INTEGER,
                        tnt INTEGER, bedless INTEGER)
                    """.formatted(prefix));
        statement.executeUpdate("""
                    CREATE TABLE IF NOT EXISTS %srecent(
                        seq INTEGER PRIMARY KEY, game TEXT, player TEXT, map TEXT, ended INTEGER, outcome TEXT,
                        kills INTEGER, finals INTEGER, beds INTEGER, UNIQUE(game,player))
                    """.formatted(prefix));
        statement.executeUpdate("CREATE INDEX IF NOT EXISTS %slatest ON %srecent(player,seq DESC)"
                .formatted(prefix, prefix));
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
                for (Score score : game.scores()) {
                    write(db, game, score, Scope.ALL.prefix);
                    write(db, game, score, game.mode().prefix);
                }
                db.commit();
                return true;
            } catch (SQLException | RuntimeException error) {
                db.rollback();
                throw error;
            }
        }
    }

    private static void write(Connection db, Game game, Score score, String prefix) throws SQLException {
        try (var totals = db.prepareStatement("""
                INSERT INTO %stotals VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)
                ON CONFLICT(player) DO UPDATE SET name=excluded.name,
                    wins=wins+excluded.wins, losses=losses+excluded.losses, draws=draws+excluded.draws,
                    kills=kills+excluded.kills, finals=finals+excluded.finals, deaths=deaths+excluded.deaths,
                    finalDeaths=finalDeaths+excluded.finalDeaths, beds=beds+excluded.beds, loot=loot+excluded.loot,
                    placed=placed+excluded.placed, mined=mined+excluded.mined, voids=voids+excluded.voids,
                    fireballs=fireballs+excluded.fireballs, tnt=tnt+excluded.tnt, bedless=bedless+excluded.bedless
                """.formatted(prefix));
             var recent = db.prepareStatement("""
                INSERT INTO %srecent(game,player,map,ended,outcome,kills,finals,beds) VALUES(?,?,?,?,?,?,?,?)
                """.formatted(prefix));
             var prune = db.prepareStatement("""
                DELETE FROM %1$srecent WHERE seq IN
                (SELECT seq FROM %1$srecent WHERE player=? ORDER BY seq DESC LIMIT -1 OFFSET 50)
                """.formatted(prefix))) {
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

    Summary totals(UUID id, Scope scope) throws SQLException {
        String sql = "SELECT * FROM %stotals WHERE player=?".formatted(scope.prefix);
        try (var db = connect(); var query = db.prepareStatement(sql)) {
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

    List<Recent> recent(UUID id, Scope scope) throws SQLException {
        try (var db = connect(); var query = db.prepareStatement("""
                SELECT map,ended,outcome,kills,finals,beds FROM %srecent WHERE player=? ORDER BY seq DESC LIMIT 50
                """.formatted(scope.prefix))) {
            query.setString(1, id.toString());
            List<Recent> result = new ArrayList<>();
            try (var row = query.executeQuery()) {
                while (row.next()) result.add(new Recent(row.getString(1), row.getLong(2),
                        Outcome.valueOf(row.getString(3)), row.getInt(4), row.getInt(5), row.getInt(6)));
            }
            return result;
        }
    }

    List<Leader> best(Ranking ranking, Scope scope) throws SQLException {
        String query = "SELECT name," + ranking.column + " AS value FROM " + scope.prefix
                + "totals ORDER BY value DESC,player LIMIT 10";
        try (var db = connect(); var statement = db.createStatement(); var row = statement.executeQuery(query)) {
            List<Leader> result = new ArrayList<>();
            while (row.next()) result.add(new Leader(row.getString(1), row.getInt(2)));
            return result;
        }
    }
}
