package cn.caotaicup.menu;

import io.papermc.paper.datacomponent.DataComponentTypes;
import io.papermc.paper.datacomponent.item.TooltipDisplay;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.TextDecoration;
import org.bukkit.Material;
import org.bukkit.inventory.ItemStack;

/** A GUI button is not a usable potion, book, weapon or record. Never apply to shop products. */
public final class MenuIcon {
    private MenuIcon() {}

    public static ItemStack of(Material type, Component label) {
        var item = new ItemStack(type);
        // The client derives names from potion and book contents ahead of item_name.
        item.editMeta(meta -> meta.customName(label.decoration(TextDecoration.ITALIC, false)));
        item.setData(DataComponentTypes.TOOLTIP_DISPLAY, TooltipDisplay.tooltipDisplay().addHiddenComponents(
                DataComponentTypes.ATTRIBUTE_MODIFIERS, DataComponentTypes.POTION_CONTENTS,
                DataComponentTypes.WRITTEN_BOOK_CONTENT, DataComponentTypes.JUKEBOX_PLAYABLE));
        return item;
    }
}
