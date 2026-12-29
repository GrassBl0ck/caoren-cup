package cn.caotaicup.bedwars;

import net.kyori.adventure.text.format.TextDecoration;
import cn.caotaicup.menu.MenuIcon;
import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.util.ArrayList;
import java.util.Collections;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;
import java.util.logging.Level;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.Bukkit;
import org.bukkit.Material;
import org.bukkit.configuration.file.YamlConfiguration;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.Listener;
import org.bukkit.event.inventory.ClickType;
import org.bukkit.event.inventory.InventoryClickEvent;
import org.bukkit.inventory.Inventory;
import org.bukkit.inventory.ItemStack;

import static cn.caotaicup.bedwars.Catalog.Section;

final class ItemShop implements Listener {
    private static final int HELP = 50;
    // Keep ARMOR as a product category for upgrades and existing saved preferences.
    private static final List<Section> TABS = List.of(Section.QUICK, Section.BLOCKS, Section.MELEE,
            Section.TOOLS, Section.RANGED, Section.POTIONS, Section.UTILITY);
    private static final List<Integer> GRID = List.of(19,20,21,22,23,24,25,28,29,30,31,32,33,34,37,38,39,40,41,42,43);
    private static final List<String> DEFAULTS = List.of(
            "wool", "concrete", "END_STONE_BRICKS", "OAK_PLANKS", "glass", "LADDER", "OBSIDIAN",
            "COPPER_SWORD", "IRON_SWORD", "armor", "pick", "axe", "shears", "STICK",
            "bow", "arrow", "crossbow", "speed", "jump", "invisible", "feather");
    private final BedWarsPlugin plugin;
    private final RoundEvents events;
    private final BaseSupplies supplies;

    ItemShop(BedWarsPlugin plugin, RoundEvents events, BaseSupplies supplies) {
        this.plugin = plugin;
        this.events = events;
        this.supplies = supplies;
    }

    private static final class Page implements ShopWindow {
        private final UUID match;
        private final String team;
        private final Inventory inventory;
        private final Map<String, Catalog.Offer> products = new LinkedHashMap<>();
        private final Path file;
        private final YamlConfiguration settings = new YamlConfiguration();
        private final List<String> quick = new ArrayList<>(DEFAULTS);
        private final String[] visible = new String[21];
        private Section section = Section.QUICK;
        private int selected = -1;
        private String targetKey;
        private boolean writable = true;
        private final boolean preview;
        private int confirming = -1;

        Page(UUID match, String team, Path file, Material wool) {
            preview = file == null;
            inventory = Bukkit.createInventory(this, 54, Component.text(preview ? "物品商店配色预览" : "物品商店"));
            this.match = match;
            this.team = team;
            this.file = file;
            for (var offer : Catalog.products(wool)) products.put(offer.id(), offer);
        }

        @Override public Inventory getInventory() { return inventory; }
    }

    void open(Player player) {
        BedWarsMatch match = plugin.match();
        UUID id = player.getUniqueId();
        Path file = plugin.getDataFolder().toPath().resolve("shops").resolve(id + ".yml");
        Page page = new Page(match.id(), match.participant(id).team(), file, supplies.wool(player));
        if (!Files.notExists(file)) {
            try {
                page.settings.load(file.toFile());
                List<String> quick = page.settings.getStringList("quick");
                if (quick.size() != GRID.size()) throw new IOException("快捷栏配置长度无效");
                page.quick.clear();
                page.quick.addAll(quick);
            } catch (Exception error) {
                page.writable = false;
                Messages.tell(player, "快捷设置读取失败，暂用默认布局");
            }
        }
        render(page, player);
        player.openInventory(page.inventory);
    }

    void preview(Player player) {
        Page page = new Page(plugin.match().id(), null, null, Material.CYAN_WOOL);
        render(page, player);
        player.openInventory(page.inventory);
    }

    private static ItemStack icon(Material material, String name) {
        return MenuIcon.of(material, Component.text(name, NamedTextColor.AQUA));
    }

    private static ItemStack decoration(Material material) {
        var item = new ItemStack(material);
        item.editMeta(meta -> meta.setHideTooltip(true));
        return item;
    }

    private static void tab(Page page, int slot, Section section) {
        String title = section == page.section ? "◆ " + section.label : section.label;
        page.inventory.setItem(slot, icon(section.icon, title));
    }

    private void render(Page page, Player player) {
        Inventory inv = page.inventory;
        inv.clear();
        java.util.Arrays.fill(page.visible, null);
        if (page.confirming >= 0) {
            String action = page.confirming == 46 ? "清空快捷购买" : "恢复默认布局及快捷栏位置";
            inv.setItem(21, icon(Material.BARRIER, "确认" + action));
            inv.setItem(23, icon(Material.ARROW, "取消，保留当前设置"));
            return;
        }
        var effects = plugin.core().effects();
        int style = effects.style(player, cn.caotaicup.core.Effect.SHOP);
        if (page.preview || style != 0) {
            for (int slot = 9; slot < 18; slot++) {
                inv.setItem(slot, decoration(effects.shopGlass(player, slot)));
            }
            inv.setItem(45, decoration(style == 2 ? Material.NAUTILUS_SHELL : Material.SUNFLOWER));
            Material badge = style == 2 ? Material.HEART_OF_THE_SEA : Material.HONEYCOMB;
            inv.setItem(53, decoration(badge));
        }
        for (int slot = 0; slot < TABS.size(); slot++) tab(page, slot, TABS.get(slot));
        if (page.preview) {
            inv.setItem(49, icon(Material.ARROW, "返回特效与装扮"));
        } else {
            tab(page, 8, Section.SETTINGS);
        }

        for (var offer : supplies.equipment(player).upgrades()) page.products.put(offer.id(), offer);
        if (page.targetKey != null) {
            int selected = page.settings.getInt(page.targetKey, -1);
            String target = page.targetKey.startsWith("category.") ? page.section.label
                    : page.products.get(page.targetKey.substring("product.".length())).name();
            inv.setItem(13, icon(Material.HOPPER, "为" + target + "选择快捷栏位置"));
            for (int i = 0; i < 9; i++) {
                var button = icon(i == selected ? Material.ENDER_CHEST : Material.CHEST,
                        (i == selected ? "◆ " : "") + "第 " + (i + 1) + " 格");
                button.setAmount(i + 1);
                inv.setItem(27 + i, button);
            }
            if (selected >= 0) inv.setItem(46, icon(Material.BARRIER, "清除指定位置"));
            inv.setItem(49, icon(Material.ARROW, "返回，不改位置"));
            return;
        }
        boolean editing = page.section == Section.SETTINGS;
        if (!page.preview) {
            inv.setItem(HELP, Messages.controls(editing ? "左键选两格交换" : "左键购买",
                    editing ? "Shift + 左键移除" : "Shift + 左键增删快捷购买", "右键指定快捷栏位置"));
        }
        List<String> ids = editing || page.section == Section.QUICK ? page.quick
                : page.products.values().stream().filter(p -> p.section() == page.section).map(Catalog.Offer::id).toList();
        for (int i = 0; i < GRID.size(); i++) {
            // Leave the third row to the single armour upgrade without changing
            // product ids, quick-buy positions or the armour transaction.
            String id = i < ids.size() ? ids.get(i) : "";
            if (page.section == Section.MELEE && GRID.get(i) == 40) id = "armor";
            var offer = page.products.get(id);
            if (offer == null) {
                if (editing) inv.setItem(GRID.get(i), i == page.selected
                        ? icon(Material.LIME_STAINED_GLASS_PANE, "已选空位")
                        : icon(Material.GRAY_STAINED_GLASS_PANE, "空位"));
                continue;
            }
            page.visible[i] = offer.id();
            var stack = offer.item().clone();
            boolean upgrade = offer.section() == Section.ARMOR || offer.id().equals("pick") || offer.id().equals("axe");
            String title = (page.selected == i ? "◆ " : "") + (upgrade && offer.price() > 0 ? "下一级：" : "")
                    + offer.name() + " ×" + stack.getAmount();
            stack.editMeta(meta -> {
                meta.customName(Component.text(title, NamedTextColor.WHITE).decoration(TextDecoration.ITALIC, false));
                Component price = Messages.price(offer.currency(), offer.price());
                String detail = offer.detail();
                meta.lore(detail.isEmpty() ? Messages.lore(price)
                        : Messages.lore(price, Component.text(detail, NamedTextColor.AQUA)));
            });
            inv.setItem(GRID.get(i), stack);
        }
        if (page.preview) return;
        if (editing) {
            inv.setItem(46, icon(Material.BARRIER, "清空快捷购买"));
            inv.setItem(52, icon(Material.MILK_BUCKET, "恢复默认布局及位置"));
        } else if (page.section != Section.QUICK) {
            inv.setItem(49, icon(Material.HOPPER, "分类快捷栏位置"));
        }
    }

    private static int preferred(Page page, Catalog.Offer offer) {
        int category = page.settings.getInt("category." + offer.section(), -1);
        return page.settings.getInt("product." + offer.id(), category);
    }

    @EventHandler public void click(InventoryClickEvent event) {
        if (!(event.getView().getTopInventory().getHolder() instanceof Page page)) return;
        event.setCancelled(true);
        if (!(event.getWhoClicked() instanceof Player player)) return;
        int slot = event.getRawSlot();
        ClickType click = event.getClick();
        if (slot < 0 || slot >= 54 || slot == HELP || click != ClickType.LEFT && click != ClickType.RIGHT && click != ClickType.SHIFT_LEFT) return;
        if (page.preview) {
            if ((slot >= TABS.size() && slot != 49) || click == ClickType.SHIFT_LEFT) return;
            Bukkit.getScheduler().runTask(plugin, () -> {
                if (!plugin.active(player) || !plugin.ready() || !plugin.match().id().equals(page.match)
                        || player.getOpenInventory().getTopInventory() != page.inventory) return;
                if (slot == 49) plugin.cosmetics().open(player);
                else {
                    page.section = TABS.get(slot);
                    render(page, player);
                }
            });
            return;
        }
        if (!events.alive(player)) return;
        int confirming = page.confirming;
        String expected = GRID.contains(slot) ? page.visible[GRID.indexOf(slot)] : null;
        var quoted = page.products.get(expected);
        Section section = page.section;
        String target = page.targetKey;
        Bukkit.getScheduler().runTask(plugin, () -> {
            if (!events.alive(player) || player.getOpenInventory().getTopInventory() != page.inventory
                    || !plugin.match().id().equals(page.match) || section != page.section || confirming != page.confirming
                    || !java.util.Objects.equals(target, page.targetKey)
                    || !page.team.equals(plugin.match().participant(player.getUniqueId()).team())) return;
            if (GRID.contains(slot) && !java.util.Objects.equals(page.visible[GRID.indexOf(slot)], expected)) return;
            // A second click from the same frame must not buy the next, differently priced tier.
            if (quoted != null && !quoted.equals(page.products.get(expected))) return;
            handle(page, player, slot, click);
            render(page, player);
        });
    }

    private void handle(Page page, Player player, int slot, ClickType click) {
        if (page.confirming >= 0) {
            if (slot != 21 && slot != 23 || click != ClickType.LEFT) return;
            int pending = page.confirming;
            page.confirming = -1;
            if (slot != 21) return;
            Collections.fill(page.quick, "");
            if (pending == 52) {
                Collections.copy(page.quick, DEFAULTS);
                page.settings.set("product", null);
                page.settings.set("category", null);
            }
            page.selected = -1;
            save(page, player);
            return;
        }
        if (slot < 9) {
            if (slot >= TABS.size() && slot != 8) return;
            page.section = slot == 8 ? Section.SETTINGS : TABS.get(slot);
            page.targetKey = null;
            page.selected = -1;
            return;
        }
        if (page.targetKey != null) {
            if (slot == 49) {
                page.targetKey = null;
            } else if ((slot == 46 && page.settings.contains(page.targetKey)) || (slot >= 27 && slot <= 35)) {
                page.settings.set(page.targetKey, slot == 46 ? null : slot - 27);
                page.targetKey = null;
                save(page, player);
            }
            return;
        }
        if (page.section == Section.SETTINGS && (slot == 46 || slot == 52)) {
            page.confirming = slot;
            return;
        }
        if (slot == 49 && page.section != Section.QUICK && page.section != Section.SETTINGS) {
            page.targetKey = "category." + page.section;
            return;
        }
        int index = GRID.indexOf(slot);
        if (index < 0) return;
        String id = page.visible[index];
        if (page.section == Section.SETTINGS && click == ClickType.LEFT) {
            if (page.selected < 0) page.selected = index;
            else {
                Collections.swap(page.quick, index, page.selected);
                page.selected = -1;
                save(page, player);
            }
            return;
        }
        if (id == null) return;
        if (click == ClickType.RIGHT) {
            if (page.products.get(id).section() == Section.ARMOR) {
                Messages.tell(player, "护甲购买后自动穿上");
                return;
            }
            page.targetKey = "product." + id;
        } else if (click == ClickType.SHIFT_LEFT) {
            int existing = page.quick.indexOf(id);
            if (existing >= 0) page.quick.set(existing, "");
            else if (page.quick.contains("")) page.quick.set(page.quick.indexOf(""), id);
            else {
                Messages.tell(player, "快捷购买已满，请先在快捷购买页按住 Shift 左键移除一件商品");
                return;
            }
            if (page.section != Section.QUICK && page.section != Section.SETTINGS) {
                String name = page.products.get(id).name();
                Messages.tell(player, (existing >= 0 ? "已从快捷购买移除" : "已加入快捷购买：") + name);
            }
            save(page, player);
        } else {
            var offer = page.products.get(id);
            var outcome = supplies.equipment(player).buy(player.getInventory(), supplies.wool(player), offer,
                    preferred(page, offer));
            switch (outcome) {
                case BOUGHT -> {
                    supplies.refreshEquipment(player);
                    Messages.purchased(plugin, player);
                    player.sendActionBar(Messages.line(NamedTextColor.GREEN, Component.text("已购买 ")
                            .append(Component.text(offer.name() + " ×" + offer.item().getAmount(), NamedTextColor.AQUA))));
                }
                case FULL -> Messages.rejected(plugin, player, Component.text("背包空间不足"));
                case POOR -> Messages.insufficient(plugin, player);
                case MAXED -> Messages.rejected(plugin, player, Component.text("已满级"));
                case MISSING -> Messages.rejected(plugin, player, Component.text("请先把原工具放回背包"));
            }
        }
    }

    private void save(Page page, Player player) {
        if (!page.writable) {
            Messages.tell(player, "快捷设置只读");
            return;
        }
        try {
            Files.createDirectories(page.file.getParent());
            Path temp = Files.createTempFile(page.file.getParent(), "shop-", ".pending");
            page.settings.set("quick", page.quick);
            page.settings.save(temp.toFile());
            Files.move(temp, page.file, StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING);
        } catch (IOException error) {
            plugin.getLogger().log(Level.WARNING, "[草台杯] 保存商店设置失败", error);
            Messages.tell(player, "保存失败，仅本次生效");
        }
    }
}
