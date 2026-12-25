package com.caoren.cushionwars.probe;

import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;

/** 统一的聊天前缀，避免各处手写。 */
public final class ProbeText {

    // Each optional backend has its own plugin class loader.
    static boolean networkStyle;

    private ProbeText() {
    }

    public static Component prefix(String text) {
        return Component.text("[草台杯] ", NamedTextColor.GREEN)
                .append(Component.text(text, networkStyle ? NamedTextColor.WHITE : NamedTextColor.GREEN));
    }

    public static Component info(String text) {
        return Component.text("[草台杯] ", NamedTextColor.GREEN)
                .append(Component.text(text, networkStyle ? NamedTextColor.WHITE : NamedTextColor.GRAY));
    }

    public static Component warn(String text) {
        return Component.text("[草台杯] ", NamedTextColor.GREEN)
                .append(Component.text(text, networkStyle ? NamedTextColor.WHITE : NamedTextColor.GREEN));
    }
}
