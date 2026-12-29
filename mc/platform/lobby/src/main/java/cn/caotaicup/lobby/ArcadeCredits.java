package cn.caotaicup.lobby;

import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.List;
import net.kyori.adventure.inventory.Book;
import net.kyori.adventure.text.Component;

/** Plain text only: names and URLs in the credit list are never interpreted as commands. */
final class ArcadeCredits {
    private static final String SUMMARY = """
            MiniGames

            地图原作
            wifi_left (wifi_right)

            新大厅建筑
            合工大MC社

            草台杯改动
            增加分类导航和
            小游戏直达入口。""";
    private static final String LICENSE = """
            原地图与改编部分

            MiniGames
            地图许可证 1.0

            完整许可见原地图的
            LISENCE 文件。""";

    private ArcadeCredits() {}

    static Book load(Path file) throws IOException {
        var pages = Files.notExists(file) ? List.of(SUMMARY, LICENSE) : pages(Files.readString(file));
        if (pages.isEmpty()) throw new IOException("制作名单为空");
        return Book.book(Component.text("制作名单与许可"), Component.text("草台杯"),
                pages.stream().map(Component::text).toArray(Component[]::new));
    }

    static List<String> pages(String text) {
        var result = new ArrayList<String>();
        var lines = new ArrayList<String>();
        if (text.startsWith("\uFEFF")) text = text.substring(1);
        for (String line : text.lines().toList()) {
            if (line.equals("---")) {
                if (!lines.isEmpty()) result.add(String.join("\n", lines));
                lines.clear();
            } else {
                lines.add(line);
            }
        }
        if (!lines.isEmpty()) result.add(String.join("\n", lines));
        return result;
    }
}
