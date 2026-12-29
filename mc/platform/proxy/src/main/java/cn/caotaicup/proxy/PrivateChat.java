package cn.caotaicup.proxy;

import com.velocitypowered.api.command.SimpleCommand;
import com.velocitypowered.api.proxy.Player;
import com.velocitypowered.api.proxy.ProxyServer;
import java.util.Arrays;
import java.util.Map;
import java.util.UUID;
import java.util.concurrent.ConcurrentHashMap;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;

/** Resolve names against currently authenticated proxy players, never a backend nickname. */
final class PrivateChat implements SimpleCommand {
    private final ProxyServer proxy;
    private final java.util.function.BiPredicate<Player, Player> allowed;
    private final Map<UUID, UUID> last = new ConcurrentHashMap<>();

    PrivateChat(ProxyServer proxy, java.util.function.BiPredicate<Player, Player> allowed) {
        this.proxy = proxy;
        this.allowed = allowed;
    }

    void remove(UUID id) {
        last.remove(id);
        last.values().removeIf(id::equals);
    }

    private static void tell(Player player, String text) {
        player.sendMessage(CaotaiCupProxy.message(text));
    }

    @Override public void execute(Invocation invocation) {
        if (!(invocation.source() instanceof Player from)) {
            invocation.source().sendMessage(Component.text("[草台杯] 请在游戏内使用私聊"));
            return;
        }
        String[] args = invocation.arguments();
        boolean reply = "r".equalsIgnoreCase(invocation.alias());
        if (args.length < (reply ? 1 : 2)) {
            tell(from, reply ? "用法： /r 内容" : "用法： /msg 玩家 内容");
            return;
        }
        UUID sender = from.getUniqueId();
        UUID previous = last.get(sender);
        if (reply && previous == null) {
            tell(from, "还没有可回复的玩家");
            return;
        }
        Player to = reply ? proxy.getPlayer(previous).orElse(null) : proxy.getPlayer(args[0]).orElse(null);
        if (to == null || !to.isActive() || to == from) {
            tell(from, "请选择另一位在线玩家");
            return;
        }
        if (!allowed.test(from, to)) {
            tell(from, "对局期间无法与该玩家私聊");
            return;
        }
        String body = String.join(" ", Arrays.copyOfRange(args, reply ? 0 : 1, args.length)).strip();
        if (body.isBlank()) return;
        from.sendMessage(CaotaiCupProxy.textNotice(NamedTextColor.GREEN, "你 → " + to.getUsername() + " » " + body));
        to.sendMessage(CaotaiCupProxy.textNotice(NamedTextColor.GREEN, from.getUsername() + " → 你 » " + body));
        last.put(sender, to.getUniqueId());
        last.put(to.getUniqueId(), sender);
    }
}
