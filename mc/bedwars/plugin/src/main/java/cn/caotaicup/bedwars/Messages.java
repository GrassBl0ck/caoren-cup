package cn.caotaicup.bedwars;

import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.entity.Player;

final class Messages {
    private Messages() {}

    static Component personal(String text) {
        return Component.text("[草台杯] " + text, NamedTextColor.GREEN);
    }

    static void tell(Player player, String text) {
        player.sendMessage(personal(text));
    }

    static void purchased(BedWarsPlugin plugin, Player buyer) {
        float volume = plugin.core().volume(buyer);
        if (volume > 0) buyer.playSound(buyer.getLocation(), org.bukkit.Sound.ENTITY_EXPERIENCE_ORB_PICKUP, volume, 1f);
    }

    static void announce(Iterable<? extends Player> players, String text) {
        Component message = Component.text("[草台杯] " + text, NamedTextColor.RED);
        players.forEach(player -> player.sendMessage(message));
    }
}
