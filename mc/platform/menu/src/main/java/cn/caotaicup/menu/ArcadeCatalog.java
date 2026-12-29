package cn.caotaicup.menu;

import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;
import java.util.Set;

/** A local manifest shared by the lobby, proxy and the optional map adapter. */
public final class ArcadeCatalog {
    private ArcadeCatalog() {}

    private static final Set<String> CATEGORIES = Set.of("team", "arena", "race", "party", "mystery", "survival", "mind");
    private static final Set<String> EXCLUDED = Set.of("small_games/total", "boatwars", "car_race", "hide2", "partyhub");

    public record Game(String key, String category, boolean original, String name, String icon,
                       String goal, String rules, int quickplay) {
        public String backend() { return quickplay == 0 ? key : "partyhub"; }
    }

    public static List<Game> load() throws IOException {
        String control = System.getProperty("caotaicup.control");
        if (control == null) return List.of();
        Path file = Path.of(control, "arcade.tsv");
        if (Files.notExists(file)) return List.of();
        var lines = Files.readAllLines(file);
        if (lines.size() < 2 || !lines.getFirst().equals("key\tcategory\toriginal\tname\ticon\tgoal\trules\tquickplay")) {
            throw new IOException("小游戏目录表头或内容无效");
        }
        var games = new ArrayList<Game>();
        var keys = new HashSet<String>();
        var ids = new HashSet<Integer>();
        for (int i = 1; i < lines.size(); i++) {
            String[] row = lines.get(i).split("\t", -1);
            if (row.length != 8 || !row[0].matches("[a-z][a-z0-9_]{0,30}(/[a-z0-9_]{1,30})?")
                    || EXCLUDED.contains(row[0]) || !keys.add(row[0]) || !CATEGORIES.contains(row[1])
                    || !row[2].matches("true|false") || row[3].isBlank() || !row[4].matches("[A-Z0-9_]+")
                    || row[5].isBlank() || row[6].isBlank() || !row[7].matches("0|[1-9][0-9]{0,3}")) {
                throw new IOException("小游戏目录第 " + (i + 1) + " 行有误");
            }
            int number = Integer.parseInt(row[7]);
            // Reserved IDs in the pinned 26.4.1 map: list, rotation, upstream BedWars and abandoned entries.
            if (number != 0 && (number < 3 || number > 65 || number == 48 || row[0].equals("bedwars")
                    || !ids.add(number) || row[2].equals("true"))) {
                throw new IOException("小游戏编号不可用：" + number);
            }
            games.add(new Game(row[0], row[1], Boolean.parseBoolean(row[2]), row[3], row[4], row[5], row[6], number));
        }
        return List.copyOf(games);
    }
}
