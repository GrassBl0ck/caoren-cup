package com.caoren.cushionwars.probe;

import java.util.function.BiFunction;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;

/** 统一的聊天前缀，避免各处手写。 */
public final class ProbeText {

    // Each optional backend has its own plugin class loader.
    static BiFunction<NamedTextColor, String, Component> networkNotice;
    static BiFunction<NamedTextColor, String, Component> commonNotice;

    private ProbeText() {
    }

    private static Component line(String text, NamedTextColor standaloneColor) {
        if (networkNotice != null) return networkNotice.apply(NamedTextColor.GREEN, text);
        return Component.text("[草台杯] ", NamedTextColor.GREEN).append(Component.text(text, standaloneColor));
    }

    public static Component common(String text) {
        return commonNotice == null ? prefix(text) : commonNotice.apply(NamedTextColor.GREEN, text);
    }

    public static Component prefix(String text) {
        return line(text, NamedTextColor.GREEN);
    }

    public static Component info(String text) {
        return line(text, NamedTextColor.GRAY);
    }

    public static Component warn(String text) {
        return prefix(text);
    }

    public static Component console(String text) {
        return Component.text("[草台杯] ", NamedTextColor.GREEN)
                .append(Component.text(text, networkNotice == null ? NamedTextColor.GREEN : NamedTextColor.WHITE));
    }

    public static Component announcement(String text) {
        return networkNotice == null ? Component.text("[草台杯] " + text, NamedTextColor.RED)
                : networkNotice.apply(NamedTextColor.RED, text);
    }
}
