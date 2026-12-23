package cn.caotaicup.bedwars;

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
import org.bukkit.inventory.InventoryHolder;
import org.bukkit.inventory.ItemStack;

import static cn.caotaicup.bedwars.Catalog.Section;

final class ItemShop implements Listener {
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

    private static final class Page implements InventoryHolder {
        private final UUID match;
        private final String team;
        private final Inventory inventory = Bukkit.createInventory(this, 54, Component.text("物品商店"));
        private final Map<String, Catalog.Offer> products = new LinkedHashMap<>();
        private final Path file;
        private final YamlConfiguration settings = new YamlConfiguration();
        private final List<String> quick = new ArrayList<>(DEFAULTS);
        private final String[] visible = new String[21];
        private Section section = Section.QUICK;
        private int selected = -1;
        private String targetKey;
        private boolean writable = true;
        private boolean preview;

        Page(UUID match, String team, Path file, Material wool) {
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
                Messages.tell(player, "快捷设置无法读取，本次使用默认布局，原文件已保留");
            }
        }
        render(page, player);
        player.openInventory(page.inventory);
    }

    void preview(Player player) {
        Page page = new Page(plugin.match().id(), null, null, Material.CYAN_WOOL);
        page.preview = true;
        render(page, player);
        player.openInventory(page.inventory);
    }

    private static ItemStack icon(Material material, String name) {
        var stack = new ItemStack(material);
        stack.editMeta(meta -> meta.itemName(Component.text(name, NamedTextColor.AQUA)));
        return stack;
    }

    private void render(Page page, Player player) {
        Inventory inv = page.inventory;
        inv.clear();
        java.util.Arrays.fill(page.visible, null);
        if (page.preview || plugin.cosmetics().ocean(player)) {
            for (int slot = 9; slot < 18; slot++) {
                inv.setItem(slot, icon(slot % 2 == 0 ? Material.CYAN_STAINED_GLASS_PANE
                        : Material.BLUE_STAINED_GLASS_PANE, "深海集市"));
            }
            inv.setItem(45, icon(Material.NAUTILUS_SHELL, "深海集市"));
            inv.setItem(53, icon(Material.HEART_OF_THE_SEA, page.preview ? "预览" : "快捷购买"));
        }
        for (var section : Section.values()) {
            String title = section == page.section ? "◆ " + section.label : section.label;
            inv.setItem(section.ordinal(), icon(section.icon, title));
        }
        for (var offer : supplies.equipment(player).upgrades()) page.products.put(offer.id(), offer);
        if (page.targetKey != null) {
            for (int i = 0; i < 9; i++) {
                var button = icon(Material.CHEST, "优先放入第 " + (i + 1) + " 格");
                button.setAmount(i + 1);
                inv.setItem(27 + i, button);
            }
            inv.setItem(49, icon(Material.BARRIER, "取消指定位置"));
            return;
        }
        boolean editing = page.section == Section.SETTINGS;
        List<String> ids = editing || page.section == Section.QUICK ? page.quick
                : page.products.values().stream().filter(p -> p.section() == page.section).map(Catalog.Offer::id).toList();
        for (int i = 0; i < ids.size(); i++) {
            var offer = page.products.get(ids.get(i));
            if (offer == null) {
                if (editing) inv.setItem(GRID.get(i), icon(Material.GRAY_STAINED_GLASS_PANE, "空位"));
                continue;
            }
            page.visible[i] = offer.id();
            var stack = offer.item().clone();
            String action = editing ? "左键选择两格交换 · Shift 左键清除" : "左键购买 · Shift 左键增删快捷";
            int missing = Math.max(0, offer.price() - balance(player, offer.currency()));
            boolean upgrade = offer.section() == Section.ARMOR || offer.id().equals("pick") || offer.id().equals("axe");
            String title = (page.selected == i ? "◆ " : "") + (upgrade && offer.price() > 0 ? "下一级 · " : "")
                    + offer.name() + " ×" + stack.getAmount();
            int position = preferred(page, offer);
            stack.editMeta(meta -> {
                meta.itemName(Component.text(title, NamedTextColor.WHITE));
                meta.lore(Messages.lore(
                        Messages.price(offer.currency(), offer.price(), missing),
                        Component.text(offer.detail(), NamedTextColor.AQUA),
                        Component.text(action, NamedTextColor.GRAY),
                        Component.text("右键设置单品位置 · " + (position < 0 ? "自动" : "第 " + (position + 1) + " 格"),
                                NamedTextColor.GRAY)));
            });
            inv.setItem(GRID.get(i), stack);
        }
        if (editing) {
            inv.setItem(46, icon(Material.BARRIER, "清空快捷购买"));
            inv.setItem(52, icon(Material.MILK_BUCKET, "恢复默认布局及位置"));
        } else if (page.section != Section.QUICK) {
            inv.setItem(49, icon(Material.HOPPER, "设置本分类的快捷栏位置"));
        }
    }

    static int balance(Player player, Material currency) {
        int total = 0;
        for (var stack : player.getInventory().getStorageContents()) {
            if (stack != null && stack.getType() == currency) total += stack.getAmount();
        }
        return total;
    }

    private static int preferred(Page page, Catalog.Offer offer) {
        int category = page.settings.getInt("category." + offer.section(), -1);
        return page.settings.getInt("product." + offer.id(), category);
    }

    @EventHandler public void click(InventoryClickEvent event) {
        if (!(event.getView().getTopInventory().getHolder() instanceof Page page)) return;
        event.setCancelled(true);
        if (page.preview || !(event.getWhoClicked() instanceof Player player) || !events.alive(player)) return;
        int slot = event.getRawSlot();
        ClickType click = event.getClick();
        if (slot < 0 || slot >= 54 || click != ClickType.LEFT && click != ClickType.RIGHT && click != ClickType.SHIFT_LEFT) return;
        String expected = GRID.contains(slot) ? page.visible[GRID.indexOf(slot)] : null;
        Section section = page.section;
        String target = page.targetKey;
        Bukkit.getScheduler().runTask(plugin, () -> {
            if (!events.alive(player) || player.getOpenInventory().getTopInventory() != page.inventory
                    || !plugin.match().id().equals(page.match) || section != page.section
                    || !java.util.Objects.equals(target, page.targetKey)
                    || !page.team.equals(plugin.match().participant(player.getUniqueId()).team())) return;
            if (GRID.contains(slot) && !java.util.Objects.equals(page.visible[GRID.indexOf(slot)], expected)) return;
            handle(page, player, slot, click);
            render(page, player);
        });
    }

    private void handle(Page page, Player player, int slot, ClickType click) {
        if (slot < 9) {
            page.section = Section.values()[slot];
            page.targetKey = null;
            page.selected = -1;
            return;
        }
        if (page.targetKey != null) {
            if (slot == 49 || slot >= 27 && slot <= 35) {
                page.settings.set(page.targetKey, slot == 49 ? null : slot - 27);
                page.targetKey = null;
                save(page, player);
            }
            return;
        }
        if (page.section == Section.SETTINGS && (slot == 46 || slot == 52)) {
            Collections.fill(page.quick, "");
            if (slot == 52) {
                Collections.copy(page.quick, DEFAULTS);
                page.settings.set("product", null);
                page.settings.set("category", null);
            }
            page.selected = -1;
            save(page, player);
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
            page.targetKey = "product." + id;
        } else if (click == ClickType.SHIFT_LEFT) {
            int existing = page.quick.indexOf(id);
            if (existing >= 0) page.quick.set(existing, "");
            else if (page.quick.contains("")) page.quick.set(page.quick.indexOf(""), id);
            else {
                Messages.tell(player, "快捷购买已满，请先移除一项");
                return;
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
                            .append(Component.text(offer.name() + " ×" + offer.item().getAmount(), NamedTextColor.AQUA))
                            .append(Component.text(" · ", NamedTextColor.GRAY))
                            .append(Messages.amount(offer.currency(), offer.price()))));
                }
                case FULL -> Messages.rejected(plugin, player, Component.text("背包空间不足"));
                case POOR -> Messages.rejected(plugin, player, Messages.shortage(offer.currency(),
                        offer.price() - balance(player, offer.currency())));
                case MAXED -> Messages.rejected(plugin, player, Component.text("已满级"));
                case MISSING -> Messages.rejected(plugin, player, Component.text("请先把原工具放回背包"));
            }
        }
    }

    private void save(Page page, Player player) {
        if (!page.writable) {
            Messages.tell(player, "原设置无法读取，本次编辑暂不保存");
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
            Messages.tell(player, "设置保存失败，本次编辑只在当前菜单生效");
        }
    }
}
