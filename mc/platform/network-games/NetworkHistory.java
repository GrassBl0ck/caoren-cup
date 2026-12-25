package cn.caotaicup.network;

import java.nio.file.Path;
import java.sql.Connection;
import java.sql.DriverManager;
import java.sql.SQLException;
import java.util.ArrayList;
import java.util.List;
import java.util.UUID;

import static cn.caotaicup.network.NetworkSession.*;

/** One database per optional plugin directory. No bedwars columns or shared player inventory. */
final class NetworkHistory {
    record Recent(long ended, Outcome outcome, int actions) {}
    record Leader(String name, int value) {}
    record Report(int wins, int losses, int draws, int actions, List<Recent> recent,
                  List<Leader> winners, List<Leader> performers) {}
    private final String url;

    NetworkHistory(Path file) throws SQLException {
        url = "jdbc:sqlite:" + file.toAbsolutePath();
        try (var db = connect(); var sql = db.createStatement()) {
            sql.executeUpdate("CREATE TABLE IF NOT EXISTS settled(id TEXT PRIMARY KEY)");
            sql.executeUpdate("""
                    CREATE TABLE IF NOT EXISTS totals(
                      player TEXT PRIMARY KEY, name TEXT, wins INTEGER, losses INTEGER, draws INTEGER, actions INTEGER)
                    """);
            sql.executeUpdate("""
                    CREATE TABLE IF NOT EXISTS recent(
                      seq INTEGER PRIMARY KEY, player TEXT, ended INTEGER, outcome TEXT, actions INTEGER)
                    """);
            sql.executeUpdate("CREATE INDEX IF NOT EXISTS latest ON recent(player,seq DESC)");
        }
    }

    private Connection connect() throws SQLException { return DriverManager.getConnection(url); }

    boolean record(Result game) throws SQLException {
        try (var db = connect()) {
            db.setAutoCommit(false);
            try (var claim = db.prepareStatement("INSERT OR IGNORE INTO settled VALUES(?)")) {
                claim.setString(1, game.id().toString());
                if (claim.executeUpdate() == 0) {
                    db.rollback();
                    return false;
                }
                for (Score score : game.scores()) write(db, game.ended(), score);
                db.commit();
                return true;
            } catch (SQLException | RuntimeException error) {
                db.rollback();
                throw error;
            }
        }
    }

    private static void write(Connection db, long ended, Score score) throws SQLException {
        try (var totals = db.prepareStatement("""
                INSERT INTO totals VALUES(?,?,?,?,?,?)
                ON CONFLICT(player) DO UPDATE SET name=excluded.name,
                  wins=wins+excluded.wins, losses=losses+excluded.losses,
                  draws=draws+excluded.draws, actions=actions+excluded.actions
                """);
             var recent = db.prepareStatement("INSERT INTO recent(player,ended,outcome,actions) VALUES(?,?,?,?)");
             var prune = db.prepareStatement("""
                DELETE FROM recent WHERE seq IN
                  (SELECT seq FROM recent WHERE player=? ORDER BY seq DESC LIMIT -1 OFFSET 50)
                """)) {
            String id = score.player().toString();
            totals.setString(1, id);
            totals.setString(2, score.name());
            totals.setInt(3, score.outcome() == Outcome.WIN ? 1 : 0);
            totals.setInt(4, score.outcome() == Outcome.LOSS ? 1 : 0);
            totals.setInt(5, score.outcome() == Outcome.DRAW ? 1 : 0);
            totals.setInt(6, score.actions());
            totals.executeUpdate();
            recent.setString(1, id);
            recent.setLong(2, ended);
            recent.setString(3, score.outcome().name());
            recent.setInt(4, score.actions());
            recent.executeUpdate();
            prune.setString(1, id);
            prune.executeUpdate();
        }
    }

    Report read(UUID player) throws SQLException {
        try (var db = connect();
             var totals = db.prepareStatement("SELECT wins,losses,draws,actions FROM totals WHERE player=?");
             var recent = db.prepareStatement("SELECT ended,outcome,actions FROM recent WHERE player=? ORDER BY seq DESC LIMIT 50")) {
            recent.setString(1, player.toString());
            var rows = new ArrayList<Recent>();
            try (var rs = recent.executeQuery()) {
                while (rs.next()) rows.add(new Recent(rs.getLong(1), Outcome.valueOf(rs.getString(2)), rs.getInt(3)));
            }
            totals.setString(1, player.toString());
            try (var rs = totals.executeQuery()) {
                boolean found = rs.next();
                return new Report(found ? rs.getInt(1) : 0, found ? rs.getInt(2) : 0,
                        found ? rs.getInt(3) : 0, found ? rs.getInt(4) : 0,
                        List.copyOf(rows), leaders(db, "wins"), leaders(db, "actions"));
            }
        }
    }

    private static List<Leader> leaders(Connection db, String column) throws SQLException {
        var leaders = new ArrayList<Leader>();
        try (var sql = db.createStatement();
             var rs = sql.executeQuery("SELECT name," + column + " AS value FROM totals WHERE " + column
                     + ">0 ORDER BY value DESC,name,player LIMIT 10")) {
            while (rs.next()) leaders.add(new Leader(rs.getString(1), rs.getInt(2)));
        }
        return List.copyOf(leaders);
    }
}
