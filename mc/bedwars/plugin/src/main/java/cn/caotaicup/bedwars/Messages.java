package cn.caotaicup.bedwars;

import java.util.List;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import net.kyori.adventure.text.format.TextDecoration;
import org.bukkit.Material;
import org.bukkit.Sound;
import org.bukkit.entity.Player;

import static net.kyori.adventure.text.format.NamedTextColor.*;

final class Messages {
    private Messages() {}

    static Component line(NamedTextColor channel, Component body) {
        return Component.text("[草台杯] ", channel).append(body.colorIfAbsent(WHITE));
    }

    static Component personal(String text) {
        return line(GREEN, Component.text(text));
    }

    static void tell(Player player, String text) {
        player.sendMessage(personal(text));
    }

    static void announce(Iterable<? extends Player> players, Component body) {
        Component message = line(RED, body);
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

    static Component shortage(Material type, int count) {
        return Component.text("还差 ", WHITE).append(amount(type, count));
    }

    static Component price(Material type, int cost, int missing) {
        if (cost == 0) return Component.text("已满级", GRAY);
        Component label = amount(type, cost);
        return missing <= 0 ? label : label.append(Component.text(" · ", DARK_GRAY)).append(shortage(type, missing));
    }

    static List<Component> lore(Component... lines) {
        return java.util.Arrays.stream(lines).map(line -> line.decoration(TextDecoration.ITALIC, false)).toList();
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
