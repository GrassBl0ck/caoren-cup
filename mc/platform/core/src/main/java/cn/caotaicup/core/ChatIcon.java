package cn.caotaicup.core;

import java.util.Locale;
import net.kyori.adventure.key.Key;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;

/** Chat notices only. Keep player chat, disconnect screens and action bars on their text paths. */
public enum ChatIcon {
    CUP('\ue100'),
    BEDWARS('\ue101'),
    BEDWARS_RETRO('\ue102'),
    SPIRITSKY('\ue103'),
    CUSHION_A('\ue104'),
    CUSHION_B('\ue105'),
    GOOSEDUCK('\ue106'),
    QUIET('\ue107'),
    TERRAIN('\ue108'),
    BLASTBALL('\ue109'),
    CHAIN('\ue10a'),
    GRAVITY('\ue10b'),
    DISASTER('\ue10c'),
    RICOCHET('\ue10d'),
    GRAPPLE('\ue10e'),
    DEVOUR('\ue10f'),
    VECTOR('\ue110'),
    CROSSAGE('\ue111'),
    PARTYHUB('\ue112');

    private final Component icon;

    ChatIcon(char glyph) {
        // The pack supplies "%s". Without it the client renders the original text, not a missing glyph.
        Component image = Component.text(String.valueOf(glyph), NamedTextColor.WHITE)
                .font(Key.key("caotaicup:chat"));
        icon = Component.translatable("caotaicup.chat.icon", "草台杯", image);
    }

    /** Used only after the backend has validated its built-in mode ID. */
    public static ChatIcon forMode(String mode) {
        return valueOf(mode.toUpperCase(Locale.ROOT));
    }

    public Component line(NamedTextColor channel, String text) {
        return line(channel, Component.text(text));
    }

    public Component line(NamedTextColor channel, Component body) {
        return Component.text("[", channel).append(icon).append(Component.text("] "))
                .append(body.colorIfAbsent(NamedTextColor.WHITE));
    }
}
