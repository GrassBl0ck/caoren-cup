package cn.caotaicup.bedwars;

import cn.caotaicup.core.ChatIcon;
import java.util.List;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import net.kyori.adventure.text.format.TextDecoration;
import org.bukkit.Material;
import org.bukkit.Sound;
import org.bukkit.entity.Player;
import org.bukkit.inventory.ItemStack;
import org.bukkit.plugin.java.JavaPlugin;

import static net.kyori.adventure.text.format.NamedTextColor.*;

final class Messages {
    private Messages() {}

    static Component line(NamedTextColor channel, Component body) {
        return Component.text("[草台杯] ", channel).append(body.colorIfAbsent(WHITE));
    }

    static Component personal(String text) {
        return line(GREEN, Component.text(text));
    }

    // Read the active map at send time: classic and retro share a single running backend.
    static Component system(NamedTextColor channel, Component body) {
        boolean retro = JavaPlugin.getPlugin(BedWarsPlugin.class).retro();
        return (retro ? ChatIcon.BEDWARS_RETRO : ChatIcon.BEDWARS).line(channel, body);
    }

    static void tell(Player player, String text) {
        player.sendMessage(system(GREEN, Component.text(text)));
    }

    static void announce(Iterable<? extends Player> players, Component body) {
        Component message = system(RED, body);
        players.forEach(player -> player.sendMessage(message));
    }

    static Component level(int tier) {
        return switch (tier) {
            case 1 -> Component.text("I", GREEN);
            case 2 -> Component.text("II", AQUA);
            case 3 -> Component.text("III", RED);
            default -> Component.text(tier, GOLD);
        };
    }

    static Component resource(Material type) {
        return switch (type) {
            case GOLD_INGOT -> Component.text("金", GOLD);
            case IRON_INGOT -> Component.text("铁", WHITE);
            case DIAMOND -> Component.text("钻石", AQUA);
            case EMERALD -> Component.text("绿宝石", GREEN);
            default -> throw new IllegalArgumentException(type.name());
        };
    }

    static Component amount(Material type, int count) {
        var unit = resource(type);
        return Component.text(count, unit.color()).appendSpace().append(unit);
    }

    static Component price(Material type, int cost) {
        return cost == 0 ? Component.text("已满级", GRAY) : amount(type, cost);
    }

    static void insufficient(BedWarsPlugin plugin, Player buyer) {
        rejected(plugin, buyer, Component.text("资源不足"));
    }

    static List<Component> lore(Component... lines) {
        return java.util.Arrays.stream(lines).map(line -> line.decoration(TextDecoration.ITALIC, false)).toList();
    }

    static ItemStack controls(String... actions) {
        var book = new ItemStack(Material.BOOK);
        book.editMeta(meta -> {
            meta.itemName(Component.text("操作说明", AQUA));
            meta.lore(lore(java.util.Arrays.stream(actions)
                    .map(action -> Component.text(action, WHITE)).toArray(Component[]::new)));
        });
        return book;
    }

    static void purchased(BedWarsPlugin plugin, Player buyer) {
        float volume = plugin.core().volume(buyer);
        if (volume > 0) buyer.playSound(buyer.getLocation(), Sound.ENTITY_EXPERIENCE_ORB_PICKUP, volume, 1f);
    }

    static void rejected(BedWarsPlugin plugin, Player buyer, Component reason) {
        float volume = plugin.core().volume(buyer);
        if (volume > 0) buyer.playSound(buyer.getLocation(), Sound.ENTITY_VILLAGER_NO, volume * .65f, 1.15f);
        buyer.sendActionBar(line(GREEN, reason));
    }
}
