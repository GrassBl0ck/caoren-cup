package cn.caotaicup.core;

import java.util.HashMap;
import java.util.Map;
import java.util.UUID;
import java.util.function.BiConsumer;
import java.util.function.BiPredicate;
import org.bukkit.entity.Player;

/** Only capture runs off-thread. Never call a gameplay handler while holding the lock. */
final class ChatRouter {
    // Object identity is the generation, even when the player switches back to the same channel.
    record Intent(Player session, boolean team) {}

    private final Map<UUID, Intent> intents = new HashMap<>();
    private final BiConsumer<Player, String> global;
    private final BiConsumer<Player, String> reject;
    private BiPredicate<Player, String> team = (player, text) -> false;

    ChatRouter(BiConsumer<Player, String> global, BiConsumer<Player, String> reject) {
        this.global = global;
        this.reject = reject;
    }

    synchronized void join(Player player) {
        intents.put(player.getUniqueId(), new Intent(player, false));
    }

    synchronized void quit(Player player) {
        Intent current = intents.get(player.getUniqueId());
        if (current != null && current.session() == player) intents.remove(player.getUniqueId());
    }

    synchronized void publish(UUID id, boolean selected) {
        intents.computeIfPresent(id, (key, old) -> new Intent(old.session(), selected));
    }

    synchronized void reset() {
        intents.replaceAll((id, old) -> new Intent(old.session(), false));
    }

    synchronized void bind(BiPredicate<Player, String> handler) {
        team = handler;
        reset();
    }

    synchronized void close() {
        intents.clear();
        team = (player, text) -> false;
    }

    synchronized Intent capture(UUID id) {
        return intents.get(id);
    }

    void deliver(Player sender, Intent sent, String input) {
        Intent current = capture(sender.getUniqueId());
        if (current == null || current.session() != sender || !sender.isOnline()) return;
        if (sent != current) {
            reject.accept(sender, "聊天状态已变化，消息未发送，请重试");
            return;
        }
        boolean explicitGlobal = input.startsWith("!");
        String text = explicitGlobal ? input.substring(1).stripLeading() : input;
        if (text.isBlank()) return;
        if (explicitGlobal || !sent.team()) {
            global.accept(sender, text);
        } else if (!team.test(sender, text)) {
            reject.accept(sender, "当前没有可用队伍，消息未发送");
        }
    }
}
