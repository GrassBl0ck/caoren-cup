package cn.caotaicup.venue;

import cn.caotaicup.core.CaotaiCupCore;
import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.util.Collection;
import java.util.List;
import java.util.Map;
import java.util.UUID;
import java.util.logging.Logger;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.Material;
import org.bukkit.entity.Player;
import org.bukkit.inventory.Inventory;
import org.bukkit.inventory.ItemStack;
import org.bukkit.plugin.Plugin;

/** Administrator selects the next map. The saved rotation resumes after the match. */
public final class MapVote {
    public record Option(String title, String tip, Material icon, Skyline.Style style) {}

    private final List<Option> options;
    private final Path marker;
    private final Logger log;
    private int cursor;

    public MapVote(Plugin owner, Option... choices) throws IOException {
        this(owner.getDataFolder().toPath(), owner.getLogger(), List.of(choices));
    }

    MapVote(Path folder, Logger log, List<Option> choices) throws IOException {
        if (choices.size() != 3) throw new IllegalArgumentException("需要三张地图");
        this.options = List.copyOf(choices);
        this.log = log;
        marker = Files.createDirectories(folder).resolve("next-map.txt");
        if (Files.isRegularFile(marker)) {
            var value = Files.readString(marker).strip();
            if (value.matches("[1-3]")) cursor = Integer.parseInt(value) - 1;
        }
    }

    public int cursor() { return cursor; }
    public Option option(int index) { return options.get(index); }
    public String introduction(int index) {
        var option = option(index);
        return option.title() + "：" + option.tip();
    }

    public void leave(UUID id) { /* Choice belongs to the match, not to a player. */ }

    public void display(Inventory view, Map<Integer, String> actions, UUID player) {
        for (int index = 0; index < options.size(); index++) {
            int number = index + 1;
            Option option = option(index);
            var icon = new ItemStack(option.icon());
            boolean next = index == cursor;
            icon.editMeta(meta -> {
                meta.itemName(Component.text(option.title() + (next ? "（下一场）" : ""), NamedTextColor.AQUA));
                meta.addItemFlags(org.bukkit.inventory.ItemFlag.HIDE_ATTRIBUTES);
                meta.lore(List.of(Component.text(option.tip(), NamedTextColor.WHITE)
                        .decoration(net.kyori.adventure.text.format.TextDecoration.ITALIC, false)));
                if (next) meta.setEnchantmentGlintOverride(true);
            });
            int slot = 10 + index * 2;
            view.setItem(slot, icon);
            actions.put(slot, "map" + number);
        }
    }

    public static String command(String[] args) {
        return args.length == 2 && args[0].equalsIgnoreCase("map") && args[1].matches("[1-3]")
                ? "map" + args[1] : null;
    }

    public void vote(Player player, String action, boolean waiting) {
        if (!player.hasPermission("caotaicup.manage.match")) {
            CaotaiCupCore.commonReply(player, "只有管理员能选地图。");
            return;
        }
        if (!waiting || !action.matches("map[1-3]")) {
            CaotaiCupCore.commonReply(player, "请在候场时选地图。");
            return;
        }
        int index = action.charAt(3) - '1';
        if (index == cursor) return;
        select(index);
        CaotaiCupCore.commonAnnouncement(org.bukkit.Bukkit.getOnlinePlayers(), "下一场使用" + option(cursor).title() + "。");
    }

    void select(int index) {
        if (index < 0 || index >= options.size()) throw new IllegalArgumentException("无效地图");
        cursor = index;
    }

    public int take(Collection<UUID> roster) {
        int winner = cursor;
        cursor = (winner + 1) % options.size();
        // A backend may shut down between games. Persist only the rotation, not player choices.
        try {
            Path temp = marker.resolveSibling("next-map.tmp");
            Files.writeString(temp, Integer.toString(cursor + 1));
            Files.move(temp, marker, StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING);
        } catch (IOException failure) {
            log.warning("[草台杯] 地图轮换仅在本次运行中生效：" + failure.getMessage());
        }
        return winner;
    }
}
