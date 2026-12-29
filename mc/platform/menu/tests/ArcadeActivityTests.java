package cn.caotaicup.menu;

import cn.caotaicup.routing.Switchboard;
import java.nio.file.Files;
import java.util.Map;

public final class ArcadeActivityTests {
    public static void main(String[] args) throws Exception {
        var path = Files.createTempDirectory("arcade-room-counts-");
        System.setProperty("caotaicup.games", "bedwars=起床战争,partyhub=小游戏合集");
        var board = new Switchboard(path);
        String current = Switchboard.token();
        board.write("game.slot", current + " partyhub 42");
        var one = new ArcadeActivity(1, false);
        var rooms = Map.of("repel", one.plus(new ArcadeActivity(1, true)), "small_games/chess", one);
        ArcadeActivity.publish(board, current, rooms);
        assert ArcadeActivity.read(board).isEmpty();
        board.write("game.ready", "42");
        assert ArcadeActivity.read(board).equals(rooms);
        board.write("arcade.activity", board.read("arcade.activity").replace("\n", "\r\n"));
        assert ArcadeActivity.read(board).equals(rooms);
        assert rooms.get("repel").playing() && rooms.get("repel").people() == 2;
        board.write("game.slot", current + " bedwars 42");
        assert ArcadeActivity.read(board).isEmpty();
        board.write("game.slot", Switchboard.token() + " partyhub 42");
        assert ArcadeActivity.read(board).isEmpty();
        board.write("game.slot", current + " partyhub 42");
        board.write("arcade.activity", current + "\nrepel bad 1");
        assert ArcadeActivity.read(board).isEmpty();
        ArcadeActivity.publish(board, current, Map.of());
        assert ArcadeActivity.read(board).isEmpty();
        System.out.println("PASS: anonymous arcade room counts, inactive and stale snapshots, corrupt data and empty lobby");
    }
}
