package cn.caotaicup.bedwars;

import cn.caotaicup.core.CaotaiCupCore;
import cn.caotaicup.core.ChatIcon;
import java.lang.reflect.Proxy;
import java.util.ArrayList;
import java.util.List;
import net.kyori.adventure.key.Key;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.TextComponent;
import net.kyori.adventure.text.TranslatableComponent;
import net.kyori.adventure.text.event.ClickEvent;
import net.kyori.adventure.text.format.NamedTextColor;
import net.kyori.adventure.text.serializer.plain.PlainTextComponentSerializer;

import org.bukkit.command.CommandSender;
import org.bukkit.entity.Player;

import static net.kyori.adventure.text.format.NamedTextColor.*;

public final class ChatIconTests {
    private static <T extends CommandSender> T recipient(Class<T> type, List<Component> inbox) {
        return type.cast(Proxy.newProxyInstance(type.getClassLoader(), new Class<?>[]{type}, (proxy, method, args) -> {
            if (!method.getName().equals("sendMessage")) throw new AssertionError(method.getName());
            inbox.add((Component) args[0]);
            return null;
        }));
    }

    private static void commonMessages() {
        var mine = new ArrayList<Component>();
        var other = new ArrayList<Component>();
        var player = recipient(Player.class, mine);
        var teammate = recipient(Player.class, other);
        CaotaiCupCore.commonReply(player, "已准备");
        CaotaiCupCore.commonReply(player, "已取消准备");
        CaotaiCupCore.commonAnnouncement(List.of(player, teammate), "5 秒后开局");
        assert mine.equals(List.of(ChatIcon.CUP.line(GREEN, "已准备"), ChatIcon.CUP.line(GREEN, "已取消准备"),
                ChatIcon.CUP.line(RED, "5 秒后开局")));
        assert other.equals(List.of(mine.getLast()));
        CaotaiCupCore.commonReply(recipient(CommandSender.class, other), "已准备");
        assert other.getLast().equals(CaotaiCupCore.notice(GREEN, "已准备"));
    }

    public static void main(String[] args) {
        commonMessages();
        var plain = PlainTextComponentSerializer.plainText();
        var body = Component.text("队友 » [草台杯] \ue100", AQUA).clickEvent(ClickEvent.runCommand("/ccmenu"));
        var modes = new String[]{"cup", "bedwars", "bedwars_retro", "spiritsky", "cushion_a", "cushion_b",
                "gooseduck", "quiet", "terrain", "blastball", "chain", "gravity",
                "disaster", "ricochet", "grapple", "devour", "vector", "crossage", "partyhub"};
        assert ChatIcon.values().length == modes.length;
        for (int slot = 0; slot < modes.length; slot++) {
            var icon = ChatIcon.forMode(modes[slot]);
            for (NamedTextColor channel : new NamedTextColor[]{GREEN, YELLOW, RED}) {
                var line = (TextComponent) icon.line(channel, body);
                assert line.content().equals("[") && channel.equals(line.color()) && line.children().size() == 3;
                var mark = (TranslatableComponent) line.children().get(0);
                assert mark.key().equals("caotaicup.chat.icon") && mark.fallback().equals("草台杯");
                var glyph = (TextComponent) mark.arguments().getFirst().value();
                assert glyph.content().equals(Character.toString(0xE100 + slot));
                assert Key.key("caotaicup:chat").equals(glyph.font()) && WHITE.equals(glyph.color());
                assert line.children().get(1).equals(Component.text("] "));
                assert line.children().get(2).equals(body);
                assert plain.serialize(line).equals("[草台杯] " + body.content());
                assert WHITE.equals(icon.line(channel, "玩法提示").children().getLast().color());
            }
        }
        // The same text in player channels is never parsed as a marker or restyled.
        assert Messages.line(YELLOW, body).equals(Component.text("[草台杯] ", YELLOW).append(body));
        assert CaotaiCupCore.notice(RED, body.content()).equals(
                Component.text("[草台杯] ", RED).append(Component.text(body.content(), WHITE)));
        assert Messages.personal("状态").equals(Component.text("[草台杯] ", GREEN).append(Component.text("状态", WHITE)));
        System.out.println("PASS: 19 icons, 3 channels, shared readiness routing, fallback, styled bodies and literal player chat");
    }
}
